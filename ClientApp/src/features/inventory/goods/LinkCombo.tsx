import { useEffect, useId, useRef, useState } from 'react';
import { normalizeSearchText } from '@/lib/search';
import { Icon } from '../storage/icons';
import { SpriteIcon } from '../storage/RegionCombo';

export type ComboItem = { id: string; title: string; code?: string; isActive?: boolean };

/**
 * The approved combobox for any linked record: search, «جدید», edit, clear and reload. Inactive records stay hidden
 * until asked for; then they are listed with the reason and cannot be chosen.
 */
export function LinkCombo({
  label,
  items,
  value,
  onChange,
  disabled,
  invalid,
  required,
  noClear,
  onNew,
  onEdit,
  onReload,
}: {
  label: string;
  items: readonly ComboItem[];
  value: string;
  onChange: (id: string) => void;
  disabled?: boolean;
  invalid?: boolean;
  required?: boolean;
  /** A choice that is never empty (a fixed list). */
  noClear?: boolean;
  onNew?: (() => void) | undefined;
  onEdit?: ((id: string) => void) | undefined;
  onReload?: (() => void) | undefined;
}) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const [showOff, setShowOff] = useState(false);
  const root = useRef<HTMLDivElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();
  const selected = items.find((item) => item.id === value);
  const wanted = normalizeSearchText(query);
  const found = items.filter((item) => !wanted || normalizeSearchText(`${item.code ?? ''} ${item.title}`).includes(wanted));
  const off = found.filter((item) => item.isActive === false && item.id !== value).length;
  const hits = found.filter((item) => showOff || item.isActive !== false || item.id === value);

  useEffect(() => {
    if (!open) return undefined;
    const outside = (event: Event) => {
      if (!root.current?.contains(event.target as Node)) setOpen(false);
    };
    window.addEventListener('pointerdown', outside);
    return () => window.removeEventListener('pointerdown', outside);
  }, [open]);

  // The highlighted option stays in view when the keyboard moves through a long list.
  const current = hits[active]?.id;
  useEffect(() => {
    // jsdom has no layout, so the method may be missing there.
    if (open && current) document.getElementById(`${listId}-${current}`)?.scrollIntoView?.({ block: 'nearest' });
  }, [open, current, listId]);

  const show = () => {
    setQuery('');
    setActive(Math.max(0, items.filter((item) => showOff || item.isActive !== false || item.id === value).findIndex((item) => item.id === value)));
    setOpen(true);
  };
  const choose = (item: ComboItem | null) => {
    if (item && item.isActive === false && item.id !== value) return;
    onChange(item?.id ?? '');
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
        aria-label={label}
        aria-expanded={open}
        aria-controls={listId}
        aria-autocomplete="list"
        aria-activedescendant={open && hits[active] ? `${listId}-${hits[active].id}` : undefined}
        aria-invalid={invalid || undefined}
        aria-required={required || undefined}
        autoComplete="off"
        disabled={disabled}
        placeholder={`انتخاب ${label}…`}
        value={open ? query : (selected?.title ?? '')}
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
            if (hits[active]) choose(hits[active]);
          } else if (event.key === 'Escape' && open) {
            event.preventDefault();
            setOpen(false);
          }
        }}
      />
      {disabled ? null : (
        <span className="rc-tools">
          {selected && onEdit ? (
            <button type="button" className="rc-btn hov" aria-label={`ویرایش ${label}`} title="ویرایش" onClick={() => onEdit(selected.id)}>
              <SpriteIcon id="edit" />
            </button>
          ) : null}
          {selected && !noClear ? (
            <button type="button" className="rc-btn hov" aria-label={`پاک‌کردن ${label}`} title="پاک کردن" onClick={() => choose(null)}>
              <Icon name="x" size={15} />
            </button>
          ) : null}
          <button type="button" className="rc-btn" aria-label={`فهرست ${label}`} title="فهرست" onClick={() => (open ? setOpen(false) : show())}>
            <Icon name="chev" size={17} />
          </button>
        </span>
      )}
      {open ? (
        <div className="pop rc-pop">
          <div role="listbox" id={listId} aria-label={label} className="rc-list">
            {hits.map((item, index) => (
              // Not a button on purpose: the options must not be tab stops and the focus stays in the input.
              <div
                key={item.id}
                id={`${listId}-${item.id}`}
                role="option"
                aria-selected={item.id === value}
                aria-disabled={(item.isActive === false && item.id !== value) || undefined}
                title={item.isActive === false ? `«${item.title}» غیرفعال است و قابل انتخاب نیست.` : undefined}
                className="mi"
                data-active={index === active || undefined}
                onMouseDown={(event) => event.preventDefault()}
                onClick={() => choose(item)}
              >
                {item.code ? <bdi dir="ltr" className="muted">{item.code}</bdi> : null}
                <span>{item.title}</span>
                {item.isActive === false ? <span className="badge warn">غیرفعال</span> : null}
              </div>
            ))}
            {hits.length === 0 ? <div className="empty">موردی پیدا نشد.</div> : null}
          </div>
          <div className="rc-foot">
            {onNew ? (
              <button type="button" className="btn" onClick={() => { setOpen(false); onNew(); }}>
                <SpriteIcon id="new" />
                جدید
              </button>
            ) : null}
            {onReload ? (
              <button type="button" className="btn" onClick={onReload}>
                <SpriteIcon id="reload" />
                بارگذاری مجدد
              </button>
            ) : null}
            {off > 0 || showOff ? (
              <button type="button" className="btn" aria-pressed={showOff} onClick={() => setShowOff(!showOff)}>
                غیرفعال‌ها
              </button>
            ) : null}
          </div>
        </div>
      ) : null}
    </div>
  );
}
