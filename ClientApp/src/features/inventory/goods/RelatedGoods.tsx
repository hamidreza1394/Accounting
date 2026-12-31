import { useEffect, useState } from 'react';
import { Alert } from '@/components/ui/Alert';
import { LoadingState } from '@/components/Feedback';
import { useOpenInNewTab } from '@/components/shell/WorkspaceTabs';
import { normalizeSearchText } from '@/lib/search';
import { statusLabel } from '../storage/api';
import { fa } from '../storage/formModel';
import { GridTable } from '../storage/formParts';
import { downloadCsv, toCsv } from '../storage/listModel';
import { requestPrint } from '../../print/printModel';
import { goodsErrors, goodsRoute, loadGoods, type Goods } from './api';

type Line = { item: Goods; role: string };

/** How one unit is used by an item, or null when it is not. */
export const unitRole = (id: string) => (item: Goods) =>
  item.unitId === id ? 'واحد اصلی' : item.stock.units.some((row) => row.unitId === id) ? 'واحد فرعی' : null;

/** Where one tax ID sits on an item, or null when it does not. */
export const taxRole = (id: string) => (item: Goods) => {
  const places = [
    ...(item.taxId === id ? ['کل کالا'] : []),
    ...(item.stock.combinationTaxes?.rows ?? []).some((row) => row.taxId === id) ? ['ترکیب ویژگی'] : [],
  ];
  return places.length ? places.join('، ') : null;
};

export const warehouseRole = (id: string) => (item: Goods) => {
  const row = item.stock.warehouses.find((entry) => entry.warehouseId === id);
  return row ? statusLabel[(['active', 'suspended', 'inactive'] as const)[row.status] ?? 'active'] : null;
};

/** The goods linked to the record of a form, seen from its side; search, Excel and print work on what is shown. */
export function RelatedGoods({ match, roleTitle, name, empty, onUnauthenticated }: {
  match: (item: Goods) => string | null;
  roleTitle: string;
  /** Names the Excel file. */
  name: string;
  empty: string;
  onUnauthenticated: (error: unknown) => boolean;
}) {
  const open = useOpenInNewTab();
  const [items, setItems] = useState<readonly Goods[] | null>(null);
  const [error, setError] = useState('');
  const [query, setQuery] = useState('');
  useEffect(() => {
    const control = new AbortController();
    loadGoods(control.signal).then((data) => setItems(data.items), (failure: unknown) => {
      if (!control.signal.aborted && !onUnauthenticated(failure)) setError(goodsErrors(failure, false).join(' '));
    });
    return () => control.abort();
  }, [onUnauthenticated]);

  if (error) return <Alert tone="error">{error}</Alert>;
  if (!items) return <LoadingState label="در حال دریافت کالاها…" />;
  const wanted = normalizeSearchText(query);
  const lines: Line[] = items.flatMap((item) => {
    const role = match(item);
    return role === null ? [] : [{ item, role }];
  });
  const shown = lines.filter(({ item, role }) => !wanted || normalizeSearchText(`${item.code} ${item.title} ${role}`).includes(wanted));

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <input className="in max-w-sm" aria-label="جستجو در کالاهای مرتبط" placeholder="جستجو در کد و عنوان…" value={query} onChange={(event) => setQuery(event.target.value)} />
        <span className="muted">{fa(shown.length)} ردیف</span>
        <button type="button" className="btn" disabled={shown.length === 0}
          onClick={() => downloadCsv(`${name}.csv`, toCsv(['کد کالا', 'عنوان کالا', roleTitle, 'وضعیت'], shown.map(({ item, role }) => [item.code, item.title, role, statusLabel[item.status]])))}>
          خروجی Excel
        </button>
        <button type="button" className="btn" disabled={shown.length === 0} onClick={() => {
          requestPrint({ kind: 'goods', ids: shown.map(({ item }) => item.id), layoutId: null, recordId: null });
          open(`${goodsRoute}/print`);
        }}>
          چاپ
        </button>
      </div>
      <GridTable
        label="کالاهای مرتبط"
        empty={wanted ? 'ردیفی با این جستجو پیدا نشد.' : empty}
        rows={shown}
        rowKey={({ item }) => item.id}
        columns={[
          { head: 'کد کالا', width: 'w-[18%]', cell: ({ item }) => <bdi dir="ltr">{item.code}</bdi> },
          { head: 'عنوان کالا', width: 'w-2/5', cell: ({ item }) => <button type="button" className="underline" onClick={() => open(`${goodsRoute}/${item.id}`)}>{item.title}</button> },
          { head: roleTitle, width: '', cell: ({ role }) => role },
          { head: 'وضعیت', width: '', cell: ({ item }) => statusLabel[item.status] },
        ]}
      />
    </div>
  );
}
