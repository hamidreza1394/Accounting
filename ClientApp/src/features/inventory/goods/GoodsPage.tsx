import { useMemo } from 'react';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { fa } from '../storage/formModel';
import { Icon } from '../storage/icons';
import { Drawer } from '../storage/ListDrawers';
import { downloadCsv, toCsv, type ColumnSpec } from '../storage/listModel';
import { RecordList, type RecordListConfig, type RecordListProps } from '../storage/RecordList';
import {
  changeGoodsStatus,
  deleteGoods,
  goodsErrors,
  goodsRoute,
  goodsTreeRoute,
  loadGoods,
  loadGroups,
  loadLookups,
  saleStopped,
  type Goods,
} from './api';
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
    case 'stopped': return saleStopped(item.stock.saleStop, new Date().toLocaleDateString('en-CA'));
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
  const withTree = useMemo<RecordListConfig<ListRow>>(
    () => ({
      ...config,
      rowActions: (row, writes) =>
        writes && props.canCreate
          ? [{ label: 'کالای جدید در همین گروه', icon: 'new' as const, run: () => openInNewTab(`${goodsRoute}/new?group=${row.source.groupId}`) }]
          : [],
      headerActions: () => (
        <button type="button" className="btn" onClick={() => openInNewTab(goodsTreeRoute)}>
          <Icon name="flow" size={17} />
          درخت کالا
        </button>
      ),
    }),
    [openInNewTab, props.canCreate],
  );
  return <RecordList config={withTree} storageKey={storageKey} {...props} />;
}
