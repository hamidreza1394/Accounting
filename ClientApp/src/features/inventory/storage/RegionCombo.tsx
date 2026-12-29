import { useEffect, useId, useRef, useState } from 'react';
import { normalizeSearchText } from '@/lib/search';
import type { Region } from './api';
import { Icon } from './icons';
import { regionTree } from './regionTree';
import sprite from './toolbar.svg?no-inline';

const pathText = (path: string) => path.replaceAll(' / ', ' ‹ ');

export const SpriteIcon = ({ id, size = 22 }: { id: string; size?: number }) => (
  <svg viewBox="0 0 24 24" width={size} height={size} aria-hidden="true">
    <use href={`${sprite}#${id}`} />
  </svg>
);

/** The بخش of the approved design: type to search, with «جدید» and «بارگذاری مجدد» at the foot of the list. */
export function RegionCombo(props: {
  regions: readonly Region[];
  value: string | null;
  invalid?: boolean;
  onChange: (id: string | null) => void;
  /** Opens the region screen in its own tab. */
  onOpenRegions: () => void;
  onReload: () => void;
  labelId: string;
}) {
  const { regions, value, invalid, onChange, onOpenRegions, onReload, labelId } = props;
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const root = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();
  const nodes = regionTree(regions);
  const selected = nodes.find((node) => node.id === value);
  const wanted = normalizeSearchText(query);
  const hits = wanted ? nodes.filter((node) => normalizeSearchText(node.path).includes(wanted)) : nodes;

  useEffect(() => {
    if (!open) return undefined;
    const outside = (event: Event) => {
      if (!root.current?.contains(event.target as Node)) setOpen(false);
    };
    window.addEventListener('pointerdown', outside);
    return () => window.removeEventListener('pointerdown', outside);
  }, [open]);

  const current = hits[active]?.id;
  useEffect(() => {
    // jsdom has no layout, so the method may be missing there.
    if (open && current) document.getElementById(`${listId}-${current}`)?.scrollIntoView?.({ block: 'nearest' });
  }, [open, current, listId]);

  const show = () => {
    setQuery('');
    setActive(Math.max(0, nodes.findIndex((node) => node.id === value)));
    setOpen(true);
  };
  // The input is the only tab stop of the combobox; choosing keeps the keyboard's place in the form.
  const choose = (id: string | null) => {
    onChange(id);
    setOpen(false);
    input.current?.focus();
  };

  return (
    <div
      ref={root}
      className="rc"
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget)) setOpen(false);
      }}
    >
      <input
        ref={input}
        className="in"
        role="combobox"
        aria-labelledby={labelId}
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={open && hits[active] ? `${listId}-${hits[active].id}` : undefined}
        aria-invalid={invalid || undefined}
        autoComplete="off"
        placeholder="انتخاب بخش…"
        value={open ? query : selected ? pathText(selected.path) : ''}
        onClick={() => {
          if (!open) show();
        }}
        onChange={(event) => {
          setQuery(event.target.value);
          setActive(0);
          setOpen(true);
        }}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault();
            if (!open) show();
            else setActive((index) => Math.min(hits.length - 1, Math.max(0, index + (event.key === 'ArrowDown' ? 1 : -1))));
          } else if (event.key === 'Enter' && open) {
            event.preventDefault();
            if (hits[active]) choose(hits[active].id);
          } else if (event.key === 'Escape' && open) {
            event.preventDefault();
            setOpen(false);
          }
        }}
      />
      <span className="rc-tools">
        {selected ? (
          <>
            <button type="button" className="rc-btn hov" aria-label="ویرایش بخش" title="ویرایش بخش" onClick={onOpenRegions}>
              <SpriteIcon id="edit" />
            </button>
            <button type="button" className="rc-btn hov" aria-label="پاک‌کردن بخش" title="پاک کردن" onClick={() => choose(null)}>
              <Icon name="x" size={15} />
            </button>
          </>
        ) : null}
        <button type="button" className="rc-btn" aria-label="فهرست بخش‌ها" title="فهرست بخش‌ها" onClick={() => (open ? setOpen(false) : show())}>
          <Icon name="chev" size={17} />
        </button>
      </span>
      {open ? (
        <div className="pop rc-pop">
          <div role="listbox" id={listId} aria-labelledby={labelId} className="rc-list">
            {hits.map((node, index) => (
              // Not a button on purpose: the options must not be tab stops, and pointer selection must keep the
              // focus in the input (aria-activedescendant names the highlighted one for a screen reader).
              <div
                key={node.id}
                id={`${listId}-${node.id}`}
                role="option"
                aria-selected={node.id === value}
                className="mi"
                data-active={index === active || undefined}
                style={wanted ? undefined : { paddingInlineStart: 10 + node.depth * 16 }}
                onMouseDown={(event) => event.preventDefault()}
                onClick={() => choose(node.id)}
              >
                {wanted ? pathText(node.path) : node.name}
              </div>
            ))}
            {hits.length === 0 ? <div className="empty">بخشی پیدا نشد.</div> : null}
          </div>
          <div className="rc-foot">
            <button type="button" className="btn" onClick={onOpenRegions}>
              <SpriteIcon id="new" />
              جدید
            </button>
            <button type="button" className="btn" onClick={onReload}>
              <SpriteIcon id="reload" />
              بارگذاری مجدد
            </button>
          </div>
        </div>
      ) : null}
    </div>
  );
}
