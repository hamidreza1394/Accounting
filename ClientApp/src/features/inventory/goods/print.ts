import { baseDoc, onlyColumns, type PrintProfile, type PrintStore } from '../../print/printModel';
import { goodsErrors, goodsRoute, loadGoods, loadGroups, loadLookups } from './api';
import { goodsCells } from './rows';

const signatures = ['تهیه‌کننده', 'تأیید مدیر'] as const;
const sections = { basic: 'مشخصات' };
const columns = { code: 'کد', title: 'عنوان کالا', group: 'گروه', unit: 'واحد', kind: 'کالا / خدمت', types: 'نوع کالا', technical: 'شماره فنی', status: 'وضعیت' };

const standard = (title: string) =>
  baseDoc(
    title,
    [
      ['code', true, 3],
      ['title', true, 5],
      ['group', true, 4],
      ['unit', true, 2],
      ['kind', true, 2],
      ['types', true, 3],
      ['technical', false, 2],
      ['status', true, 2],
    ],
    Object.keys(sections),
    signatures,
  );

const standardStore = (): PrintStore => ({
  defaultId: 't1',
  logo: '',
  layouts: [
    { id: 't1', name: 'فهرست کامل (رسمی)', doc: standard('فهرست کالا و خدمات') },
    { id: 't2', name: 'فهرست مختصر', doc: { ...onlyColumns(standard('فهرست مختصر کالا'), ['code', 'title', 'unit']), theme: 'minimal', extras: [] } },
    { id: 'card', name: 'شناسنامهٔ کالا', doc: { ...standard('شناسنامهٔ کالا'), kind: 'card' } },
  ],
});

async function loadAll(signal: AbortSignal) {
  const [data, groups, lookups] = await Promise.all([loadGoods(signal), loadGroups(signal), loadLookups(signal)]);
  return { data, groups, lookups };
}

export const goodsPrint: PrintProfile = {
  kind: 'goods',
  noun: 'کالا',
  listRoute: goodsRoute,
  columns,
  sections,
  sortOptions: [
    ['code', 'کد'],
    ['title', 'عنوان'],
    ['group', 'گروه'],
  ],
  groupOptions: [
    ['group', 'گروه'],
    ['kind', 'کالا / خدمت'],
    ['status', 'وضعیت'],
  ],
  signatures,
  standardStore,
  async loadRecords(signal) {
    const { data, groups, lookups } = await loadAll(signal);
    const cells = data.items.map((item) => {
      const cells = goodsCells(item, data, groups, lookups);
      // The designer sorts, searches and heads a row by «name».
      return { ...cells, id: item.id, statusId: item.status, title: item.title };
    });
    // The list names its period, so a print never accepts rows of another company's work context.
    return { cells, periodId: data.periodId };
  },
  async loadCard(id, signal) {
    const { data, groups, lookups } = await loadAll(signal);
    const item = data.items.find((entry) => entry.id === id);
    if (!item) throw new Error('goods_missing');
    const cells = goodsCells(item, data, groups, lookups);
    return {
      code: item.code,
      sections: {
        basic: [
          ['کد', cells.code],
          ['عنوان', item.title],
          ['عنوان انگلیسی', item.latinTitle],
          ['گروه', cells.group],
          ['واحد سنجش اصلی', cells.unit],
          ['کالا / خدمت', cells.kind],
          ['نوع کالا', cells.types],
          ['ماهیت', cells.nature],
          ['روش قیمت‌گذاری', cells.valuation],
          ['سطح رزرو', cells.reserve],
          ['شماره فنی', item.technicalNumber],
          ['کد مرجع خارجی', item.externalCode],
          ['شناسه مالیاتی', cells.tax],
          ['شرح', item.description],
          ['وضعیت', cells.status],
        ],
      },
    };
  },
  errors: goodsErrors,
};
