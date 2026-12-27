import { useContext, useEffect, useMemo, useState } from 'react';
import { PaneTabKeyContext, useOpenInNewTab, useOptionalWorkspaceTabs } from '@/components/shell/WorkspaceTabs';
import { formatDateTime } from '@/lib/format';
import { useNavigate } from '@/lib/router';
import { statusLabel } from '../storage/api';
import { withKeys } from '../storage/shortcuts';
import { storageChanged } from '../storage/changes';
import { fa, normalizedName } from '../storage/formModel';
import { Icon } from '../storage/icons';
import { Drawer } from '../storage/ListDrawers';
import { RecordList, type RecordListConfig, type RecordListProps } from '../storage/RecordList';
import {
  changeWarehouseStatus,
  copyWarehouse,
  deleteWarehouse,
  download,
  exportUrl,
  importWarehouses,
  loadWarehouse,
  loadWarehouseOptions,
  loadWarehouses,
  templateUrl,
  warehouseErrors,
  warehousesRoute,
  type WarehouseDetail,
  type WarehouseRow,
  itemName,
} from './api';
import { BulkAddDialog } from './BulkAddDialog';
import { requestFormTab } from './formTab';
import { warehousesPrint } from './print';

type ListRow = {
  id: string;
  name: string;
  code: string;
  type: string;
  center: string;
  items: string;
  status: string;
  keeper: string;
  mod: string;
  source: WarehouseRow;
};

const columns = {
  name: { label: 'عنوان انبار', width: 2 },
  code: { label: 'کد', width: 0.6 },
  type: { label: 'نوع', width: 1 },
  center: { label: 'مرکز نگهداری', width: 1.3 },
  items: { label: 'تعداد کالا', width: 0.9 },
  status: { label: 'وضعیت', width: 1.2 },
  keeper: { label: 'سرپرست', width: 1 },
  mod: { label: 'آخرین تغییر', width: 1.1 },
};

const listRow = (item: WarehouseRow): ListRow => ({
  id: item.id,
  source: item,
  name: item.name,
  code: fa(item.code),
  type: item.typeTitle,
  center: item.centerName || '—',
  items: fa(item.itemCount),
  status: statusLabel[item.status],
  // People are not defined yet; the column is ready for them.
  keeper: '—',
  mod: formatDateTime(item.updatedAtUtc),
});

function QuickView({ row, onClose, onEdit }: { row: ListRow; onClose: () => void; onEdit: () => void }) {
  const [detail, setDetail] = useState<WarehouseDetail | null>(null);
  const [error, setError] = useState('');
  useEffect(() => {
    const controller = new AbortController();
    setDetail(null);
    setError('');
    loadWarehouse(row.id, controller.signal).then(
      (next) => !controller.signal.aborted && setDetail(next),
      (reason: unknown) => !controller.signal.aborted && setError(warehouseErrors(reason, false)[0] ?? ''),
    );
    return () => controller.abort();
  }, [row.id, row.source.rowVersion]);
  return (
    <Drawer label="نمای سریع" title={row.name} lead={<span className="tag">{row.code}</span>} onClose={onClose}>
      <dl className="facts">
        <dt>وضعیت</dt>
        <dd>{row.status}</dd>
        <dt>نوع</dt>
        <dd>{row.type}</dd>
        <dt>مرکز</dt>
        <dd>{row.center}</dd>
        <dt>تعداد کالا</dt>
        <dd>{row.items}</dd>
      </dl>
      {error ? <div role="alert">{error}</div> : null}
      {!detail && !error ? <span className="muted">در حال دریافت…</span> : null}
      {detail ? (
        <>
          <h3>کالاها</h3>
          {detail.items.length === 0 ? <span className="muted">کالایی ثبت نشده است.</span> : null}
          {detail.items.slice(0, 8).map((item) => (
            <div key={item.productId} className="note row-gap">
              <span className="tag">{fa(item.code)}</span>
              <span>{itemName(item)}</span>
            </div>
          ))}
          <h3>یادداشت‌ها</h3>
          {detail.notes.length === 0 ? <span className="muted">یادداشتی ثبت نشده است.</span> : null}
          {detail.notes.map((note) => (
            <div key={note.key} className={note.isPinned ? 'note pinned' : 'note'}>
              <b>{note.title}</b>
              <div>{note.text}</div>
            </div>
          ))}
        </>
      ) : null}
      <button type="button" className="btn pri" onClick={onEdit}>
        <Icon name="edit" size={15} />
        ویرایش
      </button>
    </Drawer>
  );
}

