import { useCallback, useEffect, useRef, useState, type DragEvent, type KeyboardEvent, type ReactNode } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { useNavigate } from '@/lib/router';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { statusLabel, type CenterStatus } from './api';
import { storageChanged, useStorageChanges } from './changes';
import { ContextMenu, menuPoint, type MenuItem, type MenuPoint } from './ContextMenu';
import { fitLayout, useServerLayout, type LayoutForm } from './layoutSync';
import { fa, statusChoices } from './formModel';
import { Icon, type IconName } from './icons';
import { ColumnsDrawer, FilterDrawer } from './ListDrawers';
import { PrintDialog, type PrintChoice } from '../../print/PrintDialog';
import {
  applyFilters,
  columnDefaultOp,
  downloadCsv,
  defaultPreferences,
  fold,
  liveConditions,
  loadUserPreferences,
  operatorLabel,
  operators,
  savePreferences,
  sortRows,
  toCsv,
  type ColumnFilter,
  type ColumnSpec,
  type Condition,
  type Preferences,
} from './listModel';
import { listText } from './listText';
import { requestPrint, type PrintProfile } from '../../print/printModel';
import { ExtraTool, Toolbar, type ToolAction, type ToolId } from './Toolbar';
import { shortcutKeys, useShortcuts, withKeys, type ShortcutId } from './shortcuts';
import './storage.css';

/** A row of the list: its cells are strings keyed by column id. */
export type RecordRow = {
  id: string;
  name: string;
  code: string;
  status: string;
  source: { status: CenterStatus; statusReason: string; rowVersion: string };
};
export type RecordData<R> = { periodId: string; allowsWrites: boolean; rows: R[] };
export type RowAction = { label: string; icon: IconName; run: () => void };

/** What differs between the record lists; everything else is one design. Must be a stable object. */
export type RecordListConfig<R extends RecordRow> = {
  route: string;
  crumb: string;
  /** «مرکز» in «۲ مرکز». */
  noun: string;
  title: string;
  label: string;
  loadingText: string;
  emptyText: string;
  deleteNote: string;
  columns: ColumnSpec;
  defaultHidden: readonly string[];
  defaultSort: { id: string; dir: 1 | -1 };
  filterFields: readonly string[];
  views: readonly (readonly [string, string])[];
  inView: (row: R, view: string) => boolean;
  /** A view that only makes sense with a column shows it. */
  viewColumns?: Partial<Record<string, string>>;
  searchKeys: readonly string[];
  searchPlaceholder: string;
  print: PrintProfile;
  /** Names this list on the server, where each user's column order and hidden columns are kept. */
  layoutForm: LayoutForm;
  quickReasons: Record<CenterStatus, string[]>;
  /** The record keeps no reason for its status, so none is asked. */
  noStatusReason?: boolean;
  /** The view shown first and after clearing the filters; «all» when not set. */
  defaultView?: string;
  load: (signal: AbortSignal) => Promise<RecordData<R>>;
  errors: (reason: unknown, writing: boolean) => string[];
  changeStatus: (id: string, periodId: string, rowVersion: string, status: CenterStatus, reason: string) => Promise<unknown>;
  remove: (id: string, periodId: string, rowVersion: string) => Promise<unknown>;
  exportRows: (rows: readonly R[], visible: readonly string[], all: readonly R[], periodId: string) => string | Promise<string>;
  importFile?: (file: File, periodId: string) => Promise<string>;
  /** An import with its own page; the toolbar opens it in a new tab. */
  importPage?: string;
  headerActions?: (writes: boolean) => ReactNode;
  rowActions?: (row: R, writes: boolean) => RowAction[];
  selectionActions?: (rows: R[], writes: boolean) => RowAction[];
  cardLine: (row: R) => string;
  renderDetail: (row: R, onClose: () => void, onEdit: () => void) => ReactNode;
};

export type RecordListProps = {
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit?: boolean;
  canDeactivate?: boolean;
  canDelete?: boolean;
  /** Keeps the remembered layout apart for each company. */
  storageKey: string;
  /** The company the list shows; the print chooser reads the shared layouts of this company. */
  companyId: string;
  /** Keeps an unsent column change of one user of this browser away from another. */
  userName?: string;
  onUnauthenticated: (error: unknown) => boolean;
};

const statusOf = Object.fromEntries(statusChoices.map((c) => [c.value, c])) as Record<CenterStatus, (typeof statusChoices)[number]>;
const statusVerb: Record<CenterStatus, string> = { active: 'فعال کردن', suspended: 'معلق کردن', inactive: 'غیرفعال کردن' };
const cellText = (row: object, id: string) => String((row as Record<string, unknown>)[id] ?? '');

function changeSummary(before: ReadonlyMap<string, string>, rows: readonly RecordRow[]): string {
  const added = rows.filter((row) => !before.has(row.id)).length;
  const changed = rows.filter((row) => before.has(row.id) && before.get(row.id) !== row.source.rowVersion).length;
  const now = new Set(rows.map((row) => row.id));
  const removed = [...before.keys()].filter((id) => !now.has(id)).length;
  return added + changed + removed === 0 ? 'تغییر تازه‌ای نیست.' : `${fa(added)} مورد تازه، ${fa(changed)} تغییریافته، ${fa(removed)} حذف‌شده.`;
}

type Drawer = 'filter' | 'cols' | 'detail' | null;
type Ask<R> = { rows: R[]; status: CenterStatus } | null;

