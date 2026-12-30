import { loadCenter, loadCenters, loadOptions, statusLabel, storageErrors, type CenterDetail, type CenterList, type Warehouse } from './api';
import { fa } from './formModel';
import { baseDoc, onlyColumns, type CardData, type PrintProfile, type PrintStore } from '../../print/printModel';
import { regionTree } from './regionTree';

const signatures = ['امضای انباردار', 'تأیید مدیر'] as const;
const sections = { basic: 'مشخصات', place: 'موقعیت و تماس', docks: 'جایگاه‌ها و انبارها', links: 'تفصیلی‌های مرتبط', notes: 'یادداشت‌ها' };
const columns = { code: 'کد', name: 'نام مرکز', region: 'بخش', status: 'وضعیت', phone: 'تلفن', address: 'آدرس' };

const standard = (title: string) =>
  baseDoc(
    title,
    [
      ['code', true, 1],
      ['name', true, 4],
      ['region', true, 2],
      ['status', true, 2],
      ['phone', false, 2],
      ['address', false, 3],
    ],
    Object.keys(sections),
    signatures,
  );

const standardStore = (): PrintStore => ({
  defaultId: 't1',
  logo: '',
  layouts: [
    { id: 't1', name: 'فهرست کامل (رسمی)', doc: standard('فهرست مراکز نگهداری کالا') },
    { id: 't2', name: 'فهرست مختصر', doc: { ...onlyColumns(standard('فهرست مختصر مراکز'), ['code', 'name']), theme: 'minimal', extras: [] } },
    {
      id: 't3',
      name: 'اطلاعات تماس مراکز',
      doc: { ...onlyColumns(standard('اطلاعات تماس مراکز نگهداری'), ['name', 'region', 'phone', 'address']), theme: 'color', accent: '#1d6a70', orient: 'l', extras: [] },
    },
    { id: 'card', name: 'شناسنامهٔ مرکز', doc: { ...standard('شناسنامهٔ مرکز نگهداری کالا'), kind: 'card' } },
  ],
});

function cardData(detail: CenterDetail, list: CenterList, warehouses: Warehouse[]): CardData {
  const region = regionTree(list.regions).find((node) => node.id === detail.regionId)?.path ?? '—';
  const linked = warehouses.filter((w) => detail.warehouseIds.includes(w.id));
  const tafsili: [string, string][] = detail.tafsiliCode || detail.tafsiliTitle ? [[fa(detail.tafsiliCode), detail.tafsiliTitle]] : [];
  return {
    code: detail.code,
    sections: {
      basic: [
        ['کد', fa(detail.code)],
        ['نام', detail.name],
        ['وضعیت', statusLabel[detail.status]],
      ],
      place: [
        ['بخش', region],
        ['تلفن', fa(detail.phone || '—')],
        ['کد پستی', fa(detail.postalCode || '—')],
        ['آدرس', detail.address || '—'],
      ],
      docks: [
        ...detail.docks.map((dock): [string, string] => [dock.isDefault ? 'جایگاه پیش‌فرض' : 'جایگاه', dock.name]),
        ...linked.map((w): [string, string] => ['انبار', w.name]),
      ],
      links: tafsili,
      notes: detail.notes.map((note): [string, string] => [`${note.title}:`, note.text]),
    },
  };
}

export const centersPrint: PrintProfile = {
  kind: 'centers',
  noun: 'مرکز',
  listRoute: '/inventory/storage-centers',
  columns,
  sections,
  sortOptions: [
    ['code', 'کد'],
    ['name', 'نام'],
    ['region', 'بخش'],
  ],
  groupOptions: [
    ['region', 'بخش'],
    ['status', 'وضعیت'],
  ],
  signatures,
  standardStore,
  async loadRecords(signal) {
    const data = await loadCenters(signal);
    const paths = new Map(regionTree(data.regions).map((node) => [node.id, node.path]));
    const cells = data.items.map((item) => ({
      id: item.id,
      statusId: item.status,
      code: fa(item.code),
      name: item.name,
      region: paths.get(item.regionId ?? '') ?? '—',
      status: statusLabel[item.status],
      phone: item.phone ? fa(item.phone) : '—',
      address: item.address || '—',
    }));
    // The list names its period, so a print never accepts rows of another company's work context.
    return { cells, periodId: data.periodId };
  },
  async loadCard(id, signal) {
    const [detail, list, options] = await Promise.all([loadCenter(id, signal), loadCenters(signal), loadOptions(signal)]);
    return cardData(detail, list, options.warehouses);
  },
  errors: storageErrors,
};