export type WarehousesPageProps = Omit<RecordListProps, 'storageKey'> & { storageKey?: string };

export function WarehousesPage({ storageKey = 'farano.warehouses', ...props }: WarehousesPageProps) {
  const navigate = useNavigate();
  const openInNewTab = useOpenInNewTab();
  const tabs = useOptionalWorkspaceTabs();
  const tabKey = useContext(PaneTabKeyContext);
  /** The warehouses ticked when the bulk-add dialog opens; null while it is closed. */
  const [bulk, setBulk] = useState<string[] | null>(null);
  const [message, setMessage] = useState('');
  const [periodId, setPeriodId] = useState('');
  const canAddItems = props.canEdit === true;

  const config = useMemo<RecordListConfig<ListRow>>(() => {
    const openForm = (id: string) => openInNewTab(`${warehousesRoute}/${id}`);
    return {
      route: warehousesRoute,
      crumb: 'انبار ‹ اطلاعات پایه ‹ فهرست‌ها',
      noun: 'انبار',
      title: 'انبار',
      label: 'انبارها',
      loadingText: 'در حال دریافت انبارها…',
      emptyText: 'هنوز انباری تعریف نشده است. با دکمهٔ «جدید» شروع کنید.',
      deleteNote: 'این کار برگشت ندارد. انبار دارای کالا، تفصیلی، موجودی، سند، یادداشت، گفتگو یا پیوست حذف نمی‌شود.',
      columns,
      defaultHidden: ['mod'],
      defaultSort: { id: 'code', dir: 1 },
      filterFields: ['name', 'code', 'status', 'type', 'center'],
      views: [
        ['all', 'فهرست انبارها'],
        ['active', 'فهرست انبارهای فعال'],
        ['van', 'فهرست انبارهای سیار (ماشین پخش)'],
        ['both', 'فهرست انبارهای فعال و معلق'],
      ],
      inView: (row, view) =>
        view === 'active' ? row.source.status === 'active' : view === 'van' ? row.source.type === 'mobile' : view === 'both' ? row.source.status !== 'inactive' : true,
      searchKeys: ['name', 'code', 'center'],
      searchPlaceholder: 'جستجو در عنوان، کد، مرکز',
      print: warehousesPrint,
      quickReasons: {
        active: [],
        suspended: ['تعمیرات', 'انبارگردانی', 'بررسی مدیریت'],
        inactive: ['تعطیلی انبار', 'ادغام با انبار دیگر', 'پایان قرارداد'],
      },
      async load(signal) {
        const data = await loadWarehouses(signal);
        setPeriodId(data.periodId);
        return { periodId: data.periodId, allowsWrites: data.allowsWrites, rows: data.items.map(listRow) };
      },
      errors: warehouseErrors,
      changeStatus: changeWarehouseStatus,
      remove: deleteWarehouse,
      async copy(row, period, all) {
        const [detail, options] = await Promise.all([loadWarehouse(row.id), loadWarehouseOptions()]);
        if (!options.nextCode) return 'کد خالی باقی نمانده است.';
        const taken = new Set(all.map((other) => normalizedName(other.name)));
        let name = `${detail.name} (رونوشت)`;
        for (let n = 2; taken.has(normalizedName(name)); n += 1) name = `${detail.name} (رونوشت ${fa(n)})`;
        await copyWarehouse(period, detail, options.nextCode, name);
        return `رونوشت «${name}» ساخته شد.`;
      },
      exportRows(rows, _visible, all) {
        if (rows.length === 0) return 'ردیفی برای خروجی نیست.';
        // The ids go in the address, which is short: a long list names what it leaves out instead, and is never widened.
        const chosen = new Set(rows.map((row) => row.id));
        const left = all.filter((row) => !chosen.has(row.id)).map((row) => row.id);
        // A short list is always named, so a warehouse created meanwhile by someone else is not added to it.
        if (rows.length <= 100) download(exportUrl([...chosen]));
        else if (left.length === 0) download(exportUrl([]));
        else if (left.length <= 100) download(exportUrl([], left));
        else return 'برای خروجی، حداکثر ۱۰۰ انبار را انتخاب کنید یا فیلتر را بردارید.';
        return `خروجی Excel ${fa(rows.length)} انبار دریافت می‌شود.`;
      },
      async importFile(file, period) {
        const created = await importWarehouses(period, file);
        return `${fa(created)} انبار از Excel ثبت شد.`;
      },
      headerActions: (writes) => (
        <>
          {props.canCreate && writes ? (
            <button type="button" className="btn" onClick={() => download(templateUrl())}>
              <Icon name="export" size={17} />
              فایل الگوی Excel
            </button>
          ) : null}
          {canAddItems && writes ? (
            <button type="button" className="btn" title={withKeys('افزودن گروهی کالا', 'bulkAdd')} data-shortcut="bulkAdd" onClick={() => setBulk([])}>
              <Icon name="package" size={17} />
              افزودن گروهی کالا
            </button>
          ) : null}
        </>
      ),
      rowActions: (row, writes) => [
        ...(writes && canAddItems && row.source.status !== 'inactive' ? [{ label: 'افزودن کالا', icon: 'plus' as const, run: () => setBulk([row.id]) }] : []),
        {
          label: 'کالاها و جانمایی',
          icon: 'boxes' as const,
          run: () => {
            requestFormTab(row.id, 'items');
            openForm(row.id);
          },
        },
        {
          label: 'سوابق تغییرات',
          icon: 'clock' as const,
          run: () => {
            requestFormTab(row.id, 'audit');
            openForm(row.id);
          },
        },
        {
          label: 'برچسب QR',
          icon: 'tags' as const,
          run: () => setMessage('برچسب QR هنوز پیاده‌سازی نشده است.'),
        },
      ],
      selectionActions: (rows, writes) =>
        writes && canAddItems ? [{ label: 'افزودن کالا', icon: 'plus', run: () => setBulk(rows.filter((row) => row.source.status !== 'inactive').map((row) => row.id)) }] : [],
      cardLine: (row) => `${row.type}، ${row.center}`,
      renderDetail: (row, onClose, onEdit) => <QuickView row={row} onClose={onClose} onEdit={onEdit} />,
    };
  }, [navigate, props.canCreate, canAddItems]);

  // The dialog belongs to this tab; a hidden tab keeps no dialog open over another one.
  // Outside the multi-tab shell there is no pane key and the page is never hidden.
  const hidden = tabs !== null && tabKey !== null && tabs.state.activeKey !== tabKey;

  return (
    <>
      <RecordList config={config} storageKey={storageKey} {...props} />
      {message ? (
        <p role="status" className="sc font-semibold text-[#256b4f]">
          {message}
        </p>
      ) : null}
      {bulk !== null && !hidden ? (
        <BulkAddDialog
          periodId={periodId}
          initial={bulk}
          onClose={() => setBulk(null)}
          onDone={(text) => {
            setBulk(null);
            setMessage(text);
            storageChanged();
          }}
        />
      ) : null}
    </>
  );
}
