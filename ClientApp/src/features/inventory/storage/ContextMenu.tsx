import { useEffect, useLayoutEffect, useRef, useState, type KeyboardEvent } from 'react';
import { Icon, type IconName } from './icons';

export type MenuItem = { label: string; icon: IconName; run: () => void; danger?: boolean };
export type MenuPoint = { x: number; y: number };

/** Where the pointer was; a menu opened from the keyboard has no pointer, so it opens on the row itself. */
export function menuPoint(event: { clientX: number; clientY: number; currentTarget: Element }): MenuPoint {
  if (event.clientX || event.clientY) return { x: event.clientX, y: event.clientY };
  const box = event.currentTarget.getBoundingClientRect();
  return { x: box.right - 40, y: box.bottom };
}

/** The right-click menu of a row: it stays on screen, moves with the arrow keys and closes on anything outside it. */
export function ContextMenu({ at, title, code, note, items, onClose }: {
  at: MenuPoint;
  title: string;
  code?: string;
  note?: string;
  items: readonly MenuItem[];
  onClose: () => void;
}) {
  const root = useRef<HTMLDivElement>(null);
  const [place, setPlace] = useState(at);
  const close = useRef(onClose);
  close.current = onClose;

  useLayoutEffect(() => {
    const box = root.current!.getBoundingClientRect();
    const fit = (wanted: number, size: number, room: number) => Math.max(6, Math.min(wanted, room - size - 6));
    // Right to left: the menu opens to the left of the pointer.
    setPlace({ x: fit(at.x - box.width, box.width, window.innerWidth), y: fit(at.y, box.height, window.innerHeight) });
  }, [at]);

  useEffect(() => {
    const before = document.activeElement as HTMLElement | null;
    root.current?.querySelector<HTMLElement>('[role="menuitem"]')?.focus();
    const outside = (event: Event) => {
      if (!root.current?.contains(event.target as Node)) close.current();
    };
    const away = () => close.current();
    document.addEventListener('pointerdown', outside, true);
    document.addEventListener('wheel', outside, true);
    window.addEventListener('resize', away);
    window.addEventListener('blur', away);
    return () => {
      document.removeEventListener('pointerdown', outside, true);
      document.removeEventListener('wheel', outside, true);
      window.removeEventListener('resize', away);
      window.removeEventListener('blur', away);
      if (before?.isConnected) before.focus();
    };
  }, []);

  const keys = (event: KeyboardEvent) => {
    event.stopPropagation();
    if (event.key === 'Escape' || event.key === 'Tab') {
      event.preventDefault();
      close.current();
      return;
    }
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    event.preventDefault();
    const all = [...root.current!.querySelectorAll<HTMLElement>('[role="menuitem"]')];
    const next = all.indexOf(document.activeElement as HTMLElement) + (event.key === 'ArrowDown' ? 1 : -1);
    all[(next + all.length) % all.length]?.focus();
  };

  return (
    <div ref={root} className="pop ctx-menu" style={{ left: place.x, top: place.y }} onKeyDown={keys}
      onClick={(event) => event.stopPropagation()} onContextMenu={(event) => event.preventDefault()}>
      <div className="ctx-head">
        {code ? <bdi dir="ltr" className="tag">{code}</bdi> : null}
        <b>{title}</b>
        {note ? <span className="muted">{note}</span> : null}
      </div>
      <div role="menu" aria-label={title}>
        {items.map((item) => (
          <button key={item.label} type="button" role="menuitem" className={item.danger ? 'mi danger' : 'mi'}
            onClick={() => {
              close.current();
              item.run();
            }}>
            <Icon name={item.icon} size={16} />
            {item.label}
          </button>
        ))}
      </div>
    </div>
  );
}
