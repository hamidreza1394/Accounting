import { useMemo } from 'react';
import { formatDateTime } from '@/lib/format';
import { statusLabel } from '../storage/api';
import { fa } from '../storage/formModel';
import { Icon } from '../storage/icons';
import { Drawer } from '../storage/ListDrawers';
import type { ColumnSpec } from '../storage/listModel';
import { RecordList, type RecordListConfig, type RecordListProps } from '../storage/RecordList';
import { download } from '../warehouse/api';
import {
  changeTaxIdStatus,
  deleteTaxId,
  importTaxIds,
  loadTaxIds,
  maxExportSelection,
  taxIdErrors,
  taxIdExportUrl,
  taxIdsRoute,
  taxIdTemplateUrl,
  type TaxId,
} from './api';
import { taxIdsPrint } from './print';
import { faCode, jalali, today, vatText } from './text';

type ListRow = {
  id: string;
  source: TaxId;
  code: string;
  name: string;
  kind: string;
  vat: string;
  issued: string;
  effective: string;
  expires: string;
  status: string;
  mod: string;
};

const columns: ColumnSpec = {
  name: { label: 'نام کالا و خدمات', width: 2.4 },
  code: { label: 'شناسه', width: 1.4 },
  status: { label: 'وضعیت', width: 1.2 },
  kind: { label: 'نوع', width: 1.2 },
  vat: { label: 'ارزش افزوده', width: 0.9 },
  issued: { label: 'ایجاد', width: 0.9 },
  effective: { label: 'اجرا', width: 0.9 },
  expires: { label: 'انقضا', width: 0.9 },
  mod: { label: 'آخرین تغییر', width: 1.1 },
};

const listRow = (item: TaxId): ListRow => ({
  id: item.id,
  source: item,
  code: faCode(item.code),
  name: item.title,
  kind: item.kindTitle,
  vat: vatText(item.vatRate),
  issued: jalali(item.issuedOn),
  effective: jalali(item.effectiveOn),
  expires: jalali(item.expiresOn),
  status: statusLabel[item.status],
  mod: formatDateTime(item.updatedAtUtc),
});

const expired = (row: ListRow) => row.source.expiresOn !== '' && row.source.expiresOn < today();

const config: RecordListConfig<ListRow> = {
  route: taxIdsRoute,
  crumb: 'انبار ‹ اطلاعات پایه ‹ فهرست‌ها',
  noun: 'شناسه',
  title: 'شناسه مالیاتی',
  label: 'شناسه‌های مالیاتی',
  loadingText: 'در حال دریافت شناسه‌های مالیاتی…',
  emptyText: 'هنوز شناسهٔ مالیاتی ثبت نشده است. با «جدید» یا «دریافت از Excel» شروع کنید.',
  deleteNote: 'این کار برگشت ندارد.',
  columns,
  defaultHidden: ['mod'],
  defaultSort: { id: 'code', dir: 1 },
  filterFields: ['name', 'code', 'status', 'kind', 'vat'],
  views: [
    ['all', 'همهٔ انواع شناسه'],
    ['active', 'شناسه‌های فعال'],
    ['both', 'شناسه‌های فعال و معلق'],
    ['expired', 'شناسه‌های منقضی'],
  ],
  inView: (row, view) =>
    view === 'expired' ? expired(row) : view === 'active' ? row.source.status === 'active' : view === 'both' ? row.source.status !== 'inactive' : true,
  viewColumns: { expired: 'expires' },
  searchKeys: ['name', 'code', 'kind', 'vat'],
  searchPlaceholder: 'جستجو در شناسه، نام یا نوع',
  print: taxIdsPrint,
  layoutForm: 'tax-ids',
  quickReasons: { active: [], suspended: ['بررسی شناسه'], inactive: ['شناسه باطل شده است', 'دیگر استفاده نمی‌شود'] },
  async load(signal) {
    const data = await loadTaxIds(signal);
    return { periodId: data.periodId, allowsWrites: data.allowsWrites, rows: data.items.map(listRow) };
  },
  errors: taxIdErrors,
  changeStatus: changeTaxIdStatus,
  remove: deleteTaxId,
  exportRows(rows, _visible, all) {
    if (rows.length === 0) return 'ردیفی برای خروجی نیست.';
    const everything = rows.length === all.length;
    if (!everything && rows.length > maxExportSelection) return `برای خروجی حداکثر ${fa(maxExportSelection)} مورد را انتخاب کنید یا همه را خروجی بگیرید.`;
    download(taxIdExportUrl(everything ? [] : rows.map((row) => row.id)));
    return `خروجی Excel ${fa(rows.length)} شناسه دریافت می‌شود.`;
  },
  async importFile(file, periodId) {
    const created = await importTaxIds(periodId, file);
    return `${fa(created)} شناسه از Excel ثبت شد.`;
  },
  cardLine: (row) => `${row.kind}، ${row.vat}`,
  renderDetail: (row, onClose, onEdit) => (
    <Drawer label="نمای سریع" title={row.name} lead={<span className="tag">{row.code}</span>} onClose={onClose}>
      <dl className="facts">
        <dt>وضعیت</dt>
        <dd>{row.status}</dd>
        <dt>نوع</dt>
        <dd>{row.kind}</dd>
        <dt>ارزش افزوده</dt>
        <dd>{row.vat}</dd>
        <dt>تاریخ اجرا</dt>
        <dd>{row.effective}</dd>
        <dt>تاریخ انقضا</dt>
        <dd>{row.expires}</dd>
      </dl>
      <button type="button" className="btn pri" onClick={onEdit}>
        <Icon name="edit" size={15} />
        ویرایش
      </button>
    </Drawer>
  ),
};

export type TaxIdsPageProps = Omit<RecordListProps, 'storageKey'> & { storageKey?: string };

export function TaxIdsPage({ storageKey = 'farano.taxIds', ...props }: TaxIdsPageProps) {
  const canCreate = props.canCreate === true;
  const withTemplate = useMemo<RecordListConfig<ListRow>>(
    () => ({
      ...config,
      headerActions: (writes) =>
        canCreate && writes ? (
          <button type="button" className="btn" onClick={() => download(taxIdTemplateUrl())}>
            <Icon name="export" size={17} />
            فایل الگوی Excel
          </button>
        ) : null,
    }),
    [canCreate],
  );
  return <RecordList config={withTemplate} storageKey={storageKey} {...props} />;
}
