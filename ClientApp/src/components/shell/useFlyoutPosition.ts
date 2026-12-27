import { useLayoutEffect, type RefObject } from 'react';

const MARGIN = 8;

/**
 * Places a side flyout next to the column that owns its trigger (the parent flyout, else the sidebar).
 * Only CSS variables are set here; the stylesheet decides whether they are used (desktop: fixed flyout,
 * phone drawer: the same list stays inline). `position: fixed` keeps the panel out of the sidebar's clip.
 */
export function useFlyoutPosition(active: boolean, trigger: RefObject<HTMLElement | null>, panel: RefObject<HTMLElement | null>) {
  useLayoutEffect(() => {
    if (!active) return undefined;
    const placed = { top: '', right: '', max: '' };
    const place = () => {
      const button = trigger.current;
      const list = panel.current;
      if (!button || !list) return;
      const sidebar = button.closest('.faranou-sidebar');
      const column = button.closest('.faranou-flyout') ?? sidebar;
      if (!sidebar || !column) return;
      // The sidebar starts under the header and tab bar; a flyout never goes higher, so nothing hides its first rows.
      const highest = Math.max(MARGIN, sidebar.getBoundingClientRect().top);
      const max = `${window.innerHeight - highest - MARGIN}px`;
      const lowest = window.innerHeight - list.offsetHeight - MARGIN;
      const top = `${Math.max(highest, Math.min(button.getBoundingClientRect().top, lowest))}px`;
      // The sidebar sits on the right edge (RTL), so a flyout opens towards the page: to the column's left.
      // When there is no room left (deep chain on a narrow tablet) it overlaps its parent instead of leaving the screen.
      const beside = window.innerWidth - column.getBoundingClientRect().left + MARGIN;
      const right = `${Math.max(MARGIN, Math.min(beside, window.innerWidth - list.offsetWidth - MARGIN))}px`;
      // A ResizeObserver on the panel itself re-runs this after every write; writing only a changed
      // value keeps that cycle from turning into a resize loop (same value → no mutation → no callback).
      if (placed.max !== max) list.style.setProperty('--flyout-max', max);
      if (placed.top !== top) list.style.setProperty('--flyout-top', top);
      if (placed.right !== right) list.style.setProperty('--flyout-right', right);
      placed.max = max;
      placed.top = top;
      placed.right = right;
    };
    place();
    window.addEventListener('resize', place);
    window.addEventListener('scroll', place, true);
    // Rows that arrive while the flyout is open (e.g. the admin group renders after its permissions
    // finish loading) grow the panel; watch the panel's own size and re-place it in the viewport.
    // The column (the parent flyout, else the sidebar) is watched too: when it is clamped upward or
    // the header height shifts under it, the trigger moves with it and the flyout must follow.
    const observer = typeof ResizeObserver !== 'undefined' ? new ResizeObserver(place) : null;
    const column = trigger.current?.closest('.faranou-flyout') ?? trigger.current?.closest('.faranou-sidebar');
    if (observer && panel.current) observer.observe(panel.current);
    if (observer && column) observer.observe(column);
    return () => {
      observer?.disconnect();
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
    };
  }, [active, trigger, panel]);
}
