import { useEffect, useId, useRef, useState } from 'react';
import { MoreVertical } from 'lucide-react';
import { Button } from '@/components/ui/button';

export type RowActionItem = {
  id: string;
  label: string;
  onSelect: () => void;
  destructive?: boolean;
  disabled?: boolean;
};

type Props = {
  triggerLabel: string;
  items: readonly RowActionItem[];
};

/**
 * Lightweight, dependency-free RTL overflow menu (3-dot trigger) with keyboard support.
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
      if (event.key === 'Escape') {
        event.stopPropagation();
        setOpen(false);
        triggerRef.current?.focus();
      }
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
    const enabledIndexes = items.map((item, idx) => (item.disabled ? -1 : idx)).filter(idx => idx >= 0);
    if (enabledIndexes.length === 0) return;
    const wrapped = enabledIndexes[((index % enabledIndexes.length) + enabledIndexes.length) % enabledIndexes.length]!;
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
          if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
            event.preventDefault();
            setOpen(true);
            requestAnimationFrame(() => focusItem(event.key === 'ArrowDown' ? 0 : items.length - 1));
          }
        }}
      >
        <MoreVertical size={15} aria-hidden="true" />
      </Button>
      {open && (
        <div
          id={menuId}
          role="menu"
          dir="rtl"
          className="vw-menu"
          onKeyDown={event => {
            const currentIndex = itemRefs.current.findIndex(el => el === document.activeElement);
            if (event.key === 'ArrowDown') {
              event.preventDefault();
              focusItem(currentIndex + 1);
            } else if (event.key === 'ArrowUp') {
              event.preventDefault();
              focusItem(currentIndex - 1);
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
              ref={el => { itemRefs.current[index] = el; }}
              type="button"
              role="menuitem"
              disabled={item.disabled}
              className={'vw-menu-item' + (item.destructive ? ' text-destructive' : '')}
              onClick={() => {
                setOpen(false);
                item.onSelect();
              }}
            >
              {item.label}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}
