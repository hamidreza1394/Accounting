import { useCallback, useEffect, useRef, useState, type DragEvent, type KeyboardEvent, type ReactNode } from 'react';
import { UnauthenticatedError } from '@/api/client';
import { ErrorState, LoadingState } from '@/components/Feedback';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { formatDateTime } from '@/lib/format';
import { useNavigate } from '@/lib/router';
import {
  changeStatus,
  deleteCenter,
  loadCenter,
  loadCenters,
  loadOptions,
  saveCenter,
  statusLabel,
  storageErrors,
  type CenterList,
  type CenterStatus,
} from './api';
import { storageChanged, useStorageChanges } from './changes';
import { draftOf, fa, normalizedName, statusChoices } from './formModel';
import { Icon, type IconName } from './icons';
import { ColumnsDrawer, DetailDrawer, FilterDrawer, PrintDrawer } from './ListDrawers';
import {
  applyFilters,
  columnDefaultOp,
  columnIds,
  columns,
  defaultPreferences,
  fold,
  inView,
  listRows,
  liveConditions,
  loadPreferences,
  operatorLabel,
  operators,
  savePreferences,
  sortRows,
  toCsv,
  views,
  type ColumnFilter,
  type ColumnId,
  type Condition,
  type ListRow,
  type Preferences,
  type ViewId,
} from './listModel';
import { requestPrint } from './printModel';
import { regionTree } from './regionTree';
import './storage.css';

export const centersRoute = '/inventory/storage-centers';

export type StorageCentersPageProps = {
  /** UI hints; the server authorizes every request again. */
  canCreate: boolean;
  canEdit?: boolean;
  canDeactivate?: boolean;
  canDelete?: boolean;
  /** Keeps the remembered layout apart for each company. */
  storageKey?: string;
  onUnauthenticated: (error: unknown) => boolean;
};

const statusOf = Object.fromEntries(statusChoices.map((c) => [c.value, c])) as Record<CenterStatus, (typeof statusChoices)[number]>;
const statusVerb: Record<CenterStatus, string> = { active: 'فعال کردن', suspended: 'معلق کردن', inactive: 'غیرفعال کردن' };
const quickReasons: Record<CenterStatus, string[]> = {
  active: [],
  suspended: ['تعمیرات', 'انبارگردانی', 'بررسی مدیریت'],
  inactive: ['تعطیلی مرکز', 'ادغام با مرکز دیگر', 'پایان قرارداد'],
};

type Drawer = 'filter' | 'cols' | 'print' | 'detail' | null;
type Ask = { rows: ListRow[]; status: CenterStatus } | null;

