import { useEffect, useMemo, useState } from 'react';
import { dateToIso } from '@/components/ui/JalaliDateField';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { useLocation, useNavigate } from '@/lib/router';
import { storageChanged } from '../storage/changes';
import { goodsMenuExtras } from './itemMenu';
import { SaleStopDialog } from './saleStopDialog';
import { fa } from '../storage/formModel';
import { Icon } from '../storage/icons';
import { Drawer } from '../storage/ListDrawers';
import { downloadCsv, toCsv, type ColumnSpec } from '../storage/listModel';
import { RecordList, type RecordListConfig, type RecordListProps } from '../storage/RecordList';
import { WarehouseAllocationDialog } from './allocation';
import {
  allocateWarehouses,
  changeGoodsStatus,
  deleteGoods,
  goodsErrors,
  goodsRoute,
  goodsTreeRoute,
  groupChain,
  loadGoods,
  loadGroups,
  loadLookups,
  saleStopped,
  type Goods,
  type WarehouseOption,
} from './api';
import { gapBranches } from './gaps';
import { goodsPrint } from './print';
import { goodsCells } from './rows';

type ListRow = ReturnType<typeof goodsCells> & { id: string; source: Goods };

const columns: ColumnSpec = {
  name: { label: 'عنوان کالا', width: 2.4 },
  code: { label: 'کد', width: 1.3 },
  status: { label: 'وضعیت', width: 1.2 },
  group: { label: 'گروه', width: 1.8 },
  unit: { label: 'واحد', width: 0.8 },
  kind: { label: 'کالا / خدمت', width: 0.9 },
  types: { label: 'نوع کالا', width: 1.3 },
  nature: { label: 'ماهیت', width: 1 },
  valuation: { label: 'قیمت‌گذاری', width: 1.2 },
  reserve: { label: 'سطح رزرو', width: 1 },
  tax: { label: 'شناسه مالیاتی', width: 1.6 },
  technical: { label: 'شماره فنی', width: 1 },
  external: { label: 'کد مرجع', width: 1 },
  latin: { label: 'عنوان انگلیسی', width: 1.4 },
  mod: { label: 'آخرین تغییر', width: 1.1 },
  stop: { label: 'توقف فروش', width: 0.9 },
};

/** The group and every group under it. */
export function branchIds(groups: readonly { id: string; parentId: string | null }[], id: string): Set<string> {
  const ids = new Set([id]);
  for (let size = 0; size !== ids.size; ) {
    size = ids.size;
    for (const group of groups) if (group.parentId && ids.has(group.parentId)) ids.add(group.id);
  }
  return ids;
}

/** The ready reports of the list; an unknown one shows everything. */
export function inGoodsView(item: Goods, view: string): boolean {
  switch (view) {
    case 'active': return item.status === 'active';
    case 'both': return item.status !== 'inactive';
    case 'off': return item.status !== 'active';
    case 'factor': return item.stock.factors.length > 0;
    case 'nobar': return item.stock.barcodes.length === 0;
    case 'notax': return !item.taxId;
    case 'service': return item.kind === 'service';
    case 'fx': return item.stock.currency?.enabled === true;
    case 'stopped': return saleStopped(item.stock.saleStop, dateToIso(new Date()));
    default: return true;
  }
}

