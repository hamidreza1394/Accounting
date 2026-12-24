import { useEffect, useId, useLayoutEffect, useRef, useState } from 'react';
import { createPortal } from 'react-dom';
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
 *
 * The popup is portaled to the document body with `position: fixed`, so no scrolling table wrapper
 * can clip it; it opens upward when there is no room below and stays inside the viewport.
 */
export function RowActionsMenu({ triggerLabel, items }: Props) {
  const [open, setOpen] = useState(false);
  const menuId = useId();
  const rootRef = useRef<HTMLDivElement | null>(null);
  const triggerRef = useRef<HTMLButtonElement | null>(null);
  const itemRefs = useRef<(HTMLButtonElement | null)[]>([]);
  const menuRef = useRef<HTMLDivElement | null>(null);

  // Written straight to the node before paint: no extra render, and the menu is focusable at once.
  useLayoutEffect(() => {
    if (!open) return;
    const place = () => {
      const menu = menuRef.current;
      const trigger = triggerRef.current;
      if (!menu || !trigger) return;
      const position = menuPosition(trigger.getBoundingClientRect(), menu.offsetWidth, menu.offsetHeight,
        document.documentElement.clientWidth || window.innerWidth, window.innerHeight);
      menu.style.top = `${position.top}px`;
      menu.style.left = `${position.left}px`;
    };
    // A menu whose row has scrolled out of sight would act on a record the operator cannot see: close it.
    const follow = () => {
      if (triggerRef.current && isOutOfSight(triggerRef.current)) setOpen(false);
      else place();
    };
    place();
    window.addEventListener('resize', follow);
    // Capture: the table scrolls inside its own wrapper and that event does not bubble.
    window.addEventListener('scroll', follow, true);
    return () => {
      window.removeEventListener('resize', follow);
      window.removeEventListener('scroll', follow, true);
    };
  }, [open, items.length]);

  useEffect(() => {
    if (!open) return;
    const onPointerDown = (event: MouseEvent) => {
      const target = event.target as Node;
      if (!rootRef.current?.contains(target) && !menuRef.current?.contains(target)) setOpen(false);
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
          // The popup lives at the end of the document, so tabbing away from the trigger must close it.
          if (event.key === 'Tab') return setOpen(false);
          if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
          event.preventDefault();
          setOpen(true);
          requestAnimationFrame(() => focusItem(event.key === 'ArrowDown' ? 0 : items.length - 1));
        }}
      >
        <MoreVertical size={16} aria-hidden="true" />
      </Button>

      {open ? createPortal(
        <div
          ref={menuRef}
          id={menuId}
          role="menu"
          aria-label={triggerLabel}
          dir="rtl"
          className="vw-menu fixed z-50 max-h-[calc(100vh-1rem)] min-w-52 overflow-y-auto rounded-md border border-border bg-popover p-1 shadow-lg"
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
            } else if (event.key === 'Tab') {
              // The menu sits at the end of the document, so Tab continues from the trigger instead.
              setOpen(false);
              triggerRef.current?.focus();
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
        </div>,
        document.body,
      ) : null}
    </div>
  );
}

/** Whether scrolling left nothing of the element visible, in the window or in a scrolling wrapper. */
function isOutOfSight(element: HTMLElement): boolean {
  const bounds = element.getBoundingClientRect();
  const outside = (area: { top: number; bottom: number; left: number; right: number }) =>
    bounds.bottom < area.top || bounds.top > area.bottom || bounds.right < area.left || bounds.left > area.right;
  if (outside({ top: 0, left: 0, bottom: window.innerHeight,
    right: document.documentElement.clientWidth || window.innerWidth })) return true;
  for (let parent = element.parentElement; parent && parent !== document.body; parent = parent.parentElement) {
    const { overflowX, overflowY } = getComputedStyle(parent);
    if ([overflowX, overflowY].some(value => value && value !== 'visible') && outside(parent.getBoundingClientRect())) return true;
  }
  return false;
}

/** Right-aligned with the trigger (RTL), below it or above when it does not fit, never off screen. */
export function menuPosition(
  trigger: { top: number; bottom: number; right: number },
  width: number, height: number, viewportWidth: number, viewportHeight: number,
): { top: number; left: number } {
  const gap = 4;
  const margin = 8;
  const below = trigger.bottom + gap;
  const preferredTop = below + height + margin <= viewportHeight || trigger.top - gap - height < margin
    ? below
    : trigger.top - gap - height;
  const top = Math.max(margin, Math.min(preferredTop, viewportHeight - height - margin));
  const left = Math.max(margin, Math.min(trigger.right - width, viewportWidth - width - margin));
  return { top, left };
}
