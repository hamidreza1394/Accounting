import { useEffect, useMemo, useState } from 'react';
import { formatDateTime } from '@/lib/format';
import { statusLabel } from '../storage/api';
import { fa } from '../storage/formModel';
import { Icon } from '../storage/icons';
import { Drawer } from '../storage/ListDrawers';
import type { ColumnSpec } from '../storage/listModel';
import { RecordList, type RecordListConfig, type RecordListProps } from '../storage/RecordList';
import { download } from '../warehouse/api';
import {
  changeUnitStatus,
  deleteUnit,
  importUnits,
  loadUnit,
  loadUnits,
  unitErrors,
  codeBitmap,
  maxCodeText,
  unitExportUrl,
  unitsRoute,
  unitTemplateUrl,
  type UnitDetail,
  type UnitRow,
} from './api';
import { unitsPrint } from './print';

type ListRow = { id: string; source: UnitRow; code: string; name: string; dimension: string; shortName: string; status: string; mod: string };

const columns: ColumnSpec = {
  code: { label: 'کد', width: 0.8 },
  name: { label: 'عنوان', width: 2.2 },
  dimension: { label: 'بعد سنجش', width: 1.3 },
  shortName: { label: 'عنوان اختصار', width: 1.1 },
  status: { label: 'وضعیت', width: 1.35 },
  mod: { label: 'آخرین تغییر', width: 1.1 },
};

const listRow = (item: UnitRow): ListRow => ({
  id: item.id,
  source: item,
  code: fa(item.code),
  name: item.name,
  dimension: item.dimensionTitle,
  shortName: item.shortName || '—',
  status: statusLabel[item.status],
  mod: formatDateTime(item.updatedAtUtc),
});

function QuickView({ row, onClose, onEdit }: { row: ListRow; onClose: () => void; onEdit: () => void }) {
  const [detail, setDetail] = useState<UnitDetail | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    const controller = new AbortController();
    setDetail(null);
    setError('');
    loadUnit(row.id, controller.signal).then(
      (next) => !controller.signal.aborted && setDetail(next),
      (reason: unknown) => !controller.signal.aborted && setError(unitErrors(reason, false)[0] ?? ''),
    );
    return () => controller.abort();
  }, [row.id, row.source.rowVersion]);
  return (
    <Drawer label="نمای سریع" title={row.name} lead={<span className="tag">{row.code}</span>} onClose={onClose}>
      <dl className="facts">
        <dt>وضعیت</dt>
        <dd>{row.status}</dd>
        <dt>بعد سنجش</dt>
        <dd>{row.dimension}</dd>
        <dt>عنوان اختصار</dt>
        <dd>{row.shortName}</dd>
      </dl>
      {error ? <div role="alert">{error}</div> : null}
      {!detail && !error ? <span className="muted">در حال دریافت…</span> : null}
      {detail?.notes.map((note) => (
        <div key={note.key} className={note.isPinned ? 'note pinned' : 'note'}>
          <b>{note.title}</b>
          <div>{note.text}</div>
        </div>
      ))}
      <button type="button" className="btn pri" onClick={onEdit}>
        <Icon name="edit" size={15} />
        ویرایش
      </button>
    </Drawer>
  );
}

const config: RecordListConfig<ListRow> = {
  route: unitsRoute,
  crumb: 'انبار ‹ اطلاعات پایه ‹ فهرست‌ها',
  noun: 'واحد',
  title: 'واحد سنجش',
  label: 'واحدهای سنجش',
  loadingText: 'در حال دریافت واحدهای سنجش…',
  emptyText: 'هنوز واحد سنجشی تعریف نشده است. با دکمهٔ «جدید» شروع کنید.',
  deleteNote: 'این کار برگشت ندارد. واحد دارای یادداشت، گفتگو یا پیوست حذف نمی‌شود.',
  columns,
  defaultHidden: ['mod'],
  defaultSort: { id: 'code', dir: 1 },
  filterFields: ['name', 'code', 'status', 'dimension', 'shortName'],
  views: [
    ['all', 'فهرست واحدهای سنجش'],
    ['active', 'فهرست واحدهای سنجش فعال'],
    ['both', 'فهرست واحدهای سنجش فعال و معلق'],
  ],
  inView: (row, view) => (view === 'active' ? row.source.status === 'active' : view === 'both' ? row.source.status !== 'inactive' : true),
  searchKeys: ['name', 'code', 'shortName', 'dimension'],
  searchPlaceholder: 'جستجو در عنوان، کد، بعد سنجش',
  print: unitsPrint,
  layoutForm: 'units',
  quickReasons: {
    active: [],
    suspended: ['بررسی مدیریت', 'بازنگری تعریف'],
    inactive: ['ادغام با واحد دیگر', 'دیگر استفاده نمی‌شود'],
  },
  async load(signal) {
    const data = await loadUnits(signal);
    return { periodId: data.periodId, allowsWrites: data.allowsWrites, rows: data.items.map(listRow) };
  },
  errors: unitErrors,
  changeStatus: changeUnitStatus,
  remove: deleteUnit,
  exportRows(rows, _visible, _all, periodId) {
    if (rows.length === 0) return 'ردیفی برای خروجی نیست.';
    const chosen = rows.map((row) => row.source);
    // The server limits the bitmap part of «first.bits».
    if (codeBitmap(chosen.map((row) => row.code)).split('.')[1]!.length > maxCodeText) return 'گسترهٔ کدهای انتخاب‌شده بزرگ است؛ در چند نوبت خروجی بگیرید.';
    download(unitExportUrl(periodId, chosen));
    return `خروجی Excel ${fa(rows.length)} واحد دریافت می‌شود.`;
  },
  async importFile(file, periodId) {
    const created = await importUnits(periodId, file);
    return `${fa(created)} واحد از Excel ثبت شد.`;
  },
  cardLine: (row) => `${row.dimension}، ${row.shortName}`,
  renderDetail: (row, onClose, onEdit) => <QuickView row={row} onClose={onClose} onEdit={onEdit} />,
};

export type UnitsPageProps = Omit<RecordListProps, 'storageKey'> & { storageKey?: string };

export function UnitsPage({ storageKey = 'farano.units', ...props }: UnitsPageProps) {
  const canCreate = props.canCreate === true;
  const withTemplate = useMemo<RecordListConfig<ListRow>>(
    () => ({
      ...config,
      headerActions: (writes) =>
        canCreate && writes ? (
          <button type="button" className="btn" onClick={() => download(unitTemplateUrl())}>
            <Icon name="export" size={17} />
            فایل الگوی Excel
          </button>
        ) : null,
    }),
    [canCreate],
  );
  return <RecordList config={withTemplate} storageKey={storageKey} {...props} />;
}
