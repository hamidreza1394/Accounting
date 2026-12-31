import { formatPersianDate } from '@/lib/date';
import { statusLabel } from '../storage/api';
import { fa } from '../storage/formModel';
import { baseDoc, onlyColumns, type PrintProfile, type PrintStore } from '../../print/printModel';
import { loadWarehouse, loadWarehouseOptions, loadWarehouses, warehouseErrors, warehousesRoute, itemName } from './api';

const signatures = ['امضای انباردار', 'تأیید مدیر'] as const;
const sections = { basic: 'مشخصات', place: 'مرکز و شناسه‌ها', policy: 'سیاست موجودی و فروش', items: 'کالاها و جانمایی', links: 'تفصیلی‌های مرتبط', notes: 'یادداشت‌ها' };
const columns = { code: 'کد', name: 'عنوان انبار', type: 'نوع', center: 'مرکز نگهداری', status: 'وضعیت', items: 'تعداد کالا', external: 'کد بیرونی', gln: 'GLN' };

export const stockControlLabel = { follow: 'پیروی از تنظیمات', controlled: 'کنترل می‌شود', none: 'بدون کنترل' } as const;
export const negativeStockLabel = { follow: 'پیروی از تنظیمات انبار', block: 'جلوگیری از ثبت', warn: 'هشدار و ثبت', allow: 'مجاز بدون هشدار' } as const;

const standard = (title: string) =>
  baseDoc(
    title,
    [
      ['code', true, 1],
      ['name', true, 3],
      ['type', true, 2],
      ['center', true, 2],
      ['status', true, 2],
      ['items', false, 1],
      ['external', false, 2],
      ['gln', false, 2],
    ],
    Object.keys(sections),
    signatures,
  );

const standardStore = (): PrintStore => ({
  defaultId: 't1',
  logo: '',
  layouts: [
    { id: 't1', name: 'فهرست کامل (رسمی)', doc: standard('فهرست انبارها') },
    { id: 't2', name: 'فهرست مختصر', doc: { ...onlyColumns(standard('فهرست مختصر انبارها'), ['code', 'name']), theme: 'minimal', extras: [] } },
    {
      id: 't3',
      name: 'انبارها و کالاها',
      doc: { ...onlyColumns(standard('انبارها و تعداد کالا'), ['code', 'name', 'center', 'items']), theme: 'color', accent: '#1d6a70', groupBy: 'center', extras: [] },
    },
    { id: 'card', name: 'شناسنامهٔ انبار', doc: { ...standard('شناسنامهٔ انبار'), kind: 'card' } },
  ],
});

export const warehousesPrint: PrintProfile = {
  kind: 'warehouses',
  noun: 'انبار',
  listRoute: warehousesRoute,
  columns,
  sections,
  sortOptions: [
    ['code', 'کد'],
    ['name', 'عنوان'],
    ['type', 'نوع'],
    ['center', 'مرکز نگهداری'],
  ],
  groupOptions: [
    ['center', 'مرکز نگهداری'],
    ['type', 'نوع'],
    ['status', 'وضعیت'],
  ],
  signatures,
  standardStore,
  async loadRecords(signal) {
    const data = await loadWarehouses(signal);
    const cells = data.items.map((item) => ({
      id: item.id,
      statusId: item.status,
      code: fa(item.code),
      name: item.name,
      type: item.typeTitle,
      center: item.centerName || '—',
      status: statusLabel[item.status],
      items: fa(item.itemCount),
      external: item.externalCode || '—',
      gln: item.gln ? fa(item.gln) : '—',
    }));
    // The list names its period, so a print never accepts rows of another company's work context.
    return { cells, periodId: data.periodId };
  },
  async loadCard(id, signal) {
    const [detail, options] = await Promise.all([loadWarehouse(id, signal), loadWarehouseOptions(signal)]);
    return {
      code: detail.code,
      sections: {
        basic: [
          ['کد', fa(detail.code)],
          ['عنوان', detail.name],
          ['نوع', options.types.find((type) => type.key === detail.type)?.title ?? '—'],
          ['وضعیت', statusLabel[detail.status]],
        ],
        place: [
          ['مرکز نگهداری', options.centers.find((center) => center.id === detail.storageCenterId)?.name ?? '—'],
          ['GLN', detail.gln ? fa(detail.gln) : '—'],
          ['کد بیرونی', detail.externalCode || '—'],
          ['شروع بهره‌برداری', detail.startDate ? formatPersianDate(detail.startDate) : '—'],
        ],
        policy: [
          ['کنترل موجودی', stockControlLabel[detail.stockControl]],
          ['موجودی منفی', negativeStockLabel[detail.negativeStock]],
          ['قابل فروش', detail.sellable ? 'بله' : 'خیر'],
        ],
        items: detail.items.map((item): [string, string] => [fa(item.code), item.location ? `${itemName(item)} (${item.location})` : itemName(item)]),
        links: detail.tafsiliCode || detail.tafsiliTitle ? [[fa(detail.tafsiliCode), detail.tafsiliTitle]] : [],
        notes: detail.notes.map((note): [string, string] => [`${note.title}:`, note.text]),
      },
    };
  },
  errors: warehouseErrors,
};