const config: RecordListConfig<ListRow> = {
  route: goodsRoute,
  crumb: 'انبار ‹ اطلاعات پایه ‹ فهرست‌ها',
  noun: 'کالا',
  title: 'کالا و خدمات',
  label: 'کالاها',
  loadingText: 'در حال دریافت کالاها…',
  emptyText: 'هنوز کالایی ثبت نشده است. با «جدید» شروع کنید.',
  deleteNote: 'این کار برگشت ندارد.',
  columns,
  defaultHidden: ['nature', 'valuation', 'reserve', 'tax', 'technical', 'external', 'latin', 'mod', 'stop'],
  defaultSort: { id: 'code', dir: 1 },
  filterFields: ['name', 'code', 'status', 'group', 'unit', 'kind', 'types', 'nature', 'external'],
  views: [
    ['all', 'همهٔ کالاها'],
    ['active', 'کالاهای فعال'],
    ['both', 'کالاهای فعال و معلق'],
    ['off', 'کالاهای غیرفعال و معلق'],
    ['factor', 'کالاهای عامل‌دار'],
    ['nobar', 'کالاهای بدون بارکد'],
    ['notax', 'کالاهای بدون شناسه مالیاتی'],
    ['service', 'خدمات'],
    ['fx', 'کالاهای ارزی'],
    ['stopped', 'کالاهای دارای توقف فروش'],
  ],
  inView: (row, view) => inGoodsView(row.source, view),
  searchKeys: ['name', 'code', 'latin', 'external', 'technical', 'group'],
  searchPlaceholder: 'جستجو در کد، عنوان، گروه یا شماره فنی',
  print: goodsPrint,
  importPage: `${goodsRoute}/import`,
  layoutForm: 'goods',
  quickReasons: { active: [], suspended: ['بررسی کالا'], inactive: ['دیگر خرید و فروش نمی‌شود', 'تعریف اشتباه'] },
  async load(signal) {
    const [data, groups, lookups] = await Promise.all([loadGoods(signal), loadGroups(signal), loadLookups(signal)]);
    return {
      periodId: data.periodId,
      allowsWrites: data.allowsWrites,
      rows: data.items.map((item) => ({ ...goodsCells(item, data, groups, lookups), id: item.id, source: item })),
    };
  },
  errors: goodsErrors,
  changeStatus: changeGoodsStatus,
  remove: deleteGoods,
  exportRows(rows, visible) {
    if (rows.length === 0) return 'ردیفی برای خروجی نیست.';
    downloadCsv('goods.csv', toCsv(visible.map((id) => columns[id]!.label), rows.map((row) => visible.map((id) => String((row as unknown as Record<string, unknown>)[id] ?? '')))));
    return `${fa(rows.length)} کالا در فایل CSV (قابل بازکردن در Excel) ذخیره شد.`;
  },
  cardLine: (row) => `${row.group}، ${row.unit}`,
  renderDetail: (row, onClose, onEdit) => (
    <Drawer label="نمای سریع" title={row.name} lead={<span className="tag">{row.code}</span>} onClose={onClose}>
      <dl className="facts">
        <dt>وضعیت</dt>
        <dd>{row.status}</dd>
        <dt>گروه</dt>
        <dd>{row.group}</dd>
        <dt>واحد</dt>
        <dd>{row.unit}</dd>
        <dt>نوع کالا</dt>
        <dd>{row.types}</dd>
        <dt>ماهیت</dt>
        <dd>{row.nature}</dd>
        <dt>قیمت‌گذاری</dt>
        <dd>{row.valuation}</dd>
      </dl>
      <button type="button" className="btn pri" onClick={onEdit}>
        <Icon name="edit" size={15} />
        ویرایش
      </button>
    </Drawer>
  ),
};

export type GoodsPageProps = Omit<RecordListProps, 'storageKey'> & { storageKey?: string };

