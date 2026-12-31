import { useId, useState } from 'react';
import { faNumber } from '../model';
import { combinations } from './variants';
import { combinationKey, type AttributeOption, type CombinationCurrency, type Currencies, type CurrencyRow, type Option, type Variants } from './api';
import { LinkCombo } from './LinkCombo';
import { ReportButtons } from './reportButtons';

/** One line per currency of the item or of a combination that has its own. */
export function currencyReport(goodsId: string, value: Currencies, items: readonly Option[], titles: ReadonlyMap<string, string>) {
  const yes = (on: boolean) => (on ? 'بله' : 'خیر');
  const line = (key: string, combination: string, row: CurrencyRow) => ({
    id: `${goodsId}:${key}:${row.currencyId}`,
    cells: [combination, items.find((entry) => entry.id === row.currencyId)?.title ?? '—', yes(row.isDefault), yes(row.isActive), yes(row.warehouse), yes(row.sale)],
  });
  return [
    ...value.rows.map((row) => line('', 'کل کالا', row)),
    ...(value.perCombination ? value.combinations : []).flatMap((entry) => {
      const key = combinationKey(entry.combination);
      return (entry.rows ?? []).map((row) => line(key, titles.get(key) ?? 'ترکیبِ تغییرکرده', row));
    }),
  ];
}

const blank: Currencies = { enabled: false, perCombination: false, rows: [], combinations: [] };

/** Exactly one of the active currencies is the default. */
export function withDefault(rows: readonly CurrencyRow[]): CurrencyRow[] {
  const chosen = rows.find((row) => row.isDefault && row.isActive) ?? rows.find((row) => row.isActive);
  return rows.map((row) => ({ ...row, isDefault: row === chosen }));
}

type Props = {
  value: Currencies | null;
  onChange: (next: Currencies) => void;
  readOnly: boolean;
  items: readonly Option[];
  attributes: readonly AttributeOption[];
  variants: Variants;
  canSell: boolean;
  stockless: boolean;
  /** Set for a saved item; only then is there something to report. */
  goodsId?: string | null;
  /** The form holds currencies not saved yet; a print would show the saved ones. */
  unsaved?: boolean;
  onOpen?: (path: string) => void;
  onNew?: (() => void) | undefined;
  onEdit?: ((id: string) => void) | undefined;
  onReload: () => void;
};

