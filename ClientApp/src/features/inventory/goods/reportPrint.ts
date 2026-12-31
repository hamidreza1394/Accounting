import { statusLabel } from '../storage/api';
import { baseDoc, type PrintCells, type PrintKindId, type PrintProfile, type PrintStore } from '../../print/printModel';
import { goodsErrors, goodsRoute, loadGoods, loadLookups, type Goods, type GoodsData, type Lookup } from './api';
import { currencyReport } from './currency';
import { relationCards, relationRowId } from './relations';
import { combinations } from './variants';
import { combinationKey } from './api';

const signatures = ['تهیه‌کننده', 'تأیید مدیر'] as const;

type Line = { id: string; cells: Record<string, string> };

/** A list report of one part of the goods form, printed by the one print window. */
function report(kind: PrintKindId, title: string, columns: Record<string, string>, lines: (item: Goods, data: GoodsData, lookups: readonly Lookup[]) => Line[]): PrintProfile {
  const all = { item: 'کالا', ...columns, status: 'وضعیت کالا' };
  const standard = () => baseDoc(title, Object.keys(all).map((id) => [id, id !== 'status', id === 'item' ? 4 : 3]), [], signatures);
  return {
    kind,
    noun: 'ردیف',
    listRoute: goodsRoute,
    columns: all,
    sections: {},
    sortOptions: [['name', 'کالا']],
    groupOptions: [['item', 'کالا']],
    signatures,
    standardStore: (): PrintStore => ({ defaultId: 't1', logo: '', layouts: [{ id: 't1', name: 'فهرست', doc: standard() }] }),
    async loadRecords(signal) {
      const [data, lookups] = await Promise.all([loadGoods(signal), loadLookups(signal)]);
      const cells = data.items.flatMap((item) => lines(item, data, lookups).map((line): PrintCells => ({
        ...line.cells, id: line.id, statusId: item.status, code: item.code, name: item.title, item: item.title, status: statusLabel[item.status],
      })));
      return { cells, periodId: data.periodId };
    },
    loadCard: () => Promise.reject(new Error('list_only')),
    errors: goodsErrors,
  };
}

export const relationsPrint = report('goods-relations', 'ارتباط‌های کالا', { relation: 'نوع ارتباط', linked: 'مورد مرتبط', note: 'توضیح' },
  (item, data, lookups) => relationCards(item, data, lookups).flatMap(([relation, links]) => links.map((link) => ({
    id: relationRowId(item.id, relation, link.id), cells: { relation, linked: link.title, note: link.note ?? '' },
  }))));

export const currenciesPrint = report('goods-currencies', 'ارزهای کالا',
  { combination: 'ترکیب', currency: 'ارز', isDefault: 'پیش‌فرض', active: 'فعال', warehouse: 'انبار', sale: 'فروش' },
  (item, data, lookups) => {
    if (!item.stock.currency?.enabled) return [];
    const titles = new Map((combinations(data.attributes, item.variants).rows ?? []).map((row) => [
      combinationKey(row.map((entry) => entry.id)), row.map((entry) => entry.title).join(' / '),
    ]));
    return currencyReport(item.id, item.stock.currency, lookups, titles).map(({ id, cells: [combination, currency, isDefault, active, warehouse, sale] }) => ({
      id, cells: { combination: combination!, currency: currency!, isDefault: isDefault!, active: active!, warehouse: warehouse!, sale: sale! },
    }));
  });
