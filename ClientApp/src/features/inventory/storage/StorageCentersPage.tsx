import { useMemo } from 'react';
import { formatDateTime } from '@/lib/format';
import { centersPrint } from './centersPrint';
import { centerTemplateUrl, changeStatus, deleteCenter, importCenters, loadCenter, loadCenters, loadOptions, saveCenter, storageErrors } from './api';
import { draftOf, fa, normalizedName } from './formModel';
import { DetailDrawer } from './ListDrawers';
import { columnIds, columns, inView, listRows, toCsv, views, type ColumnId, type ListRow, type ViewId } from './listModel';
import { Icon } from './icons';
import { RecordList, type RecordListConfig, type RecordListProps } from './RecordList';
import { regionTree } from './regionTree';

export const centersRoute = '/inventory/storage-centers';

export type StorageCentersPageProps = Omit<RecordListProps, 'storageKey'> & { storageKey?: string };

const config: RecordListConfig<ListRow> = {
  route: centersRoute,
  crumb: 'انبار ‹ اطلاعات پایه ‹ فهرست‌ها',
  noun: 'مرکز',
  title: 'مرکز نگهداری',
  label: 'مراکز نگهداری کالا',
  loadingText: 'در حال دریافت مراکز…',
  emptyText: 'هنوز مرکزی تعریف نشده است. با دکمهٔ «جدید» شروع کنید.',
  deleteNote: 'این کار برگشت ندارد و یادداشت‌ها، گفتگو و پیوست‌ها هم حذف می‌شوند. مرکز دارای انبار، جایگاه یا تفصیلی حذف نمی‌شود.',
  columns,
  defaultHidden: ['gate'],
  defaultSort: { id: 'code', dir: -1 },
  filterFields: ['name', 'code', 'status', 'region', 'phone'] satisfies ColumnId[],
  views,
  inView: (row, view) => inView(row, view as ViewId),
  viewColumns: { gate: 'gate' },
  searchKeys: ['name', 'code', 'region', 'phone'],
  searchPlaceholder: 'جستجو در نام، کد، بخش، تلفن',
  print: centersPrint,
  quickReasons: {
    active: [],
    suspended: ['تعمیرات', 'انبارگردانی', 'بررسی مدیریت'],
    inactive: ['تعطیلی مرکز', 'ادغام با مرکز دیگر', 'پایان قرارداد'],
  },
  async load(signal) {
    const data = await loadCenters(signal);
    const paths = new Map(regionTree(data.regions).map((node) => [node.id, node.path]));
    return { periodId: data.periodId, allowsWrites: data.allowsWrites, rows: listRows(data.items, paths, formatDateTime) };
  },
  errors: storageErrors,
  changeStatus,
  remove: deleteCenter,
  async copy(row, periodId, all) {
    const [detail, options] = await Promise.all([loadCenter(row.id), loadOptions()]);
    if (!options.nextCode) return 'کد خالی باقی نمانده است.';
    const taken = new Set(all.map((other) => normalizedName(other.name)));
    let name = `${detail.name} (رونوشت)`;
    for (let n = 2; taken.has(normalizedName(name)); n += 1) name = `${detail.name} (رونوشت ${fa(n)})`;
    // A warehouse belongs to one center only, and notes and messages belong to the original.
    const draft = draftOf(detail);
    await saveCenter(null, periodId, null, {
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
    return `رونوشت «${name}» ساخته شد.`;
  },
  exportRows(rows, visible) {
    const ids = visible.filter((id): id is ColumnId => (columnIds as string[]).includes(id));
    const csv = toCsv(
      ids.map((id) => columns[id].label),
      rows.map((row) => ids.map((id) => row[id])),
    );
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = 'storage-centers.csv';
    link.click();
    URL.revokeObjectURL(url);
    return `${fa(rows.length)} مورد در فایل CSV (قابل بازکردن در Excel) ذخیره شد.`;
  },
  async importFile(file, periodId) {
    const created = await importCenters(periodId, file);
    return `${fa(created)} مرکز از Excel ثبت شد.`;
  },
  cardLine: (row) => `${row.region}، ${row.phone}`,
  renderDetail: (row, onClose, onEdit) => <DetailDrawer row={row} onClose={onClose} onEdit={onEdit} />,
};

export function StorageCentersPage({ storageKey = 'farano.storageCenters', ...props }: StorageCentersPageProps) {
  const canCreate = props.canCreate === true;
  const withTemplate = useMemo<RecordListConfig<ListRow>>(
    () => ({
      ...config,
      headerActions: (writes) =>
        canCreate && writes ? (
          <a className="btn" href={centerTemplateUrl()} download>
            <Icon name="export" size={17} />
            فایل الگوی Excel
          </a>
        ) : null,
    }),
    [canCreate],
  );
  return <RecordList config={withTemplate} storageKey={storageKey} {...props} />;
}
