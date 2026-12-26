import { useContext, useEffect, type RefObject } from 'react';
import { PaneTabKeyContext, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';

/**
 * Keyboard shortcuts of the inventory lists and forms. Ctrl+N, Ctrl+T and Ctrl+W belong to the browser and cannot be
 * taken by a page, so «جدید» and most commands use Alt.
 */
export const shortcutKeys = {
  new: 'Alt+N',
  delete: 'Ctrl+D',
  edit: 'Ctrl+E',
  open: 'Alt+O',
  save: 'Ctrl+S',
  saveNew: 'Alt+Shift+N',
  saveClose: 'Alt+C',
  print: 'Ctrl+P',
  copy: 'Alt+K',
  reload: 'Alt+R',
  changes: 'Alt+U',
  export: 'Alt+X',
  import: 'Alt+M',
  filterRow: 'Alt+L',
  advancedFilter: 'Alt+Q',
  columns: 'Alt+T',
  selectAll: 'Alt+A',
  statusToggle: 'Alt+S',
  statusActive: 'Alt+Shift+1',
  statusSuspended: 'Alt+Shift+2',
  statusInactive: 'Alt+Shift+3',
  count: 'Alt+I',
  groups: 'Alt+G',
  dense: 'Alt+H',
  cards: 'Alt+V',
  search: 'Alt+/',
  designPrint: 'Alt+J',
  bulkAdd: 'Alt+B',
  help: 'F1',
  tab1: 'Alt+1',
  tab2: 'Alt+2',
  tab3: 'Alt+3',
  tab4: 'Alt+4',
  tab5: 'Alt+5',
  tab6: 'Alt+6',
  tab7: 'Alt+7',
  tab8: 'Alt+8',
  tab9: 'Alt+9',
} as const;

export type ShortcutId = keyof typeof shortcutKeys;

export const withKeys = (label: string, id?: ShortcutId): string => (id ? `${label} (${shortcutKeys[id]})` : label);

/** The browser's own action for these (save page, print, bookmark) is never wanted on these screens. */
const alwaysTaken = new Set<string>(['Ctrl+S', 'Ctrl+P', 'Ctrl+D']);

/** The physical key, so a Persian keyboard layout gives the same shortcut as an English one. */
function combo(event: KeyboardEvent): string {
  const code = event.code || (event.key.length === 1 ? `Key${event.key.toUpperCase()}` : event.key);
  const key = code === 'Slash' ? '/' : code.replace(/^(Key|Digit|Numpad)/, '');
  return `${event.ctrlKey || event.metaKey ? 'Ctrl+' : ''}${event.altKey ? 'Alt+' : ''}${event.shiftKey ? 'Shift+' : ''}${key}`;
}

/**
 * Runs the control marked with `data-shortcut` inside `root`: a button is clicked and a field takes focus. A disabled
 * or absent control does nothing, so a shortcut never does more than the screen allows. Only the visible tab listens,
 * and not while a dialog is open.
 */
export function useShortcuts(root: RefObject<HTMLElement | null>): void {
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);
  // Outside the multi-tab shell there is no pane key: the page on screen is the only one.
  const active = !tabs || tabKey === null || tabs.state.activeKey === tabKey;

  useEffect(() => {
    if (!active) return undefined;
    const run = (event: KeyboardEvent) => {
      // AltGr reports Ctrl+Alt and types characters.
      if (event.defaultPrevented || (event.ctrlKey && event.altKey)) return;
      const pressed = combo(event);
      const id = (Object.keys(shortcutKeys) as ShortcutId[]).find((key) => shortcutKeys[key] === pressed);
      if (!id || !root.current) return;
      if (document.querySelector('[aria-modal="true"]')) {
        // Nothing on the screen runs, but the browser's save or print must not open over the dialog either.
        if (alwaysTaken.has(pressed)) event.preventDefault();
        return;
      }
      const target = root.current.querySelector<HTMLElement>(`[data-shortcut="${id}"]:not(:disabled):not([aria-disabled="true"])`);
      if (target || alwaysTaken.has(pressed)) event.preventDefault();
      if (!target || event.repeat) return;
      if (target instanceof HTMLInputElement) target.focus();
      else {
        // Arrow keys move from the focused tab, so the selected one takes the focus.
        if (target.getAttribute('role') === 'tab') target.focus();
        target.click();
      }
    };
    const hints = (event: Event) => {
      const held = event instanceof KeyboardEvent && (event.altKey || event.ctrlKey || event.metaKey);
      root.current?.classList.toggle('keyhints', held);
    };
    window.addEventListener('keydown', run);
    for (const type of ['keydown', 'keyup', 'blur']) window.addEventListener(type, hints);
    return () => {
      window.removeEventListener('keydown', run);
      for (const type of ['keydown', 'keyup', 'blur']) window.removeEventListener(type, hints);
      root.current?.classList.remove('keyhints');
    };
  }, [active, root]);
}
