import { useCallback, useEffect, useState } from 'react';
import { SpriteIcon } from './RegionCombo';

/**
 * The approved rule of the forms: lists inside a record (grids, notes, files) are read only until
 * «ویرایش» opens that one section. It applies to a new record too.
 */
export function useSectionLock(resetKey: unknown) {
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  // Another record in the same form starts locked again.
  useEffect(() => setOpen(new Set()), [resetKey]);
  const locked = useCallback((section: string) => !open.has(section), [open]);
  const toggle = useCallback((section: string) => {
    setOpen((current) => {
      const next = new Set(current);
      if (!next.delete(section)) next.add(section);
      return next;
    });
  }, []);
  return { locked, toggle };
}

export function LockBar({ title, count, locked, disabled, onToggle }: { title: string; count?: number; locked: boolean; disabled: boolean; onToggle: () => void }) {
  return (
    <div className={locked ? 'lock-bar' : 'lock-bar editing'}>
      <span className="lock-title">
        {title}
        {count === undefined ? null : <em>{count.toLocaleString('fa-IR')}</em>}
      </span>
      <span className={locked ? 'lock-state' : 'lock-state open'}>{locked ? 'فقط خواندنی' : 'در حال ویرایش'}</span>
      <button type="button" className="btn" aria-label="ویرایش این بخش" aria-pressed={!locked} disabled={disabled} onClick={onToggle}>
        <SpriteIcon id="edit" size={16} />
        ویرایش
      </button>
    </div>
  );
}
