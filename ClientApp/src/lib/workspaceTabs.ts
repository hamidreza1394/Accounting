/**
 * The multi-tab workspace model (Issue #444 stage 1, PR 4).
 *
 * A tab is one open page. Its identity is the route PATHNAME, so the same list opened twice
 * is one tab, and two records of a parameterised route are two tabs. The one exception is an
 * explicit "open in a new tab": it adds `?copy=N` (see `copyPath`), and that copy is its own tab. The current query string
 * travels WITH the tab (path), so filters, search and paging survive switching back and forth.
 *
 * The model is kept free of React and DOM so the tricky rules are unit-testable:
 * dedupe, activation on navigation, the next-active choice when a tab closes, and the
 * scroll restore bookkeeping. Storage: none — tabs live in memory only, a refresh leaves
 * exactly the page you were on (predictable, and nothing sensitive ever hits web storage).
 */

export type WorkspaceTab = {
  /** Unique per page: the route pathname (includes the record id, if any). */
  key: string;
  /** The tab's own pathname + query string; restored verbatim on activation. */
  path: string;
  /** The matched route's Persian title; pages refine it with the record name via the sink. */
  title: string;
  /** Window scroll position captured when the tab was last deactivated. */
  scrollY: number;
  /** Record title the page declared (via `useDocumentTitle`); null keeps the route title. */
  declaredTitle: string | null;
};

export type TabsState = {
  tabs: readonly WorkspaceTab[];
  /** Key of the visible tab. */
  activeKey: string | null;
  /** Key of the tab that was visible just before the current one (preferred on close). */
  previousActiveKey: string | null;
};

export type TabsAction =
  | { type: 'close-many'; keys: readonly string[] }
  | { type: 'open'; pathname: string; search: string; title: string }
  | { type: 'activate'; key: string }
  | { type: 'close'; key: string }
  | { type: 'set-declared-title'; key: string; title: string | null }
  | { type: 'capture-scroll'; key: string; scrollY: number };

/** The dashboard path every workspace can fall back to. */
export const homePath = '/';

export function initialTabsState(pathname: string, search: string, title: string): TabsState {
  const key = tabKeyOf(pathname, search);
  return {
    tabs: [{ key, path: `${pathname}${search}`, title, scrollY: 0, declaredTitle: null }],
    activeKey: key,
    previousActiveKey: null,
  };
}

const copyParam = 'copy';

/** The copy number carried by a query string or a tab key; 1 for the ordinary tab. */
function copyNumber(value: string): number {
  const query = value.slice(value.indexOf('?') + 1);
  const copy = value.includes('?') ? Number(new URLSearchParams(query).get(copyParam)) : 0;
  return Number.isInteger(copy) && copy > 1 ? copy : 1;
}

/** The identity of the tab showing this location. */
export function tabKeyOf(pathname: string, search: string): string {
  const copy = copyNumber(search);
  return copy === 1 ? pathname : `${pathname}?${copyParam}=${copy}`;
}

/** Where to navigate so that `pathname` opens in a tab of its own, beside any already open. */
export function copyPath(tabs: readonly WorkspaceTab[], pathname: string): string {
  const [base = pathname, query] = pathname.split('?');
  const open = tabs.filter((tab) => tab.key === base || tab.key.startsWith(`${base}?${copyParam}=`));
  if (open.length === 0) return pathname;
  return `${base}?${query ? `${query}&` : ''}${copyParam}=${Math.max(...open.map((tab) => copyNumber(tab.key))) + 1}`;
}

/** The tab label: the page-declared record name wins over the route title; copies are numbered. */
export function tabLabel(tab: WorkspaceTab): string {
  const label = tab.declaredTitle?.trim() ? tab.declaredTitle : tab.title;
  const copy = copyNumber(tab.key);
  return copy === 1 ? label : `${label} (${copy.toLocaleString('fa-IR', { useGrouping: false })})`;
}

export function tabsReducer(state: TabsState, action: TabsAction): TabsState {
  switch (action.type) {
    case 'open': {
      // A tab already opened for this page (same pathname, any query): refresh its query and
      // activate it — never a duplicate.
      const key = tabKeyOf(action.pathname, action.search);
      const existing = state.tabs.find((tab) => tab.key === key);
      const path = `${action.pathname}${action.search}`;
      if (existing) {
        if (state.activeKey === existing.key && existing.path === path) return state;
        const tabs = state.tabs.map((tab) => (tab.key === existing.key ? { ...tab, path } : tab));
        return { tabs, activeKey: existing.key, previousActiveKey: state.activeKey };
      }
      const tab: WorkspaceTab = { key, path, title: action.title, scrollY: 0, declaredTitle: null };
      return { tabs: [...state.tabs, tab], activeKey: tab.key, previousActiveKey: state.activeKey };
    }
    case 'activate': {
      if (state.activeKey === action.key || !state.tabs.some((tab) => tab.key === action.key)) return state;
      return { ...state, activeKey: action.key, previousActiveKey: state.activeKey };
    }
    case 'close': {
      const closing = state.tabs.find((tab) => tab.key === action.key);
      if (!closing) return state;
      const tabs = state.tabs.filter((tab) => tab.key !== action.key);
      // Zero tabs left: the workspace falls back to the dashboard route (the caller navigates).
      if (tabs.length === 0) return { tabs, activeKey: null, previousActiveKey: null };
      if (state.activeKey !== action.key) return { ...state, tabs };
      const nextActive =
        (state.previousActiveKey && state.previousActiveKey !== action.key && tabs.some((tab) => tab.key === state.previousActiveKey)
          ? state.previousActiveKey
          : null) ??
        tabs[state.tabs.findIndex((tab) => tab.key === action.key)]?.key ??
        tabs[tabs.length - 1]!.key;
      return { tabs, activeKey: nextActive, previousActiveKey: null };
    }
    case 'close-many': {
      const tabs = state.tabs.filter((tab) => !action.keys.includes(tab.key));
      if (tabs.length === state.tabs.length) return state;
      const kept = state.activeKey !== null && !action.keys.includes(state.activeKey);
      return { tabs, activeKey: kept ? state.activeKey : (tabs[0]?.key ?? null), previousActiveKey: null };
    }
    case 'set-declared-title':
      return {
        ...state,
        tabs: state.tabs.map((tab) =>
          tab.key === action.key && tab.declaredTitle !== action.title ? { ...tab, declaredTitle: action.title } : tab,
        ),
      };
    case 'capture-scroll':
      return {
        ...state,
        tabs: state.tabs.map((tab) => (tab.key === action.key && tab.scrollY !== action.scrollY ? { ...tab, scrollY: action.scrollY } : tab)),
      };
    default:
      return state;
  }
}