export function GoodsPage({ storageKey = 'farano.goods', ...props }: GoodsPageProps) {
  const openInNewTab = useOpenInNewTab();
  const [allocation, setAllocation] = useState<string[] | null>(null);
  const [stopping, setStopping] = useState<string[] | null>(null);
  const navigate = useNavigate();
  /** Set when the list was opened from a branch of the tree. */
  const branch = new URLSearchParams(useLocation().search).get('group');
  const [branchPath, setBranchPath] = useState('');
  const [unfinished, setUnfinished] = useState(0);
  const { onUnauthenticated } = props;
  useEffect(() => {
    const control = new AbortController();
    Promise.all([loadGoods(control.signal), loadGroups(control.signal)]).then(
      ([goods, groups]) => !control.signal.aborted && setUnfinished(gapBranches(groups.groups, goods.items, groups.layers.length).length),
      // The list itself reports a failed read.
      (failure: unknown) => void (control.signal.aborted || onUnauthenticated(failure)),
    );
    return () => control.abort();
  }, [onUnauthenticated]);
  const withTree = useMemo<RecordListConfig<ListRow>>(
    () => ({
      ...config,
      ...(branch
        ? {
            emptyText: 'در این شاخه کالایی نیست.',
            async load(signal: AbortSignal) {
              const [all, groups] = await Promise.all([config.load(signal), loadGroups(signal)]);
              const ids = branchIds(groups.groups, branch);
              setBranchPath(groupChain(groups.groups, branch).map((group) => group.title).join(' ‹ '));
              return { ...all, rows: all.rows.filter((row) => ids.has(row.source.groupId)) };
            },
          }
        : {}),
      rowActions: (row, writes) => [
        ...(writes && props.canCreate
          ? [{ label: 'کالای جدید در همین گروه', icon: 'new' as const, run: () => openInNewTab(`${goodsRoute}/new?group=${row.source.groupId}`) }]
          : []),
        ...goodsMenuExtras(row.source, (tab) => openInNewTab(`${goodsRoute}/${row.id}?tab=${tab}`),
          writes && props.canDeactivate ? () => setStopping([row.id]) : null),
      ],
      selectionActions: (rows, writes) => [
        ...(writes && props.canEdit && rows.length > 0
          ? [{ label: 'تخصیص گروهی به انبار', icon: 'new' as const, run: () => setAllocation(rows.map((row) => row.id)) }]
          : []),
        ...(writes && props.canDeactivate && rows.length > 0
          ? [{ label: 'توقف یا رفع توقف فروش', icon: 'pause' as const, run: () => setStopping(rows.map((row) => row.id)) }]
          : []),
      ],
      headerActions: () => (
        <button type="button" className="btn" onClick={() => openInNewTab(goodsTreeRoute)}>
          <Icon name="flow" size={17} />
          درخت کالا
        </button>
      ),
    }),
    [openInNewTab, props.canCreate, props.canEdit, props.canDeactivate, branch],
  );
  return (
    <>
      {branch ? (
        <div className="sc flex flex-wrap items-center gap-2 pb-2" role="status">
          <span>فقط کالاهای شاخهٔ «{branchPath}»</span>
          <button type="button" className="btn" onClick={() => navigate(goodsRoute)}>نمایش همهٔ کالاها</button>
        </div>
      ) : null}
      {unfinished > 0 ? (
        <div className="sc flex flex-wrap items-center gap-2 pb-2">
          <button type="button" className="btn" onClick={() => openInNewTab(`${goodsTreeRoute}?gaps=1`)}>شاخه‌های ناتمام ({fa(unfinished)})</button>
          <span>از این شاخه‌ها هنوز کالایی به فرم‌های ورود اطلاعات نمی‌رسد.</span>
        </div>
      ) : null}
      <RecordList config={withTree} storageKey={storageKey} {...props} />
      {stopping ? <SaleStopDialog goodsIds={stopping} onClose={() => setStopping(null)} onUnauthenticated={props.onUnauthenticated} /> : null}
      {allocation ? <ListAllocation goodsIds={allocation} onClose={() => setAllocation(null)} onUnauthenticated={props.onUnauthenticated} /> : null}
    </>
  );
}

/** The bulk allocation asked from the list, for the ticked or focused items. */
function ListAllocation({ goodsIds, onClose, onUnauthenticated }: {
  goodsIds: readonly string[];
  onClose: () => void;
  onUnauthenticated: (error: unknown) => boolean;
}) {
  const [data, setData] = useState<{ periodId: string; warehouses: readonly WarehouseOption[] } | null>(null);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  useEffect(() => {
    const control = new AbortController();
    loadGoods(control.signal).then(setData, (failure: unknown) => {
      if (!control.signal.aborted && !onUnauthenticated(failure)) setError(goodsErrors(failure, false).join(' '));
    });
    return () => control.abort();
  }, [onUnauthenticated]);

  const save = async (warehouseIds: string[]) => {
    if (!data) return;
    setBusy(true);
    setError('');
    try {
      await allocateWarehouses(data.periodId, goodsIds, warehouseIds);
      storageChanged();
      onClose();
    } catch (failure) {
      if (!onUnauthenticated(failure)) setError(goodsErrors(failure, true).join(' '));
      setBusy(false);
    }
  };

  return (
    <WarehouseAllocationDialog warehouses={data?.warehouses ?? []} note={`${fa(goodsIds.length)} کالا انتخاب شده است.`}
      busy={busy} error={error} onConfirm={(ids) => void save(ids)} onClose={onClose} />
  );
}