export function RecordList<R extends RecordRow>({
  config,
  canCreate,
  canEdit = false,
  canDeactivate = false,
  canDelete = false,
  storageKey,
  companyId,
  userName = '',
  onUnauthenticated,
}: RecordListProps & { config: RecordListConfig<R> }) {
  const { columns, views, noun } = config;
  const columnIds = Object.keys(columns);
  const fileInput = useRef<HTMLInputElement | null>(null);
  /** Row versions before «دریافت تغییرات», to say what changed. */
  const compareWith = useRef<ReadonlyMap<string, string> | null>(null);
  const navigate = useNavigate();
  const root = useRef<HTMLDivElement>(null);
  useShortcuts(root);
  const [data, setData] = useState<RecordData<R> | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [view, setView] = useState<string>(config.defaultView ?? 'all');
  const [viewOpen, setViewOpen] = useState(false);
  const [status, setStatus] = useState<CenterStatus | ''>('');
  const [search, setSearch] = useState('');
  const [filterOn, setFilterOn] = useState(true);
  const [logic, setLogic] = useState<'and' | 'or'>('and');
  const [conditions, setConditions] = useState<Condition[]>([{ id: 1, field: config.filterFields[0]!, op: 'has', value: '' }]);
  const [columnFilters, setColumnFilters] = useState<Partial<Record<string, ColumnFilter>>>({});
  const [opsFor, setOpsFor] = useState<string | null>(null);
  const [filterRow, setFilterRow] = useState(true);
  const [group, setGroup] = useState<string[]>([]);
  const [folded, setFolded] = useState<Record<string, boolean>>({});
  const [sort, setSort] = useState<{ id: string; dir: 1 | -1 }>(config.defaultSort);
  const [picked, setPicked] = useState<string | null>(null);
  const [checked, setChecked] = useState<ReadonlySet<string>>(new Set());
  const [page, setPage] = useState(1);
  const focusRow = useRef<string | null>(null);
  useEffect(() => {
    if (!focusRow.current) return;
    document.querySelector<HTMLElement>(`[data-row-id="${CSS.escape(focusRow.current)}"]`)?.focus();
    focusRow.current = null;
  });
  const [size, setSize] = useState(10);
  const [dense, setDense] = useState(false);
  const [showStats, setShowStats] = useState(false);
  const [cardMode, setCardMode] = useState(false);
  const [drawer, setDrawer] = useState<Drawer>(null);
  const [menuFor, setMenuFor] = useState<string | null>(null);
  const [context, setContext] = useState<{ id: string; at: MenuPoint } | null>(null);
  const [ask, setAsk] = useState<Ask<R>>(null);
  const [reason, setReason] = useState('');
  const [askError, setAskError] = useState('');
  const [deleting, setDeleting] = useState<R[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [toast, setToast] = useState('');
  const [preferences, setPreferences] = useState<Preferences>(() => loadUserPreferences(storageKey, userName, columnIds, config.defaultHidden));
  const dragged = useRef<string | null>(null);

  const reload = useCallback(() => setAttempt((value) => value + 1), []);
  useStorageChanges(reload);
  const closeDrawer = useCallback(() => setDrawer(null), []);

  const saveLayout = useServerLayout(
    config.layoutForm,
    companyId,
    userName,
    `${storageKey}.unsent:${userName}`,
    (layout) =>
      setPreferences((current) => {
        const next = { ...current, ...fitLayout(layout, columnIds) };
        savePreferences(storageKey, next);
        return next;
      }),
    () => setToast(listText.layoutSaveFailed),
    onUnauthenticated,
  );
  const remember = (patch: Partial<Preferences>) => {
    const next = { ...preferences, ...patch };
    setPreferences(next);
    savePreferences(storageKey, next);
    if (patch.order || patch.hidden) saveLayout({ order: next.order, hidden: next.hidden });
  };

  useEffect(() => {
    const controller = new AbortController();
    setError(null);
    config.load(controller.signal).then(
      (next) => {
        if (controller.signal.aborted) return;
        setData(next);
        const before = compareWith.current;
        compareWith.current = null;
        if (before) setToast(changeSummary(before, next.rows));
        const ids = new Set(next.rows.map((row) => row.id));
        setChecked((current) => new Set([...current].filter((id) => ids.has(id))));
      },
      (failure: unknown) => {
        if (controller.signal.aborted || (failure instanceof UnauthenticatedError && onUnauthenticated(failure))) return;
        setError(config.errors(failure, false)[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [attempt, config, onUnauthenticated]);

  useEffect(() => {
    if (!menuFor && !viewOpen && !opsFor) return;
    const close = (event: Event) => {
      if (event instanceof globalThis.KeyboardEvent && event.key !== 'Escape') return;
      if (event.type === 'click' && (event.target as Element | null)?.closest('.pop, [aria-haspopup]')) return;
      setMenuFor(null);
      setViewOpen(false);
      setOpsFor(null);
    };
    document.addEventListener('click', close);
    document.addEventListener('keydown', close);
    return () => {
      document.removeEventListener('click', close);
      document.removeEventListener('keydown', close);
    };
  }, [menuFor, viewOpen, opsFor]);

  const writes = data?.allowsWrites === true;
  const all = data?.rows ?? [];
  const needle = fold(search);
  const viewed = all.filter(
    (row) => config.inView(row, view) && (!needle || config.searchKeys.some((key) => fold(cellText(row, key)).includes(needle))),
  );
  const shown = sortRows(
    applyFilters(
      viewed.filter((row) => !status || row.source.status === status),
      { logic, conditions: filterOn ? conditions : [], columnFilters },
    ),
    group,
    sort,
  );
  const pages = Math.max(1, Math.ceil(shown.length / size));
  const current = Math.min(page, pages);
  const pageRows = shown.slice((current - 1) * size, current * size);
  const visible = preferences.order.filter((id) => !preferences.hidden.includes(id));
  const grid = { gridTemplateColumns: `44px ${visible.map((id) => `minmax(0, ${columns[id]!.width}fr)`).join(' ')} 84px` };
  const checkedRows = shown.filter((row) => checked.has(row.id));
  const pickedRow = shown.find((row) => row.id === picked) ?? null;
  const targets = checkedRows.length > 0 ? checkedRows : pickedRow ? [pickedRow] : [];
  const live = filterOn ? liveConditions(conditions) : [];

  const openInNewTab = useOpenInNewTab();
  const open = (id: string) => openInNewTab(`${config.route}/${id}`);
  const create = () => openInNewTab(`${config.route}/new`);
  // «چاپ شناسنامه» of one row opens the same dialog with that row only; the print button offers the list.
  // The scopes are a snapshot of what the list showed when the dialog opened: the dialog keeps the records
  // it loaded at that moment, so a reload that lands while it is open must not add ids its records never had.
  const [printing, setPrinting] = useState<{ layoutId: string | null; rowId: string | null; listIds: string[]; listRecordId: string | null; checkedIds: string[] | null; groups: Record<string, string> | undefined } | null>(null);
  const listGroups = () => (group.length > 0 ? Object.fromEntries(shown.map((row) => [row.id, groupKey(row)])) : undefined);
  const snapshot = (layoutId: string | null, rowId: string | null) => ({
    layoutId,
    rowId,
    listIds: shown.map((row) => row.id),
    groups: listGroups(),
    listRecordId: rowId ?? pickedRow?.id ?? null,
    checkedIds: rowId === null ? checkedRows.map((row) => row.id) : null,
  });
  const openPrint = () => setPrinting(snapshot(null, null));
  const printScopes: PrintChoice[] = [
    ...(printing?.rowId ? [{ id: 'one', label: 'همین مورد', ids: [printing.rowId], recordId: printing.rowId }] : []),
    { id: 'all', label: 'همهٔ فهرست', ids: printing?.listIds ?? [], recordId: printing?.listRecordId ?? null, groups: printing?.groups },
    ...(printing?.checkedIds && printing.checkedIds.length > 0
      ? [{ id: 'checked', label: 'انتخاب‌شده‌ها', ids: printing.checkedIds, recordId: printing.checkedIds[0]!, groups: printing.groups }]
      : []),
  ];
  const toPrint = (layoutId: string | null, recordId: string | null) => {
    const groups = listGroups();
    requestPrint({ kind: config.print.kind, ids: shown.map((row) => row.id), layoutId, recordId, ...(groups ? { groups } : {}) });
    navigate(`${config.route}/print`);
  };

  /** Runs one write per row and reports what the server refused; rows are never changed only on screen. */
  async function runEach(rows: R[], action: (row: R) => Promise<unknown>, done: string) {
    setBusy(true);
    setToast('');
    let succeeded = 0;
    const refused: string[] = [];
    for (const row of rows) {
      try {
        await action(row);
        succeeded += 1;
      } catch (failure) {
        if (failure instanceof UnauthenticatedError && onUnauthenticated(failure)) return;
        refused.push(`${row.name}: ${config.errors(failure, true)[0]}`);
      }
    }
    setBusy(false);
    setChecked(new Set());
    setToast([succeeded ? `${fa(succeeded)} مورد ${done}` : '', ...refused].filter(Boolean).join(' · '));
    storageChanged();
  }

  const askStatus = (rows: R[], next: CenterStatus) => {
    setMenuFor(null);
    const changing = rows.filter((row) => row.source.status !== next);
    if (!data || changing.length === 0) return;
    if (next === 'active' || config.noStatusReason) {
      void runEach(changing, (row) => config.changeStatus(row.id, data.periodId, row.source.rowVersion, next, ''), `${statusLabel[next]} شد`);
      return;
    }
    setReason('');
    setAskError('');
    setAsk({ rows: changing, status: next });
  };

  /** One write that reports its own outcome: copy, export, import. */
  async function report(action: () => Promise<string>, changes: boolean) {
    setMenuFor(null);
    setBusy(true);
    setToast('');
    try {
      setToast(await action());
      if (changes) storageChanged();
    } catch (failure) {
      if (failure instanceof UnauthenticatedError && onUnauthenticated(failure)) return;
      setToast(config.errors(failure, true)[0] ?? '');
    } finally {
      setBusy(false);
    }
  }
  // Nothing is written yet: the new form opens filled, and the user saves it.
  const copy = (row: R) => openInNewTab(`${config.route}/new?from=${row.id}`);
  const copyText = (text: string) => {
    const refused = () => setToast('مرورگر اجازهٔ رونوشت نداد.');
    if (!navigator.clipboard) return refused();
    navigator.clipboard.writeText(text).then(() => setToast('رونوشت شد.'), refused);
  };
  const exportRows = (rows: R[]) => {
    if (!data) return;
    if (group.length > 0 && rows.length > 0) return void report(async () => exportGrouped(rows), false);
    void report(async () => config.exportRows(rows, visible, all, data.periodId), false);
  };
  /** A report of the visible columns under the list's headings; it is not the import file of the form. */
  const exportGrouped = (rows: R[]) => {
    const lines: string[][] = [];
    let heading: string | null = null;
    const counts = new Map<string, number>();
    for (const row of rows) counts.set(groupKey(row), (counts.get(groupKey(row)) ?? 0) + 1);
    for (const row of rows) {
      const key = groupKey(row);
      if (key !== heading) {
        heading = key;
        lines.push([`${key} (${fa(counts.get(key)!)} مورد)`]);
      }
      lines.push(visible.map((id) => cellText(row, id)));
    }
    downloadCsv(`${config.layoutForm}-grouped.csv`, toCsv(visible.map((id) => columns[id]!.label), lines));
    return listText.groupedExported(rows.length);
  };
  const receiveChanges = () => {
    compareWith.current = new Map(all.map((row) => [row.id, row.source.rowVersion]));
    reload();
  };

  const groupKey = (row: R) => group.map((id) => `${columns[id]!.label}: ${cellText(row, id)}`).join('  ‹  ');
  const dropColumn = (event: DragEvent, target: string) => {
    event.preventDefault();
    const from = dragged.current;
    dragged.current = null;
    if (!from || from === target) return;
    const order = [...preferences.order];
    const at = order.indexOf(target);
    order.splice(order.indexOf(from), 1);
    order.splice(at, 0, from);
    remember({ order });
  };

  const rowKey = (event: KeyboardEvent<HTMLDivElement>, row: R) => {
    if (event.target !== event.currentTarget) return;
    if (event.key === 'Enter') return open(row.id);
    if (event.key !== 'ArrowDown' && event.key !== 'ArrowUp') return;
    event.preventDefault();
    const index = shown.findIndex((x) => x.id === row.id) + (event.key === 'ArrowDown' ? 1 : -1);
    const next = shown[index];
    if (!next) return;
    setPicked(next.id);
    setPage(Math.floor(index / size) + 1);
    // The next row may be on another page, so focus it once that page is on screen.
    focusRow.current = next.id;
  };

  const menuItem = (label: string, icon: IconName, run: () => void, danger = false) => (
    <button
      key={label}
      type="button"
      role="menuitem"
      className={danger ? 'mi danger' : 'mi'}
      onClick={(event) => {
        event.stopPropagation();
        setMenuFor(null);
        run();
      }}
    >
      <Icon name={icon} size={16} />
      {label}
    </button>
  );
  const keyProps = (label: string, id?: ShortcutId) =>
    id ? { title: withKeys(label, id), 'data-shortcut': id, 'aria-keyshortcuts': shortcutKeys[id] } : { title: label };
  const cell = (row: R, id: string): ReactNode => {
    if (id === 'status') {
      const look = statusOf[row.source.status];
      return (
        <span className="status-cell" title={row.source.statusReason}>
          <span className={`sc-status-${row.source.status}`}>
            <Icon name={look.icon} size={17} stroke={1.9} />
          </span>
          <span>
            <span>{row.status}</span>
            {!dense && row.source.statusReason ? <span className="why">{row.source.statusReason}</span> : null}
          </span>
        </span>
      );
    }
    if (id === 'name') {
      return (
        <button
          type="button"
          className="row-name"
          onClick={(event) => {
            event.stopPropagation();
            setPicked(row.id);
          }}
          onKeyDown={(event) => {
            if (event.key === 'Enter') {
              event.preventDefault();
              open(row.id);
            }
          }}
        >
          {row.name}
        </button>
      );
    }
    return <span className={id === 'code' ? 'code-cell' : undefined}>{cellText(row, id)}</span>;
  };

  const rowItems = (row: R): MenuItem[] => [
    { label: writes && canEdit ? 'ویرایش' : 'مشاهده', icon: writes && canEdit ? 'edit' : 'eye', run: () => open(row.id) },
    {
      label: 'نمای سریع',
      icon: 'eye',
      run: () => {
        setPicked(row.id);
        setDrawer('detail');
      },
    },
    ...(writes && canCreate ? [{ label: 'کپی', icon: 'copy' as const, run: () => copy(row) }] : []),
    ...(config.rowActions?.(row, writes) ?? []),
    { label: 'رونوشت کد و عنوان', icon: 'clip', run: () => copyText(`${row.code}\t${row.name}`) },
    { label: 'خروجی Excel', icon: 'export', run: () => exportRows([row]) },
    { label: 'چاپ شناسنامه', icon: 'print', run: () => setPrinting(snapshot('card', row.id)) },
    ...(writes && canDeactivate
      ? statusChoices
          .filter((choice) => choice.value !== row.source.status)
          .map((choice) => ({ label: statusVerb[choice.value], icon: choice.icon, run: () => askStatus([row], choice.value) }))
      : []),
    ...(writes && canDelete ? [{ label: 'حذف', icon: 'trash' as const, run: () => setDeleting([row]), danger: true }] : []),
  ];
  /** A right click on one of several ticked rows acts on all of them. */
  const selectionItems = (rows: R[]): MenuItem[] => [
    ...(config.selectionActions?.(rows, writes) ?? []),
    { label: 'رونوشت کدها و عنوان‌ها', icon: 'clip', run: () => copyText(rows.map((row) => `${row.code}\t${row.name}`).join('\n')) },
    { label: 'خروجی Excel', icon: 'export', run: () => exportRows(rows) },
    ...(writes && canDeactivate
      ? statusChoices.map((choice) => ({ label: statusVerb[choice.value], icon: choice.icon, run: () => askStatus(rows, choice.value) }))
      : []),
    ...(writes && canDelete ? [{ label: 'حذف انتخاب‌شده‌ها', icon: 'trash' as const, run: () => setDeleting(rows), danger: true }] : []),
    { label: 'برداشتن انتخاب', icon: 'x', run: () => setChecked(new Set()) },
  ];

  const lines: ReactNode[] = [];
  let previous: string | null = null;
  pageRows.forEach((row, index) => {
    const key = groupKey(row);
    if (group.length > 0 && key !== previous) {
      previous = key;
      const count = shown.filter((other) => groupKey(other) === key).length;
      lines.push(
        <button key={`group:${key}`} type="button" className="group-line" aria-expanded={!folded[key]} onClick={() => setFolded({ ...folded, [key]: !folded[key] })}>
          {folded[key] ? '＋' : '−'} {key} ({fa(count)} مورد)
        </button>,
      );
    }
    if (group.length > 0 && folded[key]) return;
    lines.push(
      <div
        key={row.id}
        role="row"
        tabIndex={0}
        className={`row line${row.source.status === 'inactive' ? ' off' : ''}${checked.has(row.id) ? ' marked' : ''}`}
        data-row-id={row.id}
        aria-selected={picked === row.id}
        title="برای ویرایش دوبار کلیک کنید"
        style={{ ...grid, minHeight: dense ? 36 : 52 }}
        onClick={() => {
          setPicked(row.id);
          setMenuFor(null);
        }}
        onDoubleClick={() => open(row.id)}
        onKeyDown={(event) => rowKey(event, row)}
        onContextMenu={(event) => {
          event.preventDefault();
          setPicked(row.id);
          setMenuFor(null);
          setContext({ id: row.id, at: menuPoint(event) });
        }}
      >
        <div role="cell">
          <input
            type="checkbox"
            aria-label={`انتخاب ${row.name}`}
            checked={checked.has(row.id)}
            onClick={(event) => event.stopPropagation()}
            onChange={(event) => {
              const next = new Set(checked);
              if (event.target.checked) next.add(row.id);
              else next.delete(row.id);
              setChecked(next);
            }}
          />
        </div>
        {visible.map((id) => (
          <div key={id} role="cell" className="cell">
            {cell(row, id)}
          </div>
        ))}
        <div role="cell" className="row-actions">
          <button
            type="button"
            className="ib rb"
            title="نمای سریع"
            aria-label={`نمای سریع ${row.name}`}
            onClick={(event) => {
              event.stopPropagation();
              setPicked(row.id);
              setDrawer('detail');
            }}
          >
            <Icon name="eye" size={17} />
          </button>
          <button
            type="button"
            className="ib rb"
            title="عملیات بیشتر"
            aria-label={`عملیات ${row.name}`}
            aria-haspopup="menu"
            aria-expanded={menuFor === row.id}
            onClick={(event) => {
              event.stopPropagation();
              setMenuFor(menuFor === row.id ? null : row.id);
            }}
          >
            <Icon name="more" size={17} />
          </button>
          {menuFor === row.id ? (
            <div role="menu" className={index >= 5 ? 'pop row-menu up' : 'pop row-menu'}>
              {rowItems(row).map((item) => menuItem(item.label, item.icon, item.run, item.danger))}
            </div>
          ) : null}
        </div>
      </div>,
    );
  });

  const chips: { key: string; text: string; remove: () => void }[] = [];
  if (search) chips.push({ key: 'q', text: `جستجو: ${search}`, remove: () => setSearch('') });
  for (const c of live) {
    chips.push({
      key: `c${c.id}`,
      text: `${columns[c.field]!.label} ${operatorLabel(c.op)} ${c.value}`,
      remove: () => setConditions(conditions.filter((x) => x.id !== c.id)),
    });
  }
  for (const id of columnIds) {
    const filter = columnFilters[id];
    if (filter?.value || filter?.op) {
      chips.push({
        key: `f${id}`,
        text: `${columns[id]!.label}: ${filter.value || operatorLabel(filter.op ?? columnDefaultOp(id))}`,
        remove: () => setColumnFilters(({ [id]: _gone, ...rest }) => rest),
      });
    }
  }
  const clearFilters = () => {
    setSearch('');
    setStatus('');
    setView(config.defaultView ?? 'all');
    setColumnFilters({});
    setConditions([{ id: 1, field: config.filterFields[0]!, op: 'has', value: '' }]);
    setPage(1);
  };

  const filterColumn = (id: string, patch: ColumnFilter) => {
    setColumnFilters((filters) => ({ ...filters, [id]: { ...filters[id], ...patch } }));
    setPage(1);
  };
  const toggleDrawer = (next: Drawer) => {
    setDrawer(drawer === next ? null : next);
    setOpsFor(null);
    setViewOpen(false);
  };

  // Edit and copy work on exactly one record; status and delete on one or more.
  const one = targets.length === 1 ? targets[0] : undefined;
  const when = (allowed: unknown, run: () => void): ToolAction => ({ run, disabled: !allowed || busy });
  const toolActions: Partial<Record<ToolId, ToolAction>> = {
    new: when(canCreate && writes, create),
    edit: { ...when(one, () => one && open(one.id)), label: writes && canEdit ? 'ویرایش' : 'مشاهده' },
    // A single record is deleted on its own tab, where it is in full view; several are confirmed here.
    delete: when(writes && canDelete && targets.length > 0, () => (one ? navigate(`${config.route}/${one.id}?delete`) : setDeleting(targets))),
    copy: when(writes && canCreate && one, () => one && copy(one)),
    print: { run: openPrint, pressed: printing !== null },
    stats: { run: () => setShowStats(!showStats), pressed: showStats },
    reload: {
      run: () => {
        reload();
        setToast('فهرست دوباره بارگذاری شد.');
      },
    },
    changes: { run: receiveChanges },
    ...Object.fromEntries(
      statusChoices.map((choice) => [choice.value, when(writes && canDeactivate && targets.length > 0, () => askStatus(targets, choice.value))]),
    ),
    advancedFilter: { run: () => toggleDrawer('filter'), pressed: drawer === 'filter' },
    filterRow: { run: () => setFilterRow(!filterRow), pressed: filterRow },
    columns: { run: () => toggleDrawer('cols'), pressed: drawer === 'cols' },
    groups: {
      run: () => {
        if (group.length === 0) return setToast('ابتدا یک ستون را برای گروه‌بندی بکشید.');
        const closeAll = shown.some((row) => !folded[groupKey(row)]);
        setFolded(Object.fromEntries(shown.map((row) => [groupKey(row), closeAll])));
      },
    },
    dense: { run: () => setDense(!dense), pressed: dense },
    cards: { run: () => setCardMode(!cardMode), pressed: cardMode },
    selectAll: { run: () => setChecked(new Set(shown.map((row) => row.id))) },
    count: { run: () => setToast(`${fa(shown.length)} رکورد در ${fa(pages)} صفحه (از ${fa(all.length)} رکورد).`) },
    import: when(writes && canCreate && (config.importPage || config.importFile), () =>
      config.importPage ? openInNewTab(config.importPage) : fileInput.current?.click(),
    ),
    // Ticked rows export exactly themselves; a row that only has the focus does not narrow the export.
    export: { run: () => exportRows(checkedRows.length > 0 ? checkedRows : shown) },
    design: { run: () => toPrint(null, null) },
    help: {
      run: () => setToast('دوبار کلیک: ویرایش. با نگه داشتن Alt یا Ctrl کلید هر دکمه نمایش داده می‌شود.'),
    },
  };

  return (
    <div className="sc ls" ref={root}>
      <div className="panel">
      <div className="hd">
        <span className="hd-badge" aria-hidden="true">{data ? fa(all.length) : '—'}</span>
        <div className="flex min-w-0 flex-col gap-0.5">
          <h1 className="page-title">{config.label}</h1>
          <span className="crumb">{config.crumb}</span>
        </div>
        <div className="grow" />
        {data ? (
            <div className="quick">
              <span>جستجو</span>
              <input
                className="in"
                aria-label="جستجوی سریع"
                {...keyProps('جستجوی سریع', 'search')}
                placeholder={config.searchPlaceholder}
                value={search}
                onChange={(event) => {
                  setSearch(event.target.value);
                  setPage(1);
                }}
              />
            </div>
        ) : null}
        {config.headerActions?.(writes)}
      </div>

      {data && !writes ? (
        <div role="status" className="closed-note">
          دورهٔ مالی بسته است؛ اطلاعات فقط قابل مشاهده است.
        </div>
      ) : null}
      {error ? <ErrorState message={error} onRetry={reload} /> : null}
      {!data && !error ? <LoadingState label={config.loadingText} /> : null}

      {data ? (
        <section aria-label="فهرست">
          <div className="tools">
            <Toolbar
              kind="list"
              label="ابزار فهرست"
              actions={toolActions}
              extra={config.selectionActions?.(targets, writes).map((action) => (
                <ExtraTool key={action.label} label={action.label} disabled={busy || targets.length === 0} onClick={action.run} />
              ))}
            />
          </div>
          {showStats ? (
          <div className="ls-top">
            <div role="group" aria-label="وضعیت" className="segments">
              {(['', 'active', 'suspended', 'inactive'] as const).map((value) => (
                <button
                  key={value}
                  type="button"
                  className="st"
                  aria-pressed={status === value}
                  onClick={() => {
                    setStatus(value);
                    setPage(1);
                  }}
                >
                  <span className={value ? `sc-status-${value}` : 'muted'}>
                    <Icon name={value ? statusOf[value].icon : 'list'} size={16} stroke={1.9} />
                  </span>
                  {value ? statusLabel[value] : 'همه'}
                  <span className="n">{fa(value ? viewed.filter((row) => row.source.status === value).length : viewed.length)}</span>
                </button>
              ))}
            </div>
          </div>
          ) : null}
        <div className="anchor repbar">
          <h2 tabIndex={-1}>
            <button type="button" className="view-switch" aria-haspopup="menu" aria-expanded={viewOpen} onClick={() => setViewOpen(!viewOpen)}>
              {views.find(([id]) => id === view)?.[1]}
              <Icon name="chev" size={17} />
            </button>
          </h2>
          {viewOpen ? (
            <div role="menu" className="pop view-menu">
              {views.map(([id, label]) => (
                <button
                  key={id}
                  type="button"
                  role="menuitemradio"
                  aria-checked={view === id}
                  className="mi"
                  onClick={() => {
                    setView(id);
                    setViewOpen(false);
                    setStatus('');
                    setPage(1);
                    const shows = config.viewColumns?.[id];
                    if (shows) remember({ hidden: preferences.hidden.filter((x) => x !== shows) });
                  }}
                >
                  {label}
                </button>
              ))}
            </div>
          ) : null}
        </div>
          {targets.length > 0 ? (
            <div className="selection-line">
                <b>{fa(targets.length)} انتخاب‌شده</b>
                <button
                  type="button"
                  className="tb"
                  title="لغو انتخاب"
                  aria-label="لغو انتخاب"
                  onClick={() => {
                    setChecked(new Set());
                    setPicked(null);
                  }}
                >
                  <Icon name="x" size={15} />
                </button>
            </div>
          ) : null}

          {chips.length > 0 ? (
            <div className="chips">
              {chips.map((chip) => (
                <span key={chip.key} className="chip">
                  {chip.text}
                  <button type="button" className="tb" aria-label={`برداشتن فیلتر ${chip.text}`} onClick={chip.remove}>
                    <Icon name="x" size={13} />
                  </button>
                </span>
              ))}
              <button type="button" className="tb danger" onClick={clearFilters}>
                پاک‌کردن همه
              </button>
            </div>
          ) : null}

          {!cardMode ? (
            <>
              <div
                className={group.length === 0 ? 'group-bar idle' : 'group-bar'}
                onDragOver={(event) => event.preventDefault()}
                onDrop={(event) => {
                  event.preventDefault();
                  const id = dragged.current;
                  dragged.current = null;
                  if (id && !group.includes(id)) {
                    setGroup([...group, id]);
                    setPage(1);
                  }
                }}
              >
                {group.length === 0 ? <span>برای گروه‌بندی، سرستون را به اینجا بکشید</span> : null}
                {group.map((id) => (
                  <span key={id} className="group-chip">
                    {columns[id]!.label}
                    <button type="button" className="tb" aria-label={`برداشتن گروه‌بندی ${columns[id]!.label}`} onClick={() => setGroup(group.filter((x) => x !== id))}>
                      <Icon name="x" size={13} />
                    </button>
                  </span>
                ))}
              </div>
              <div className="table-scroll">
                <div role="table" aria-label={config.label}>
                  <div role="row" className="head" style={grid}>
                    <div role="columnheader">
                      <input
                        type="checkbox"
                        aria-label="انتخاب همه"
                        checked={shown.length > 0 && shown.every((row) => checked.has(row.id))}
                        onChange={(event) => setChecked(new Set(event.target.checked ? shown.map((row) => row.id) : []))}
                      />
                    </div>
                    {visible.map((id) => {
                      const filter = columnFilters[id] ?? {};
                      const op = filter.op ?? columnDefaultOp(id);
                      const label = columns[id]!.label;
                      return (
                        <div
                          key={id}
                          role="columnheader"
                          aria-sort={sort.id === id ? (sort.dir > 0 ? 'ascending' : 'descending') : undefined}
                          draggable
                          onDragStart={(event) => {
                            dragged.current = id;
                            event.dataTransfer?.setData('text/plain', id);
                          }}
                          onDragOver={(event) => event.preventDefault()}
                          onDrop={(event) => dropColumn(event, id)}
                        >
                          <button type="button" className="sort" onClick={() => setSort({ id, dir: sort.id === id ? (sort.dir === 1 ? -1 : 1) : 1 })}>
                            {label} {sort.id === id ? (sort.dir > 0 ? '▲' : '▼') : ''}
                          </button>
                          {filterRow ? (
                            <div className="filter-cell">
                              {id === 'status' ? (
                                <select className="fin" aria-label="فیلتر وضعیت" value={filter.value ?? ''} onChange={(event) => filterColumn(id, { value: event.target.value })}>
                                  <option value="">همه</option>
                                  {Object.values(statusLabel).map((name) => (
                                    <option key={name} value={name}>
                                      {name}
                                    </option>
                                  ))}
                                </select>
                              ) : (
                                <input className="fin" aria-label={`فیلتر ${label}`} value={filter.value ?? ''} onChange={(event) => filterColumn(id, { value: event.target.value })} />
                              )}
                              <button
                                type="button"
                                className="ib op"
                                title={`عملگر فیلتر: ${operatorLabel(op)}`}
                                aria-label={`عملگر فیلتر ${label}: ${operatorLabel(op)}`}
                                aria-haspopup="menu"
                                aria-expanded={opsFor === id}
                                onClick={() => setOpsFor(opsFor === id ? null : id)}
                              >
                                <Icon name="rows" size={14} />
                              </button>
                              {opsFor === id ? (
                                <div role="menu" className="pop ops-menu">
                                  <button
                                    type="button"
                                    role="menuitem"
                                    className="mi"
                                    onClick={() => {
                                      setColumnFilters(({ [id]: _gone, ...rest }) => rest);
                                      setOpsFor(null);
                                    }}
                                  >
                                    بدون فیلتر
                                  </button>
                                  {operators.map(([key, name]) => (
                                    <button
                                      key={key}
                                      type="button"
                                      role="menuitemradio"
                                      aria-checked={key === op}
                                      className="mi"
                                      onClick={() => {
                                        filterColumn(id, { op: key });
                                        setOpsFor(null);
                                      }}
                                    >
                                      {name}
                                    </button>
                                  ))}
                                </div>
                              ) : null}
                            </div>
                          ) : null}
                        </div>
                      );
                    })}
                    <div role="columnheader" aria-label="عملیات" />
                  </div>
                  {lines}
                  {shown.length === 0 ? (
                    <div className="empty">{all.length === 0 ? config.emptyText : 'موردی پیدا نشد. فیلترها را پاک کنید.'}</div>
                  ) : null}
                </div>
              </div>
            </>
          ) : (
            <div className="cards">
              {pageRows.map((row) => (
                <button
                  key={row.id}
                  type="button"
                  className="card"
                  onClick={() => {
                    setPicked(row.id);
                    setDrawer('detail');
                  }}
                  onDoubleClick={() => open(row.id)}
                >
                  <span className="card-top">
                    <b>{row.name}</b>
                    <span className="muted">{row.code}</span>
                  </span>
                  <span className="muted">
                    {config.cardLine(row)}
                  </span>
                  <span className="status-cell">
                    <span className={`sc-status-${row.source.status}`}>
                      <Icon name={statusOf[row.source.status].icon} size={16} stroke={1.9} />
                    </span>
                    {row.status}
                  </span>
                </button>
              ))}
            </div>
          )}

          <div className="pager">
            <span>
              {shown.length ? `موارد ${fa((current - 1) * size + 1)} تا ${fa(Math.min(current * size, shown.length))} از ${fa(shown.length)}` : 'بدون مورد'}
            </span>
            <span role="status" className="toast">
              {busy ? 'در حال انجام…' : toast}
            </span>
            <div className="row-gap">
              <button type="button" className="tb" aria-label="صفحهٔ اول" disabled={current === 1} onClick={() => setPage(1)}>
                «
              </button>
              <button type="button" className="tb" aria-label="صفحهٔ قبل" disabled={current === 1} onClick={() => setPage(current - 1)}>
                ‹
              </button>
              <span>
                صفحهٔ {fa(current)} از {fa(pages)}
              </span>
              <button type="button" className="tb" aria-label="صفحهٔ بعد" disabled={current === pages} onClick={() => setPage(current + 1)}>
                ›
              </button>
              <button type="button" className="tb" aria-label="صفحهٔ آخر" disabled={current === pages} onClick={() => setPage(pages)}>
                »
              </button>
              <select
                className="in narrow"
                aria-label="تعداد در صفحه"
                value={size}
                onChange={(event) => {
                  setSize(Number(event.target.value));
                  setPage(1);
                }}
              >
                {[10, 20, 50].map((n) => (
                  <option key={n} value={n}>
                    {fa(n)}
                  </option>
                ))}
              </select>
            </div>
          </div>
        </section>
      ) : null}
      </div>

      {printing ? <PrintDialog profile={config.print} storageKey={storageKey} scopes={printScopes} companyId={companyId} layoutId={printing.layoutId} onClose={() => setPrinting(null)} /> : null}
      {drawer === 'filter' ? (
        <FilterDrawer
          columns={columns}
          fields={config.filterFields}
          on={filterOn}
          logic={logic}
          conditions={conditions}
          saved={preferences.filters}
          onClose={closeDrawer}
          onSaved={(filters) => remember({ filters })}
          onChange={(next) => {
            if (next.on !== undefined) setFilterOn(next.on);
            if (next.logic) setLogic(next.logic);
            if (next.conditions) setConditions(next.conditions);
            setPage(1);
          }}
        />
      ) : null}
      {drawer === 'cols' ? (
        <ColumnsDrawer
          columns={columns}
          preferences={preferences}
          onClose={closeDrawer}
          onChange={remember}
          onReset={() => {
            const { order, hidden } = defaultPreferences(columnIds, config.defaultHidden);
            remember({ order, hidden });
            setGroup([]);
          }}
        />
      ) : null}
      {drawer === 'detail' && pickedRow ? config.renderDetail(pickedRow, closeDrawer, () => open(pickedRow.id)) : null}

      {config.importFile ? (
        <input
          ref={fileInput}
          type="file"
          accept=".xlsx"
          className="hidden"
          aria-label="فایل Excel"
          onChange={(event) => {
            const file = event.target.files?.[0];
            event.target.value = '';
            const run = config.importFile;
            if (file && run && data) void report(() => run(file, data.periodId), true);
          }}
        />
      ) : null}

      {(() => {
        const row = context ? shown.find((entry) => entry.id === context.id) : undefined;
        if (!context || !row) return null;
        const many = checked.has(row.id) && checkedRows.length > 1;
        return (
          <ContextMenu
            key={`${context.id}:${context.at.x}:${context.at.y}`}
            at={context.at}
            title={many ? `${fa(checkedRows.length)} ${noun} انتخاب شده` : row.name}
            {...(many ? {} : { code: row.code, note: row.status })}
            items={many ? selectionItems(checkedRows) : rowItems(row)}
            onClose={() => setContext(null)}
          />
        );
      })()}

      <ConfirmDialog
        open={ask !== null}
        tone="default"
        title={ask ? statusVerb[ask.status] : ''}
        confirmLabel="ثبت"
        cancelLabel="انصراف"
        onCancel={() => setAsk(null)}
        onConfirm={() => {
          if (!ask || !data) return;
          const text = reason.trim();
          if (!text) {
            setAskError('دلیل را بنویسید تا در تاریخچه بماند.');
            return;
          }
          const { rows, status: next } = ask;
          setAsk(null);
          void runEach(rows, (row) => config.changeStatus(row.id, data.periodId, row.source.rowVersion, next, text), `«${statusLabel[next]}» شد`);
        }}
      >
        {ask ? (
          <div className="sc ask">
            <div className="muted">{ask.rows.length === 1 ? ask.rows[0]?.name : `${fa(ask.rows.length)} ${noun}`}</div>
            {ask.status === 'suspended' ? <div className="warn">بعد از معلق شدن، سند جدید ثبت نمی‌شود.</div> : null}
            <div className="row-gap wrap">
              {config.quickReasons[ask.status].map((text) => (
                <button
                  key={text}
                  type="button"
                  className="chip"
                  onClick={() => {
                    setReason(text);
                    setAskError('');
                  }}
                >
                  {text}
                </button>
              ))}
            </div>
            <label className="l">
              دلیل *
              <textarea
                className="in"
                maxLength={500}
                value={reason}
                onChange={(event) => {
                  setReason(event.target.value);
                  setAskError('');
                }}
              />
            </label>
            <div role="status" className="ask-error">
              {askError}
            </div>
          </div>
        ) : null}
      </ConfirmDialog>
      <ConfirmDialog
        open={deleting !== null}
        tone="danger"
        title={`حذف ${config.title}`}
        confirmLabel="حذف"
        cancelLabel="انصراف"
        onCancel={() => setDeleting(null)}
        onConfirm={() => {
          if (!deleting || !data) return;
          const rows = deleting;
          setDeleting(null);
          setPicked(null);
          setDrawer(null);
          void runEach(rows, (row) => config.remove(row.id, data.periodId, row.source.rowVersion), 'حذف شد');
        }}
      >
        {deleting ? (
          <p>
            {deleting.length === 1 ? `«${deleting[0]?.name}»` : `${fa(deleting.length)} ${noun} (${deleting.map((row) => row.name).join('، ')})`} حذف شود؟ {config.deleteNote}
          </p>
        ) : null}
      </ConfirmDialog>
    </div>
  );
}
