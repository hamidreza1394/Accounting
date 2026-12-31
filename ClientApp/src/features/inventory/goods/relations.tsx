import { useState } from 'react';
import { ReportButtons } from './reportButtons';
import { faNumber } from '../model';
import type { Goods, GoodsData, Lookup } from './api';

export const relationRowId = (goodsId: string, kind: string, linkId: string) => `${goodsId}:${kind}:${linkId}`;

type Link = { id: string; title: string; note?: string; to?: string };

/** The links of one item, from both sides, by the kind of link. */
export function relationCards(item: Goods, data: GoodsData, lookups: readonly Lookup[]): [string, Link[]][] {
  const { stock } = item;
  const titleOf = (list: readonly { id: string; title: string }[], id: string) => list.find((entry) => entry.id === id)?.title ?? '—';
  const goods = (entry: Goods, note = ''): Link => ({ id: entry.id, title: entry.title, note, to: `/inventory/goods/${entry.id}` });
  const byId = (ids: readonly string[]) => data.items.filter((entry) => ids.includes(entry.id));
  const others = data.items.filter((entry) => entry.id !== item.id);
  const uses = (entry: Goods) => entry.stock.formulas.flatMap((formula) => formula.items.map((part) => part.goodsId));

  const cards: [string, Link[]][] = [
    ['انبارها', stock.warehouses.map((row) => ({
      id: row.warehouseId, title: titleOf(data.warehouses, row.warehouseId), to: `/inventory/warehouses/${row.warehouseId}`,
    }))],
    ['مراکز سفارش‌گذاری', stock.reorders.map((row) => ({
      id: row.centerId, title: titleOf(data.centers, row.centerId), to: `/inventory/storage-centers/${row.centerId}`,
    }))],
    ['واحدهای سنجش', [item.unitId, ...stock.units.map((row) => row.unitId)].map((id, index) => ({
      id, title: titleOf(data.units, id), note: index === 0 ? 'واحد اصلی' : 'واحد فرعی', to: `/inventory/units/${id}`,
    }))],
    // The item's own identifier and, while turned on, those of its combinations.
    ['شناسه مالیاتی', [...new Set([item.taxId ?? '', ...(stock.combinationTaxes?.enabled ? stock.combinationTaxes.rows.map((row) => row.taxId) : [])])]
      .filter(Boolean).map((id) => ({
        id, title: titleOf(data.taxIds, id), ...(id === item.taxId ? {} : { note: 'ترکیب' }), to: `/inventory/tax-ids/${id}`,
      }))],
    ['جایگزین‌های این کالا', byId(stock.substitutes.map((row) => row.goodsId)).map((entry) => goods(entry))],
    ['این کالا جایگزینِ', others.filter((entry) => entry.stock.substitutes.some((row) => row.goodsId === item.id)).map((entry) => goods(entry))],
    ['اجزای این کالا', byId(uses(item)).map((entry) => goods(entry))],
    ['به‌کاررفته در اجزای', others.filter((entry) => uses(entry).includes(item.id)).map((entry) => goods(entry))],
    ['ویژگی‌ها', item.variants.attributes.map((row) => ({
      id: row.attributeId, title: titleOf(data.attributes, row.attributeId), note: `${faNumber(row.values.length)} مقدار`,
    }))],
    ['الگوهای بارکد', stock.patterns.map((id) => ({ id, title: titleOf(lookups, id) }))],
    ['ارزها', (stock.currency?.enabled ? stock.currency.rows : []).map((row) => ({
      id: row.currencyId, title: titleOf(lookups, row.currencyId), ...(row.isDefault ? { note: 'پیش‌فرض' } : {}),
    }))],
  ];
  return cards;
}

/** Every record this item is linked to, from both sides; a link opens the other record in a new tab. */
export function Relations({ item, data, lookups, onOpen }: {
  item: Goods;
  data: GoodsData;
  lookups: readonly Lookup[];
  onOpen: (path: string) => void;
}) {
  const [query, setQuery] = useState('');
  const cards = relationCards(item, data, lookups);
  const wanted = query.trim();

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <input className="in max-w-sm" aria-label="جستجو در ارتباط‌ها" placeholder="جستجو در ارتباط‌ها…" value={query} onChange={(event) => setQuery(event.target.value)} />
        <ReportButtons onOpen={onOpen} kind="goods-relations" name={`relations-${item.code}`} header={['نوع ارتباط', 'مورد مرتبط', 'توضیح']}
          rows={cards.flatMap(([title, links]) => links.filter((link) => !wanted || `${title} ${link.title} ${link.note ?? ''}`.includes(wanted))
            .map((link) => ({ id: relationRowId(item.id, title, link.id), cells: [title, link.title, link.note ?? ''] })))} />
      </div>
      <div className="grid gap-3 md:grid-cols-2 xl:grid-cols-3">
        {cards.map(([title, links]) => {
          const shown = links.filter((link) => !wanted || `${title} ${link.title} ${link.note ?? ''}`.includes(wanted));
          return (
            <section key={title} className="rounded-xl border border-line bg-white p-3" aria-label={title}>
              <h3 className="mb-2 flex justify-between font-bold">{title}<span className="muted">{faNumber(shown.length)}</span></h3>
              {shown.length === 0 ? <p className="muted">ارتباطی نیست.</p> : (
                <ul className="m-0 flex list-none flex-col gap-1 p-0">
                  {shown.map((link) => (
                    <li key={link.id} className="flex flex-wrap items-center gap-2">
                      {link.to ? <button type="button" className="btn" onClick={() => onOpen(link.to!)}>{link.title}</button> : <span>{link.title}</span>}
                      {link.note ? <span className="muted">{link.note}</span> : null}
                    </li>
                  ))}
                </ul>
              )}
            </section>
          );
        })}
      </div>
    </div>
  );
}
