import { useCallback, useEffect, useRef } from 'react';
import { ApiError, getJson, sendJson, UnauthenticatedError } from '@/api/client';

/** The lists whose column layout the server keeps for each user. */
export type LayoutForm = 'storage-centers' | 'warehouses' | 'units' | 'tax-ids' | 'attributes' | 'goods';
export type ColumnLayout = { order: string[]; hidden: string[] };

const path = (form: LayoutForm) => `/inventory/${form}/list-layout`;
const isIds = (value: unknown): value is string[] => Array.isArray(value) && value.every((id) => typeof id === 'string');
export const saveDelayMs = 600;
/** One queue per browser key, so a reopened list writes after the one it replaced. */
const queues = new Map<string, Promise<unknown>>();

function readUnsent(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}

function writeUnsent(key: string, value: string | null): void {
  try {
    if (value === null) window.localStorage.removeItem(key);
    else window.localStorage.setItem(key, value);
  } catch {
    // A blocked storage only loses the resend after a reload.
  }
}

function parseLayout(text: string | null): ColumnLayout | null {
  try {
    const layout = JSON.parse(text ?? 'null') as { order?: unknown; hidden?: unknown } | null;
    return layout && isIds(layout.order) && isIds(layout.hidden) ? { order: layout.order, hidden: layout.hidden } : null;
  } catch {
    return null;
  }
}

/** The stored layout of this user in this company, or null when there is none. */
export async function loadColumnLayout(form: LayoutForm, companyId: string, signal: AbortSignal): Promise<ColumnLayout | null> {
  const body = (await getJson(path(form), signal)) as { companyId?: unknown; layout?: { order?: unknown; hidden?: unknown } | null } | null;
  const layout = body?.layout;
  if (body?.companyId !== companyId || !layout || !isIds(layout.order) || !isIds(layout.hidden)) return null;
  return { order: layout.order, hidden: layout.hidden };
}

/** Applies a stored layout to the columns the list has now: gone ones are dropped, new ones go to the end. */
export function fitLayout(layout: ColumnLayout, ids: readonly string[]): ColumnLayout {
  const known = (list: readonly string[]) => list.filter((id) => ids.includes(id));
  return { order: [...new Set([...known(layout.order), ...ids])], hidden: known(layout.hidden) };
}

/**
 * Reads the layout once and writes the user's later changes. Writes wait for a pause, go one at a time in the order
 * they were made, and a pending one is sent when the list is closed.
 */
export function useServerLayout(
  form: LayoutForm,
  companyId: string,
  /** The account that arranges the columns; the server refuses a queued save once another one is signed in. */
  account: string,
  /** Where this browser keeps a change the server has not confirmed; apart for each company and user. */
  unsentKey: string,
  onLoaded: (layout: ColumnLayout) => void,
  onFailed: () => void,
  onUnauthenticated: (error: unknown) => boolean,
) {
  const changed = useRef(false);
  const pending = useRef<{ layout: ColumnLayout; mark: string | null } | null>(null);
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined);
  /** The last mark this list itself managed to store. */
  const stored = useRef<string | null>(null);
  const handlers = useRef({ onLoaded, onFailed, onUnauthenticated });
  handlers.current = { onLoaded, onFailed, onUnauthenticated };

  const flush = useCallback(() => {
    clearTimeout(timer.current);
    const change = pending.current;
    pending.current = null;
    if (!change) return;
    // The mark of this change: another tab may have stored a newer one since.
    const { layout, mark } = change;
    queues.set(unsentKey, (queues.get(unsentKey) ?? Promise.resolve()).then(async () => {
      const send = () => sendJson('PUT', path(form), { ...layout, companyId, ...(account ? { account } : {}) });
      try {
        // Two first saves at once answer 409; the same layout then updates the row that won.
        await send().catch((failure: unknown) => {
          if (failure instanceof ApiError && failure.problemCode === 'inventory_list_layout_changed') return send();
          throw failure;
        });
        // A newer change made while this one was on its way keeps its mark.
        if (readUnsent(unsentKey) === mark) writeUnsent(unsentKey, null);
      } catch (failure) {
        if (failure instanceof UnauthenticatedError && handlers.current.onUnauthenticated(failure)) return;
        handlers.current.onFailed();
      }
    }));
  }, [form, companyId, account, unsentKey]);

  useEffect(() => {
    const controller = new AbortController();
    changed.current = false;
    const stored = readUnsent(unsentKey);
    const unsent = parseLayout(stored);
    if (unsent) {
      // The browser holds a newer layout than the server: send it instead of taking the older one.
      pending.current = { layout: unsent, mark: stored };
      handlers.current.onLoaded(unsent);
      flush();
      return flush;
    }
    loadColumnLayout(form, companyId, controller.signal).then(
      (layout) => {
        // A column the user moved while this was on its way wins over the stored layout.
        if (layout && !controller.signal.aborted && !changed.current) handlers.current.onLoaded(layout);
      },
      (failure: unknown) => {
        // Without an answer the list keeps the layout this browser remembers.
        if (!controller.signal.aborted && failure instanceof UnauthenticatedError) handlers.current.onUnauthenticated(failure);
      },
    );
    return () => {
      controller.abort();
      flush();
    };
  }, [form, companyId, unsentKey, flush]);

  return useCallback(
    (layout: ColumnLayout) => {
      changed.current = true;
      const mark = JSON.stringify({ ...layout, edit: crypto.getRandomValues(new Uint32Array(1))[0] });
      writeUnsent(unsentKey, mark);
      // After a failed write the browser still holds this list's older mark, which this save then clears.
      // Another tab's mark is never taken over.
      if (readUnsent(unsentKey) === mark) stored.current = mark;
      pending.current = { layout, mark: stored.current };
      clearTimeout(timer.current);
      timer.current = setTimeout(flush, saveDelayMs);
    },
    [flush, unsentKey],
  );
}
