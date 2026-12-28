import { useEffect, useRef, useState } from 'react';
import { normalizeSearchText } from '@/lib/search';
import { fa } from './formModel';
import { statusLabel, type CenterDraft } from './api';
import { SpriteIcon } from './RegionCombo';

export type OpenItem = { id: string; code: string; name: string; status: CenterDraft['status'] };

/** «باز کردن»: the stored records, searched by name or code; choosing one opens it in its own tab for editing. */
export function OpenPicker(props: {
  label: string;
  /** Read each time the box opens, so another user's records are in it. */
  load: (signal?: AbortSignal) => Promise<readonly OpenItem[]>;
  onOpen: (id: string) => void;
  onNew?: (() => void) | undefined;
  onClose: () => void;
}) {
  const { label, load, onOpen, onNew, onClose } = props;
  const [items, setItems] = useState<readonly OpenItem[] | null>(null);
  const [failed, setFailed] = useState(false);
  const [attempt, setAttempt] = useState(0);
  const [query, setQuery] = useState('');
  const root = useRef<HTMLDivElement>(null);
  const wanted = normalizeSearchText(query);
  const all = items ?? [];
  const hits = wanted ? all.filter((item) => normalizeSearchText(`${item.name} ${item.code} ${fa(item.code)}`).includes(wanted)) : all;

  const reader = useRef(load);
  reader.current = load;
  useEffect(() => {
    const controller = new AbortController();
    setFailed(false);
    reader.current(controller.signal).then(
      (next) => {
        if (!controller.signal.aborted) setItems(next);
      },
      () => {
        if (!controller.signal.aborted) setFailed(true);
      },
    );
    return () => controller.abort();
  }, [attempt]);

  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    root.current?.querySelector('input')?.focus();
    const close = (event: Event) => {
      if (event instanceof KeyboardEvent ? event.key === 'Escape' : !root.current?.contains(event.target as Node)) onClose();
    };
    window.addEventListener('keydown', close);
    window.addEventListener('pointerdown', close);
    return () => {
      window.removeEventListener('keydown', close);
      window.removeEventListener('pointerdown', close);
      before?.focus();
    };
  }, [onClose]);

  return (
    // An anchored, non-modal popover: Escape and a click outside close it, and the page behind stays reachable.
    <div ref={root} className="pop open-pop" role="group" aria-label={label}>
      <input className="in" aria-label={`جستجو در ${label}`} placeholder="جستجو در عنوان یا شماره…" value={query} onChange={(event) => setQuery(event.target.value)} />
      <div className="open-list">
        {hits.map((item) => (
          <button key={item.id} type="button" className={item.status === 'inactive' ? 'mi open-row off' : 'mi open-row'} onClick={() => onOpen(item.id)}>
            <span>{item.name}</span>
            <span>{fa(item.code)}</span>
            <span className={`sc-status-${item.status}`}>{statusLabel[item.status]}</span>
          </button>
        ))}
        {failed ? <div className="empty" role="alert">فهرست خوانده نشد.</div> : items === null ? <div className="empty" role="status">در حال خواندن…</div> : hits.length === 0 ? <div className="empty">موردی پیدا نشد.</div> : null}
      </div>
      <div className="rc-foot">
        {onNew ? (
          <button type="button" className="btn" onClick={onNew}>
            <SpriteIcon id="new" />
            جدید
          </button>
        ) : null}
        <button type="button" className="btn" onClick={() => setAttempt((value) => value + 1)}>
          <SpriteIcon id="reload" />
          بروزرسانی
        </button>
      </div>
    </div>
  );
}