export function StorageCentersPage({
  canCreate,
  canEdit = false,
  canDeactivate = false,
  canDelete = false,
  storageKey = 'farano.storageCenters',
  onUnauthenticated,
}: StorageCentersPageProps) {
  const navigate = useNavigate();
  const [data, setData] = useState<CenterList | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [attempt, setAttempt] = useState(0);
  const [view, setView] = useState<ViewId>('all');
  const [viewOpen, setViewOpen] = useState(false);
  const [status, setStatus] = useState<CenterStatus | ''>('');
  const [search, setSearch] = useState('');
  const [filterOn, setFilterOn] = useState(true);
  const [logic, setLogic] = useState<'and' | 'or'>('and');
  const [conditions, setConditions] = useState<Condition[]>([{ id: 1, field: 'name', op: 'has', value: '' }]);
  const [columnFilters, setColumnFilters] = useState<Partial<Record<ColumnId, ColumnFilter>>>({});
  const [opsFor, setOpsFor] = useState<ColumnId | null>(null);
  const [filterRow, setFilterRow] = useState(true);
  const [group, setGroup] = useState<ColumnId[]>([]);
  const [folded, setFolded] = useState<Record<string, boolean>>({});
  const [sort, setSort] = useState<{ id: ColumnId; dir: 1 | -1 }>({ id: 'code', dir: -1 });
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
  const [cardMode, setCardMode] = useState(false);
  const [drawer, setDrawer] = useState<Drawer>(null);
  const [menuFor, setMenuFor] = useState<string | null>(null);
  const [ask, setAsk] = useState<Ask>(null);
  const [reason, setReason] = useState('');
  const [askError, setAskError] = useState('');
  const [deleting, setDeleting] = useState<ListRow[] | null>(null);
  const [busy, setBusy] = useState(false);
  const [toast, setToast] = useState('');
  const [preferences, setPreferences] = useState<Preferences>(() => loadPreferences(storageKey));
  const dragged = useRef<ColumnId | null>(null);

  const reload = useCallback(() => setAttempt((value) => value + 1), []);
  useStorageChanges(reload);
  const closeDrawer = useCallback(() => setDrawer(null), []);

  const remember = (patch: Partial<Preferences>) => {
    const next = { ...preferences, ...patch };
    setPreferences(next);
    savePreferences(storageKey, next);
  };

  useEffect(() => {
    const controller = new AbortController();
    setError(null);
    loadCenters(controller.signal).then(
      (next) => {
        if (controller.signal.aborted) return;
        setData(next);
        const ids = new Set(next.items.map((item) => item.id));
        setChecked((current) => new Set([...current].filter((id) => ids.has(id))));
      },
      (failure: unknown) => {
        if (controller.signal.aborted || (failure instanceof UnauthenticatedError && onUnauthenticated(failure))) return;
        setError(storageErrors(failure, false)[0] ?? null);
      },
    );
    return () => controller.abort();
  }, [attempt, onUnauthenticated]);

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
  const paths = new Map(regionTree(data?.regions ?? []).map((node) => [node.id, node.path]));
  const all = listRows(data?.items ?? [], paths, formatDateTime);
  const needle = fold(search);
  const viewed = all.filter(
    (row) => inView(row, view) && (!needle || [row.name, row.code, row.region, row.phone].some((value) => fold(value).includes(needle))),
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
  const grid = { gridTemplateColumns: `44px ${visible.map((id) => `minmax(0, ${columns[id].width}fr)`).join(' ')} 84px` };
  const checkedRows = shown.filter((row) => checked.has(row.id));
  const pickedRow = shown.find((row) => row.id === picked) ?? null;
  const targets = checkedRows.length > 0 ? checkedRows : pickedRow ? [pickedRow] : [];
  const live = filterOn ? liveConditions(conditions) : [];

  const open = (id: string) => navigate(`${centersRoute}/${id}`);
  const create = () => navigate(`${centersRoute}/new`);
  const toPrint = (layoutId: string | null, centerId: string | null) => {
    requestPrint({ ids: shown.map((row) => row.id), layoutId, centerId });
    navigate(`${centersRoute}/print`);
  };

  /** Runs one write per row and reports what the server refused; rows are never changed only on screen. */
  async function runEach(rows: ListRow[], action: (row: ListRow) => Promise<unknown>, done: string) {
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
        refused.push(`${row.name}: ${storageErrors(failure, true)[0]}`);
      }
    }
    setBusy(false);
    setChecked(new Set());
    setToast([succeeded ? `${fa(succeeded)} مورد ${done}` : '', ...refused].filter(Boolean).join(' · '));
    storageChanged();
  }

  const askStatus = (rows: ListRow[], next: CenterStatus) => {
    setMenuFor(null);
    const changing = rows.filter((row) => row.source.status !== next);
    if (!data || changing.length === 0) return;
    if (next === 'active') {
      void runEach(changing, (row) => changeStatus(row.id, data.periodId, row.source.rowVersion, next, ''), 'فعال شد');
      return;
    }
    setReason('');
    setAskError('');
    setAsk({ rows: changing, status: next });
  };

  const copy = async (row: ListRow) => {
    setMenuFor(null);
    if (!data) return;
    setBusy(true);
    setToast('');
    try {
      const [detail, options] = await Promise.all([loadCenter(row.id), loadOptions()]);
      if (!options.nextCode) {
        setToast('کد خالی باقی نمانده است.');
        return;
      }
      const taken = new Set(all.map((other) => normalizedName(other.name)));
      let name = `${detail.name} (رونوشت)`;
      for (let n = 2; taken.has(normalizedName(name)); n += 1) name = `${detail.name} (رونوشت ${fa(n)})`;
      // A warehouse belongs to one center only, and notes and messages belong to the original.
      const draft = draftOf(detail);
      await saveCenter(null, data.periodId, null, {
        ...draft,
        code: options.nextCode,
        name,
        status: 'active',
        statusReason: '',
        tafsiliCode: '',
        tafsiliTitle: '',
        tafsiliSecondTitle: '',
        tafsiliClassification: '',
        tafsiliParentCode: '',
        tafsiliCurrency: '',
        warehouseIds: [],
        dockPairs: [],
        docks: draft.docks.map((dock) => ({ ...dock, id: null })),
        notes: [],
        messages: [],
      });
      setToast(`رونوشت «${name}» ساخته شد.`);
      storageChanged();
    } catch (failure) {
      if (failure instanceof UnauthenticatedError && onUnauthenticated(failure)) return;
      setToast(storageErrors(failure, true)[0] ?? '');
    } finally {
      setBusy(false);
    }
  };

  const exportCsv = () => {
    const csv = toCsv(
      visible.map((id) => columns[id].label),
      shown.map((row) => visible.map((id) => row[id])),
    );
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'storage-centers.csv';
    link.click();
    URL.revokeObjectURL(url);
    setToast(`${fa(shown.length)} مورد در فایل CSV (قابل بازکردن در Excel) ذخیره شد.`);
  };

  const groupKey = (row: ListRow) => group.map((id) => `${columns[id].label}: ${row[id]}`).join('  ‹  ');
  const dropColumn = (event: DragEvent, target: ColumnId) => {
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

  const rowKey = (event: KeyboardEvent<HTMLDivElement>, row: ListRow) => {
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
  const barButton = (label: string, icon: IconName, run: () => void, danger = false) => (
    <button type="button" className={danger ? 'ib danger' : 'ib'} disabled={busy} onClick={run}>
      <Icon name={icon} size={17} />
      {label}
    </button>
  );
  const tool = (label: string, icon: IconName, run: () => void, pressed?: boolean) => (
    <button type="button" className="ib" title={label} aria-label={label} aria-pressed={pressed} onClick={run}>
      <Icon name={icon} size={18} stroke={1.6} />
    </button>
  );

  const cell = (row: ListRow, id: ColumnId): ReactNode => {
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
    return <span className={id === 'code' ? 'code-cell' : undefined}>{row[id]}</span>;
  };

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
          setMenuFor(row.id);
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
              {menuItem(writes && canEdit ? 'ویرایش' : 'مشاهده', writes && canEdit ? 'edit' : 'eye', () => open(row.id))}
              {menuItem('نمای سریع', 'eye', () => {
                setPicked(row.id);
                setDrawer('detail');
              })}
              {writes && canCreate ? menuItem('رونوشت', 'copy', () => void copy(row)) : null}
              {menuItem('چاپ شناسنامه', 'print', () => toPrint('card', row.id))}
              {writes && canDeactivate
                ? statusChoices
                    .filter((choice) => choice.value !== row.source.status)
                    .map((choice) => menuItem(statusVerb[choice.value], choice.icon, () => askStatus([row], choice.value)))
                : null}
              {writes && canDelete ? menuItem('حذف', 'trash', () => setDeleting([row]), true) : null}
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
      text: `${columns[c.field].label} ${operatorLabel(c.op)} ${c.value}`,
      remove: () => setConditions(conditions.filter((x) => x.id !== c.id)),
    });
  }
  for (const id of columnIds) {
    const filter = columnFilters[id];
    if (filter?.value || filter?.op) {
      chips.push({
        key: `f${id}`,
        text: `${columns[id].label}: ${filter.value || operatorLabel(filter.op ?? columnDefaultOp(id))}`,
        remove: () => setColumnFilters(({ [id]: _gone, ...rest }) => rest),
      });
    }
  }
  const clearFilters = () => {
    setSearch('');
    setStatus('');
    setView('all');
    setColumnFilters({});
    setConditions([{ id: 1, field: 'name', op: 'has', value: '' }]);
    setPage(1);
  };

  const filterColumn = (id: ColumnId, patch: ColumnFilter) => {
    setColumnFilters((filters) => ({ ...filters, [id]: { ...filters[id], ...patch } }));
    setPage(1);
  };
  const toggleDrawer = (next: Drawer) => {
    setDrawer(drawer === next ? null : next);
    setOpsFor(null);
    setViewOpen(false);
  };

  return (
    <div className="sc ls">
      <span className="crumb">انبار ‹ اطلاعات پایه ‹ فهرست‌ها</span>
      <div className="ls-head">
        <div className="anchor">
          <h1 tabIndex={-1}>
            <button type="button" className="view-switch" aria-haspopup="menu" aria-expanded={viewOpen} onClick={() => setViewOpen(!viewOpen)}>
              {views.find(([id]) => id === view)?.[1]}
              <Icon name="chev" size={17} />
            </button>
          </h1>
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
                    if (id === 'gate') remember({ hidden: preferences.hidden.filter((x) => x !== 'gate') });
                  }}
                >
                  {label}
                </button>
              ))}
            </div>
          ) : null}
        </div>
        <div className="grow" />
        <button type="button" className="btn" onClick={() => toPrint(null, null)}>
          <Icon name="print" size={17} />
          طراحی چاپ
        </button>
        {canCreate ? (
          <button type="button" className="btn pri" disabled={!writes} onClick={create}>
            <Icon name="plus" size={17} stroke={2} />
            جدید
          </button>
        ) : null}
      </div>

      {data && !writes ? (
        <div role="status" className="closed-note">
          دورهٔ مالی بسته است؛ اطلاعات فقط قابل مشاهده است.
        </div>
      ) : null}
      {error ? <ErrorState message={error} onRetry={reload} /> : null}
      {!data && !error ? <LoadingState label="در حال دریافت مراکز…" /> : null}

      {data ? (
        <section className="panel" aria-label="فهرست">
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
            <div className="grow" />
            <div className="quick">
              <input
                className="in"
                aria-label="جستجوی سریع"
                placeholder="جستجو در نام، کد، بخش، تلفن"
                value={search}
                onChange={(event) => {
                  setSearch(event.target.value);
                  setPage(1);
                }}
              />
              <Icon name="search" size={16} />
            </div>
          </div>

          <div className="tools">
            {targets.length > 0 ? (
              <div role="toolbar" aria-label="عملیات روی انتخاب‌شده‌ها" className="selection">
                <b>{fa(targets.length)} انتخاب‌شده</b>
                <span className="sep" />
                {barButton(writes && canEdit ? 'ویرایش' : 'مشاهده', writes && canEdit ? 'edit' : 'eye', () => targets[0] && open(targets[0].id))}
                {writes && canCreate ? barButton('رونوشت', 'copy', () => targets[0] && void copy(targets[0])) : null}
                {writes && canDeactivate
                  ? statusChoices.map((choice) => (
                      <span key={choice.value}>{barButton(choice.label, choice.icon, () => askStatus(targets, choice.value))}</span>
                    ))
                  : null}
                {writes && canDelete ? barButton('حذف', 'trash', () => setDeleting(targets), true) : null}
                <div className="grow" />
                <button
                  type="button"
                  className="ib"
                  title="لغو انتخاب"
                  aria-label="لغو انتخاب"
                  onClick={() => {
                    setChecked(new Set());
                    setPicked(null);
                  }}
                >
                  <Icon name="x" size={17} />
                </button>
              </div>
            ) : (
              <div role="toolbar" aria-label="ابزار فهرست" className="plain">
                <button type="button" className="ib" onClick={() => toggleDrawer('filter')}>
                  <Icon name="filter" size={17} />
                  فیلتر پیشرفته<span className="n">{filterOn ? fa(live.length) : 'خاموش'}</span>
                </button>
                <button type="button" className="ib" onClick={() => toggleDrawer('cols')}>
                  <Icon name="columns" size={17} />
                  ستون‌ها
                </button>
                <span className="hint">دوبار کلیک روی ردیف: ویرایش</span>
                <div className="grow" />
                {tool('بارگذاری مجدد', 'reload', () => {
                  reload();
                  setToast('فهرست دوباره بارگذاری شد.');
                })}
                {tool('ورود از Excel', 'import', () => setToast('ورود از Excel هنوز پیاده‌سازی نشده است.'))}
                {tool('خروجی Excel', 'export', exportCsv)}
                {tool('چاپ', 'print', () => toggleDrawer('print'))}
                <span className="sep" />
                {tool('ردیف فیلتر ستون‌ها', 'rows', () => setFilterRow(!filterRow), filterRow)}
                {tool('باز و بسته کردن گروه‌ها', 'groups', () => {
                  if (group.length === 0) return setToast('ابتدا یک ستون را برای گروه‌بندی بکشید.');
                  const closeAll = shown.some((row) => !folded[groupKey(row)]);
                  setFolded(Object.fromEntries(shown.map((row) => [groupKey(row), closeAll])));
                })}
                {tool('نمای فشرده', 'dense', () => setDense(!dense), dense)}
                {tool('نمای کارتی', 'cards', () => setCardMode(!cardMode), cardMode)}
              </div>
            )}
          </div>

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
                className="group-bar"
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
                    {columns[id].label}
                    <button type="button" className="tb" aria-label={`برداشتن گروه‌بندی ${columns[id].label}`} onClick={() => setGroup(group.filter((x) => x !== id))}>
                      <Icon name="x" size={13} />
                    </button>
                  </span>
                ))}
              </div>
              <div className="table-scroll">
                <div role="table" aria-label="مراکز نگهداری کالا">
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
                      const label = columns[id].label;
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
                    <div className="empty">{data.items.length === 0 ? 'هنوز مرکزی تعریف نشده است. با دکمهٔ «جدید» شروع کنید.' : 'موردی پیدا نشد. فیلترها را پاک کنید.'}</div>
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
                    {row.region}، {row.phone}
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

      {drawer === 'print' ? <PrintDrawer storageKey={storageKey} onClose={closeDrawer} onPrint={(id) => toPrint(id, pickedRow?.id ?? null)} onDesign={() => toPrint(null, null)} /> : null}
      {drawer === 'filter' ? (
        <FilterDrawer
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
          preferences={preferences}
          onClose={closeDrawer}
          onChange={remember}
          onReset={() => {
            const { order, hidden } = defaultPreferences();
            remember({ order, hidden });
            setGroup([]);
          }}
        />
      ) : null}
      {drawer === 'detail' && pickedRow ? <DetailDrawer row={pickedRow} onClose={closeDrawer} onEdit={() => open(pickedRow.id)} /> : null}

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
          void runEach(rows, (row) => changeStatus(row.id, data.periodId, row.source.rowVersion, next, text), `«${statusLabel[next]}» شد`);
        }}
      >
        {ask ? (
          <div className="sc ask">
            <div className="muted">{ask.rows.length === 1 ? ask.rows[0]?.name : `${fa(ask.rows.length)} مرکز`}</div>
            {ask.status === 'suspended' ? <div className="warn">بعد از معلق شدن، سند جدید ثبت نمی‌شود.</div> : null}
            <div className="row-gap wrap">
              {quickReasons[ask.status].map((text) => (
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
        title="حذف مرکز نگهداری"
        confirmLabel="حذف"
        cancelLabel="انصراف"
        onCancel={() => setDeleting(null)}
        onConfirm={() => {
          if (!deleting || !data) return;
          const rows = deleting;
          setDeleting(null);
          setPicked(null);
          setDrawer(null);
          void runEach(rows, (row) => deleteCenter(row.id, data.periodId, row.source.rowVersion), 'حذف شد');
        }}
      >
        {deleting ? (
          <p>
            {deleting.length === 1 ? `«${deleting[0]?.name}»` : `${fa(deleting.length)} مرکز (${deleting.map((row) => row.name).join('، ')})`} حذف شود؟ این کار برگشت ندارد و یادداشت‌ها، گفتگو و پیوست‌ها هم حذف می‌شوند. مرکز دارای انبار، جایگاه یا تفصیلی
            حذف نمی‌شود.
          </p>
        ) : null}
      </ConfirmDialog>
    </div>
  );
}
