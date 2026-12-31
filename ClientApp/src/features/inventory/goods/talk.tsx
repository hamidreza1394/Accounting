import { useCallback, useEffect, useState } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { Alert } from '@/components/ui/Alert';
import { formatDateTime } from '@/lib/format';
import type { HistoryEntry } from '../storage/api';
import { GridTable } from '../storage/formParts';
import { goodsErrors, loadMessages, loadStatusHistory, sendMessage, type Lookup } from './api';

type Failure = (error: unknown) => boolean;

function useEntries(load: (signal: AbortSignal) => Promise<HistoryEntry[]>, onUnauthenticated: Failure) {
  const [entries, setEntries] = useState<HistoryEntry[] | null>(null);
  const [error, setError] = useState('');
  const fail = useCallback((failure: unknown) => {
    if (!(failure instanceof UnauthenticatedError && onUnauthenticated(failure))) setError(goodsErrors(failure, false).join(' '));
  }, [onUnauthenticated]);
  useEffect(() => {
    const controller = new AbortController();
    load(controller.signal).then(
      (next) => !controller.signal.aborted && setEntries(next),
      (failure: unknown) => !controller.signal.aborted && fail(failure),
    );
    return () => controller.abort();
  }, [load, fail]);
  return { entries, setEntries, error, setError, fail };
}

/** The server's limit of groupings for one item. */
const maxGroupings = 50;

const value = (entry: HistoryEntry, field: string) => entry.changes.find((change) => change.field === field);

/** Who switched the item's status, when and why. */
export function StatusHistory({ goodsId, onUnauthenticated }: { goodsId: string; onUnauthenticated: Failure }) {
  const load = useCallback((signal: AbortSignal) => loadStatusHistory(goodsId, signal), [goodsId]);
  const { entries, error } = useEntries(load, onUnauthenticated);
  if (error) return <Alert tone="error">{error}</Alert>;
  if (!entries) return <p role="status">در حال دریافت…</p>;
  return (
    <GridTable
      label="تاریخچه وضعیت"
      empty="تاریخچه‌ای ثبت نشده است."
      rows={entries.map((entry, index) => ({ entry, key: String(index) }))}
      rowKey={(row) => row.key}
      columns={[
        { head: 'تاریخ', width: 'w-[22%]', cell: (row) => formatDateTime(row.entry.occurredAtUtc) },
        { head: 'شرح', width: 'w-[56%]', cell: (row) => row.entry.changes.map((change) => `${change.field}: ${change.old || '—'} ← ${change.new || '—'}`).join('، ') },
        { head: 'کاربر', width: 'w-[22%]', cell: (row) => row.entry.userName },
      ]}
    />
  );
}

export function Conversation({ goodsId, periodId, readOnly, onUnauthenticated }: { goodsId: string; periodId: string; readOnly: boolean; onUnauthenticated: Failure }) {
  const load = useCallback((signal: AbortSignal) => loadMessages(goodsId, signal), [goodsId]);
  const { entries, setEntries, error, setError, fail } = useEntries(load, onUnauthenticated);
  const [draft, setDraft] = useState('');
  const [busy, setBusy] = useState(false);
  const send = async () => {
    if (readOnly || busy || !entries || !draft.trim()) return;
    setBusy(true);
    setError('');
    try {
      setEntries(await sendMessage(goodsId, periodId, draft.trim()));
      setDraft('');
    } catch (failure) {
      fail(failure);
    } finally {
      setBusy(false);
    }
  };
  return (
    <div className="flex flex-col gap-2">
      {error ? <Alert tone="error">{error}</Alert> : null}
      {entries ? (
        <GridTable
          label="مکالمات"
          empty="هنوز پیامی ارسال نشده است."
          rows={entries.map((entry, index) => ({ entry, key: String(index) }))}
          rowKey={(row) => row.key}
          columns={[
            { head: 'تاریخ', width: 'w-[22%]', cell: (row) => formatDateTime(row.entry.occurredAtUtc) },
            { head: 'پیام', width: 'w-[56%]', cell: (row) => value(row.entry, 'پیام')?.new ?? '' },
            { head: 'کاربر', width: 'w-[22%]', cell: (row) => row.entry.userName },
          ]}
        />
      ) : error ? null : <p role="status">در حال دریافت…</p>}
      <div className="flex gap-2">
        <input className="in flex-1" aria-label="پیام" placeholder="پیام خود را بنویسید…" maxLength={250} value={draft} readOnly={readOnly}
          onChange={(event) => setDraft(event.target.value)} onKeyDown={(event) => { if (event.key === 'Enter') { event.preventDefault(); void send(); } }} />
        <button type="button" className="btn" disabled={readOnly || busy || !entries || !draft.trim()} onClick={() => void send()}>ارسال</button>
      </div>
    </div>
  );
}

/** The groupings the item belongs to, ticked one by one or all at once. */
export function Groupings({ items, value: chosen, onChange, readOnly, onNew }: {
  items: readonly Lookup[]; value: readonly string[]; onChange: (next: string[]) => void; readOnly: boolean; onNew?: (() => void) | undefined;
}) {
  // Inactive ones show only while the item is still in them, so they can be taken out.
  const shown = items.filter((item) => item.isActive || chosen.includes(item.id));
  const active = shown.filter((item) => item.isActive).map((item) => item.id);
  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap gap-2">
        <button type="button" className="btn" disabled={readOnly} onClick={() => onChange([...new Set([...chosen, ...active])].slice(0, maxGroupings))}>انتخاب همه</button>
        <button type="button" className="btn" disabled={readOnly} onClick={() => onChange([])}>عدم انتخاب همه</button>
        <button type="button" className="btn" disabled={readOnly} onClick={() => onChange(active.filter((id) => !chosen.includes(id)).slice(0, maxGroupings))}>معکوس کردن</button>
        {onNew ? <button type="button" className="btn" disabled={readOnly} onClick={onNew}>گروه‌بندی جدید</button> : null}
      </div>
      <fieldset className="flex flex-wrap gap-2">
        <legend className="muted">گروه‌بندی‌های عضو</legend>
        {shown.map((item) => (
          <label key={item.id} className="check-line rounded-lg border border-line px-3 py-2">
            <input type="checkbox" checked={chosen.includes(item.id)} disabled={readOnly || (chosen.length >= maxGroupings && !chosen.includes(item.id))}
              onChange={(event) => onChange(event.target.checked ? [...chosen, item.id] : chosen.filter((id) => id !== item.id))} />
            <span>{item.title}{item.isActive ? '' : ' (غیرفعال)'}</span>
          </label>
        ))}
      </fieldset>
    </div>
  );
}
