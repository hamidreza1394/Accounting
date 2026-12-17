import { useEffect, useId, useRef, useState } from 'react';
import { MoreVertical } from 'lucide-react';
import { Button } from '@/components/ui/button';

export type RowActionItem = {
  id: string;
  label: string;
  onSelect: () => void;
  /** Marks an action that changes access or availability (styled with the danger tone). */
  destructive?: boolean;
  disabled?: boolean;
  /** Tooltip for a disabled action: why the operator cannot use it. */
  disabledReason?: string;
};

type Props = {
  /** Accessible name of the trigger, e.g. «عملیات مشتری ACME». */
  triggerLabel: string;
  items: readonly RowActionItem[];
};

/**
 * Dependency-free RTL overflow menu for table rows.
 *
 * A customer row used to render five side-by-side buttons, which pushed the table wider than a
 * laptop viewport and made the destructive action look identical to «پرونده». The overflow menu
 * keeps the row compact, stays keyboard operable (Arrow/Home/End/Escape) and closes on outside
 * pointer events.
 */
export function RowActionsMenu({ triggerLabel, items }: Props) {
  const [open, setOpen] = useState(false);
  const menuId = useId();
  const rootRef = useRef<HTMLDivElement | null>(null);
  const triggerRef = useRef<HTMLButtonElement | null>(null);
  const itemRefs = useRef<(HTMLButtonElement | null)[]>([]);

  useEffect(() => {
    if (!open) return;
    const onPointerDown = (event: MouseEvent) => {
      if (!rootRef.current?.contains(event.target as Node)) setOpen(false);
    };
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key !== 'Escape') return;
      setOpen(false);
      triggerRef.current?.focus();
    };
    document.addEventListener('mousedown', onPointerDown);
    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('mousedown', onPointerDown);
      document.removeEventListener('keydown', onKeyDown);
    };
  }, [open]);

  if (items.length === 0) return null;

  function focusItem(index: number) {
    const enabled = items
      .map((item, position) => (item.disabled ? -1 : position))
      .filter(position => position >= 0);
    if (enabled.length === 0) return;
    const wrapped = enabled[((index % enabled.length) + enabled.length) % enabled.length]!;
    itemRefs.current[wrapped]?.focus();
  }

  return (
    <div ref={rootRef} className="relative inline-block">
      <Button
        ref={triggerRef}
        type="button"
        variant="outline"
        size="sm"
        aria-label={triggerLabel}
        aria-haspopup="menu"
        aria-expanded={open}
        aria-controls={open ? menuId : undefined}
        onClick={() => setOpen(current => !current)}
        onKeyDown={event => {
          if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
          event.preventDefault();
          setOpen(true);
          requestAnimationFrame(() => focusItem(event.key === 'ArrowDown' ? 0 : items.length - 1));
        }}
      >
        <MoreVertical size={16} aria-hidden="true" />
      </Button>

      {open ? (
        <div
          id={menuId}
          role="menu"
          aria-label={triggerLabel}
          dir="rtl"
          className="vw-menu absolute z-30 mt-1 min-w-52 rounded-md border border-border bg-popover p-1 shadow-lg"
          onKeyDown={event => {
            const current = itemRefs.current.findIndex(element => element === document.activeElement);
            if (event.key === 'ArrowDown') {
              event.preventDefault();
              focusItem(current + 1);
            } else if (event.key === 'ArrowUp') {
              event.preventDefault();
              focusItem(current - 1);
            } else if (event.key === 'Home') {
              event.preventDefault();
              focusItem(0);
            } else if (event.key === 'End') {
              event.preventDefault();
              focusItem(items.length - 1);
            }
          }}
        >
          {items.map((item, index) => (
            <button
              key={item.id}
              ref={element => {
                itemRefs.current[index] = element;
              }}
              type="button"
              role="menuitem"
              disabled={item.disabled}
              title={item.disabled ? item.disabledReason : undefined}
              className={
                'block w-full rounded px-3 py-2 text-right text-[13px] text-foreground hover:bg-muted focus-visible:outline-2 focus-visible:outline-offset-1 disabled:cursor-not-allowed disabled:opacity-50' +
                (item.destructive ? ' text-destructive' : '')
              }
              onClick={() => {
                // Close first, then hand focus back to the trigger: the clicked menuitem disappears,
                // and a dialog opened by the action would otherwise capture a removed node as its
                // focus-return target.
                setOpen(false);
                triggerRef.current?.focus();
                item.onSelect();
              }}
            >
              {item.label}
            </button>
          ))}
        </div>
      ) : null}
    </div>
  );
}
