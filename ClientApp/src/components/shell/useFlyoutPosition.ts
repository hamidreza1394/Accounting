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
    const place = () => {
      const button = trigger.current;
      const list = panel.current;
      if (!button || !list) return;
      const sidebar = button.closest('.faranou-sidebar');
      const column = button.closest('.faranou-flyout') ?? sidebar;
      if (!sidebar || !column) return;
      // The sidebar starts under the header and tab bar; a flyout never goes higher, so nothing hides its first rows.
      const highest = Math.max(MARGIN, sidebar.getBoundingClientRect().top);
      list.style.setProperty('--flyout-max', `${window.innerHeight - highest - MARGIN}px`);
      const lowest = window.innerHeight - list.offsetHeight - MARGIN;
      const top = Math.max(highest, Math.min(button.getBoundingClientRect().top, lowest));
      // The sidebar sits on the right edge (RTL), so a flyout opens towards the page: to the column's left.
      // When there is no room left (deep chain on a narrow tablet) it overlaps its parent instead of leaving the screen.
      const beside = window.innerWidth - column.getBoundingClientRect().left + MARGIN;
      const right = Math.max(MARGIN, Math.min(beside, window.innerWidth - list.offsetWidth - MARGIN));
      list.style.setProperty('--flyout-top', `${top}px`);
      list.style.setProperty('--flyout-right', `${right}px`);
    };
    place();
    window.addEventListener('resize', place);
    window.addEventListener('scroll', place, true);
    return () => {
      window.removeEventListener('resize', place);
      window.removeEventListener('scroll', place, true);
    };
  }, [active, trigger, panel]);
}