/** The currencies of the item, or of each of its combinations. */
export function GoodsCurrencies(props: Props) {
  const { onChange, readOnly, items } = props;
  const value = props.value ?? blank;
  // Forms in other workspace tabs stay mounted, so a radio group name has to be this editor's own.
  const groupId = useId();
  const [query, setQuery] = useState('');
  const [picked, setPicked] = useState<ReadonlySet<string>>(new Set());
  const all = (combinations(props.attributes, props.variants).rows ?? []).map((row) => ({
    key: combinationKey(row.map((entry) => entry.id)), ids: row.map((entry) => entry.id), title: row.map((entry) => entry.title).join(' / '),
  }));
  const per = value.perCombination && all.length > 0;
  const tooMany = combinations(props.attributes, props.variants).rows === null;
  const stored = new Map(value.combinations.map((entry) => [combinationKey(entry.combination), entry]));
  const entryOf = (key: string, ids: string[]): CombinationCurrency => stored.get(key) ?? { combination: ids, isActive: true, rows: null };
  const shown = all.filter((combo) => combo.title.includes(query.trim()));

  /** Writes the changed combinations; one that says nothing of its own is not kept. */
  const writeCombos = (keys: ReadonlySet<string>, patch: (entry: CombinationCurrency) => CombinationCurrency) => {
    const next = new Map(stored);
    for (const combo of all.filter((entry) => keys.has(entry.key))) {
      const entry = patch(entryOf(combo.key, combo.ids));
      if (entry.isActive && entry.rows === null) next.delete(combo.key);
      else next.set(combo.key, entry);
    }
    onChange({ ...value, combinations: [...next.values()] });
  };

  const list = (group: string, label: string, rows: readonly CurrencyRow[], write: (next: CurrencyRow[]) => void, locked: boolean) => {
    const patch = (index: number, part: Partial<CurrencyRow>) =>
      write(withDefault(rows.map((row, at) => (at === index ? { ...row, ...part } : part.isDefault ? { ...row, isDefault: false } : row))));
    const tick = (index: number, text: string, checked: boolean, part: (next: boolean) => Partial<CurrencyRow>, blocked = false) => (
      <label className="l">
        <input type="checkbox" aria-label={`${text} ارز ${faNumber(index + 1)} ${label}`} checked={checked}
          disabled={locked || (blocked && !checked)} onChange={(event) => patch(index, part(event.target.checked))} />
        {text}
      </label>
    );
    return (
      <div className="flex flex-col gap-2">
        {rows.length === 0 ? <div className="empty">ارزی افزوده نشده است.</div> : null}
        {rows.map((row, index) => (
          <div key={row.currencyId} className="flex flex-wrap items-center gap-3">
            <b className="min-w-40">{items.find((item) => item.id === row.currencyId)?.title ?? '—'}</b>
            {tick(index, 'انبار', row.warehouse, (warehouse) => ({ warehouse }), props.stockless)}
            {tick(index, 'فروش', row.sale, (sale) => ({ sale }), !props.canSell)}
            {tick(index, 'فعال', row.isActive, (isActive) => ({ isActive }))}
            <label className="l">
              <input type="radio" name={`${groupId}-default-${group}`} aria-label={`پیش‌فرض ارز ${faNumber(index + 1)} ${label}`} checked={row.isDefault}
                disabled={locked || !row.isActive} onChange={() => patch(index, { isDefault: true })} />
              پیش‌فرض
            </label>
            <button type="button" className="btn" disabled={locked} aria-label={`حذف ارز ${faNumber(index + 1)} ${label}`}
              onClick={() => write(withDefault(rows.filter((_, at) => at !== index)))}>حذف</button>
          </div>
        ))}
        {locked ? null : (
          <div className="max-w-sm">
            <LinkCombo label={`افزودن ارز ${label}`} items={items.filter((item) => !rows.some((row) => row.currencyId === item.id))} value=""
              onChange={(currencyId) => {
                if (currencyId) write(withDefault([...rows, { currencyId, isDefault: false, isActive: true, warehouse: !props.stockless, sale: props.canSell }]));
              }}
              onNew={props.onNew} onEdit={props.onEdit} onReload={props.onReload} />
          </div>
        )}
      </div>
    );
  };

  const bulk = (text: string, patch: (entry: CombinationCurrency) => CombinationCurrency) => (
    <button type="button" className="btn" disabled={readOnly || picked.size === 0} onClick={() => writeCombos(picked, patch)}>{text}</button>
  );

  return (
    <div className="flex flex-col gap-3">
      <label className="l font-bold">
        <input type="checkbox" checked={value.enabled} disabled={readOnly} onChange={(event) => onChange({ ...value, enabled: event.target.checked })} />
        کالا ارزی است
      </label>
      {props.goodsId && props.onOpen && value.enabled ? (
        <div className="flex flex-wrap gap-2">
          <ReportButtons unsaved={props.unsaved} onOpen={props.onOpen} kind="goods-currencies" name="currencies" header={['ترکیب', 'ارز', 'پیش‌فرض', 'فعال', 'انبار', 'فروش']}
            rows={currencyReport(props.goodsId, value, items, new Map(all.map((combo) => [combo.key, combo.title])))} />
        </div>
      ) : null}
      {!value.enabled ? <div className="empty">برای تعریف ارز، «کالا ارزی است» را روشن کنید.</div> : (
        <>
          {tooMany && value.perCombination ? <p className="note">تعداد ترکیب‌ها زیاد است و ارزهای هر ترکیب اینجا نمایش داده نمی‌شود؛ مقدارهای ذخیره‌شده باقی می‌مانند.</p> : null}
          {all.length > 0 || tooMany ? (
            <div className="flex flex-wrap gap-3" role="radiogroup" aria-label="مبنای ارز">
              {([[false, 'بر اساس کالا'], [true, 'بر اساس ترکیب کالا و ویژگی']] as const).map(([basis, text]) => (
                <label key={text} className="l">
                  <input type="radio" name={`${groupId}-basis`} checked={value.perCombination === basis} disabled={readOnly}
                    onChange={() => onChange({ ...value, perCombination: basis })} />
                  {text}
                </label>
              ))}
            </div>
          ) : null}
          <section className="rounded-xl border border-line p-3">
            <h3 className="mb-2 font-bold">{per ? 'ارزهای پایهٔ کالا' : 'ارزهای کالا'}</h3>
            {list('item', 'کالا', value.rows, (rows) => onChange({ ...value, rows }), readOnly)}
          </section>
          {per ? (
            <>
              <div className="flex flex-wrap items-center gap-2">
                <input className="in max-w-60" aria-label="جستجوی ترکیب" placeholder="جستجوی ترکیب…" value={query} onChange={(event) => setQuery(event.target.value)} />
                <button type="button" className="btn" onClick={() => setPicked(new Set(shown.map((combo) => combo.key)))}>انتخاب همه</button>
                <button type="button" className="btn" onClick={() => setPicked(new Set())}>عدم انتخاب همه</button>
                <button type="button" className="btn" onClick={() => setPicked((current) => {
                  const next = new Set(current);
                  // Only what the search shows is flipped; the rest keeps its tick.
                  for (const combo of shown) if (!next.delete(combo.key)) next.add(combo.key);
                  return next;
                })}>معکوس</button>
                {bulk('فعال کردن', (entry) => ({ ...entry, isActive: true }))}
                {bulk('غیرفعال کردن', (entry) => ({ ...entry, isActive: false }))}
                {bulk('مانند کالا', (entry) => ({ ...entry, rows: null }))}
              </div>
              {shown.map((combo) => {
                const entry = entryOf(combo.key, combo.ids);
                const one = new Set([combo.key]);
                return (
                  <section key={combo.key} className="rounded-xl border border-line p-3" aria-label={combo.title}>
                    <div className="mb-2 flex flex-wrap items-center gap-3">
                      <label className="l font-bold">
                        <input type="checkbox" aria-label={`انتخاب ${combo.title}`} checked={picked.has(combo.key)}
                          onChange={() => setPicked((current) => {
                            const next = new Set(current);
                            if (!next.delete(combo.key)) next.add(combo.key);
                            return next;
                          })} />
                        {combo.title}
                      </label>
                      <span className="muted">{entry.isActive ? '' : 'غیرفعال · '}{entry.rows === null ? 'مانند کالا' : 'اختصاصی'}</span>
                      <button type="button" className="btn" disabled={readOnly}
                        aria-label={`${entry.rows === null ? 'تعیین اختصاصی' : 'بازگشت به ارز کالا'} ${combo.title}`}
                        onClick={() => writeCombos(one, (current) => ({ ...current, rows: current.rows === null ? value.rows.map((row) => ({ ...row })) : null }))}>
                        {entry.rows === null ? 'تعیین اختصاصی' : 'بازگشت به ارز کالا'}
                      </button>
                      <button type="button" className="btn" disabled={readOnly || picked.size === 0}
                        aria-label={`کپی روی انتخاب‌شده‌ها از ${combo.title}`}
                        onClick={() => writeCombos(picked, (current) => ({ ...current, rows: (entry.rows ?? value.rows).map((row) => ({ ...row })) }))}>
                        کپی روی انتخاب‌شده‌ها
                      </button>
                    </div>
                    {list(combo.key, combo.title, entry.rows ?? value.rows, (rows) => writeCombos(one, (current) => ({ ...current, rows })), readOnly || entry.rows === null)}
                  </section>
                );
              })}
            </>
          ) : null}
        </>
      )}
    </div>
  );
}
