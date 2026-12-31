import { WarehouseAllocationDialog } from './allocation';
import { useState, type ReactNode } from 'react';
import { faNumber } from '../model';
import { latinNumber } from '../taxid/api';
import {
  combinationKey,
  combinationStatuses,
  defaultPolicy,
  maxBarcodes,
  newBarcode,
  unitNumbers,
  type AttributeOption,
  type Barcode,
  type Option,
  type StockFactor,
  type StockPolicy,
  type StockWarehouse,
  type SubUnit,
  type Variants,
  type WarehouseOption,
} from './api';
import { LinkCombo, type ComboItem } from './LinkCombo';
import { combinations } from './variants';

export const newFactor = (rows: readonly StockFactor[], factorId: string): StockFactor => ({
  factorId,
  priority: String(Math.max(0, ...rows.map((row) => Number(latinNumber(row.priority)) || 0)) + 1),
  affectsPrice: true,
  inStocktaking: true,
  optionalInDraft: false,
});

/** An attribute the item starts to use becomes a control factor; one it no longer uses stops being one. */
export function linkFactors(rows: readonly StockFactor[], before: Variants, after: Variants): StockFactor[] {
  const had = before.attributes.map((entry) => entry.attributeId);
  const has = after.attributes.map((entry) => entry.attributeId);
  let next = rows.filter((row) => !had.includes(row.factorId) || has.includes(row.factorId));
  for (const id of has) {
    if (!had.includes(id) && !next.some((row) => row.factorId === id)) next = [...next, newFactor(next, id)];
  }
  return next;
}

const replace = <Row,>(rows: readonly Row[], index: number, patch: Partial<Row>) =>
  rows.map((row, at) => (at === index ? { ...row, ...patch } : row));
/** A record already on another row is not offered again. */
const unused = <Item extends ComboItem>(items: readonly Item[], taken: readonly string[], own: string) =>
  items.filter((item) => item.id === own || !taken.includes(item.id));

function Rows({ caption, heads, empty, readOnly, onAdd, children, count }: {
  caption: string;
  heads: readonly string[];
  empty: string;
  readOnly: boolean;
  onAdd: () => void;
  children: ReactNode;
  count: number;
}) {
  return (
    <div className="flex flex-col gap-2">
      {/* No scrolling box around the table: it would cut off the open list of a combobox. */}
      {count > 0 ? (
        <table className="variants">
          <caption className="mb-2 text-start font-semibold">{caption} ({faNumber(count)})</caption>
          <thead>
            <tr>
              {heads.map((head) => <th scope="col" key={head}>{head}</th>)}
              <th scope="col"><span className="sr-only">حذف</span></th>
            </tr>
          </thead>
          <tbody>{children}</tbody>
        </table>
      ) : <div className="empty">{empty}</div>}
      <div>
        <button type="button" className="btn" disabled={readOnly} onClick={onAdd}>+ ردیف {caption}</button>
      </div>
    </div>
  );
}

const Remove = ({ label, disabled, onClick }: { label: string; disabled: boolean; onClick: () => void }) => (
  <td data-label="حذف">
    <button type="button" className="btn" aria-label={label} disabled={disabled} onClick={onClick}>حذف</button>
  </td>
);

const unitLabels: Record<(typeof unitNumbers)[number], string> = {
  factor: 'ضریب تبدیل به واحد اصلی',
  tolerance: 'تلرانس (٪)',
  weight: 'وزن (کیلوگرم)',
  length: 'طول (سانتی‌متر)',
  width: 'عرض (سانتی‌متر)',
  height: 'ارتفاع (سانتی‌متر)',
};

function volume(row: SubUnit) {
  const [length, width, height] = [row.length, row.width, row.height].map((value) => Number(latinNumber(value)));
  const result = length! * width! * height!;
  return Number.isFinite(result) && result > 0 ? faNumber(Math.round(result * 100) / 100) : '—';
}

export function SubUnits({ rows, onChange, readOnly, units, mainUnitId, onNewUnit, onReload }: {
  rows: readonly SubUnit[];
  onChange: (next: SubUnit[]) => void;
  readOnly: boolean;
  units: readonly Option[];
  mainUnitId: string;
  onNewUnit: () => void;
  onReload: () => void;
}) {
  const taken = [mainUnitId, ...rows.map((row) => row.unitId)];
  return (
    <Rows caption="واحد فرعی" count={rows.length} readOnly={readOnly} empty="واحد فرعی ثبت نشده است."
      heads={['واحد سنجش', ...unitNumbers.map((key) => unitLabels[key]), 'حجم (cm³)', 'پیش‌فرض']}
      onAdd={() => onChange([...rows, { unitId: '', factor: '', tolerance: '', weight: '', length: '', width: '', height: '', isDefault: false }])}>
      {rows.map((row, index) => (
        <tr key={index}>
          <td data-label="واحد سنجش">
            <LinkCombo label={`واحد فرعی ${faNumber(index + 1)}`} items={unused(units, taken, row.unitId)} value={row.unitId} required disabled={readOnly}
              onChange={(unitId) => onChange(replace(rows, index, { unitId }))} onNew={onNewUnit} onReload={onReload} />
          </td>
          {unitNumbers.map((key) => (
            <td key={key} data-label={unitLabels[key]}>
              <input className="in" dir="ltr" inputMode="decimal" maxLength={15} aria-label={`${unitLabels[key]} ردیف ${faNumber(index + 1)}`}
                readOnly={readOnly} value={row[key]} onChange={(event) => onChange(replace(rows, index, { [key]: event.target.value }))} />
            </td>
          ))}
          <td data-label="حجم (cm³)">{volume(row)}</td>
          <td data-label="پیش‌فرض">
            <input type="checkbox" aria-label={`واحد پیش‌فرض ردیف ${faNumber(index + 1)}`} checked={row.isDefault} disabled={readOnly}
              onChange={(event) => onChange(rows.map((entry, at) => ({ ...entry, isDefault: at === index && event.target.checked })))} />
          </td>
          <Remove label={`حذف واحد فرعی ردیف ${faNumber(index + 1)}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))} />
        </tr>
      ))}
    </Rows>
  );
}

export function GoodsWarehouses({ rows, onChange, readOnly, warehouses, onOpen, onReload }: {
  rows: readonly StockWarehouse[];
  onChange: (next: StockWarehouse[]) => void;
  readOnly: boolean;
  warehouses: readonly WarehouseOption[];
  onOpen: (id: string | null) => void;
  onReload: () => void;
}) {
  const taken = rows.map((row) => row.warehouseId);
  const [bulk, setBulk] = useState(false);
  return (
    <>
    {readOnly ? null : (
      <button type="button" className="btn self-start" onClick={() => setBulk(true)}>تخصیص گروهی انبار</button>
    )}
    {bulk ? (
      <WarehouseAllocationDialog warehouses={warehouses} have={taken} onClose={() => setBulk(false)}
        onConfirm={(ids) => {
          onChange([...rows.filter((row) => row.warehouseId), ...ids.map((warehouseId) => ({ warehouseId, status: 0 }))]);
          setBulk(false);
        }} />
    ) : null}
    <Rows caption="انبار کالا" count={rows.length} readOnly={readOnly} empty="انباری به این کالا تخصیص داده نشده است."
      heads={['انبار', 'مرکز نگهداری', 'وضعیت']} onAdd={() => onChange([...rows, { warehouseId: '', status: 0 }])}>
      {rows.map((row, index) => {
        const chosen = warehouses.find((entry) => entry.id === row.warehouseId);
        return (
          <tr key={index}>
            <td data-label="انبار">
              <LinkCombo label={`انبار ${faNumber(index + 1)}`} items={unused(warehouses, taken, row.warehouseId)} value={row.warehouseId} required
                disabled={readOnly} onChange={(warehouseId) => onChange(replace(rows, index, { warehouseId }))}
                onNew={() => onOpen(null)} onEdit={onOpen} onReload={onReload} />
            </td>
            <td data-label="مرکز نگهداری">
              {chosen?.center || '—'}
              {chosen && !chosen.isActive ? <span className="muted"> — انبار غیرفعال است</span> : null}
            </td>
            <td data-label="وضعیت">
              <LinkCombo label={`وضعیت انبار ${faNumber(index + 1)}`} items={combinationStatuses} value={String(row.status)} noClear disabled={readOnly}
                onChange={(status) => onChange(replace(rows, index, { status: Number(status) }))} />
            </td>
            <Remove label={`حذف انبار ردیف ${faNumber(index + 1)}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))} />
          </tr>
        );
      })}
    </Rows>
    </>
  );
}

/** The barcodes of the item and of its combinations. Each of them has at most one default. */
export function Barcodes({ rows, onChange, readOnly, units, mainUnitId, subUnits, attributes, variants }: {
  rows: readonly Barcode[];
  onChange: (next: Barcode[]) => void;
  readOnly: boolean;
  units: readonly Option[];
  mainUnitId: string;
  subUnits: readonly SubUnit[];
  attributes: readonly AttributeOption[];
  variants: Variants;
}) {
  const [query, setQuery] = useState('');
  const live = (combinations(attributes, variants).rows ?? []).filter((row) => {
    const key = combinationKey(row.map((value) => value.id));
    return variants.combinations.find((entry) => combinationKey(entry.values) === key)?.status !== 2;
  });
  const owners = live.map((row) => ({ id: combinationKey(row.map((value) => value.id)), title: row.map((value) => value.title).join(' / ') }));
  const lost = rows.map((row) => combinationKey(row.combination)).filter((key) => key && !owners.some((owner) => owner.id === key));
  const items = [{ id: 'item', title: 'عمومی کالا' }, ...owners, ...[...new Set(lost)].map((id) => ({ id, title: 'ترکیبِ تغییرکرده' }))];
  const unitItems = units.filter((unit) => unit.id === mainUnitId || subUnits.some((row) => row.unitId === unit.id));
  const bare = owners.filter((owner) => !rows.some((row) => combinationKey(row.combination) === owner.id));

  const make = (taken: readonly Barcode[], key: string): Barcode => {
    let code = newBarcode();
    while (taken.some((row) => row.code === code)) code = newBarcode();
    return {
      code, unitId: '', isActive: true, combination: key ? key.split(',') : null,
      isDefault: !taken.some((row) => row.isDefault && combinationKey(row.combination) === key),
    };
  };
  const full = rows.length >= maxBarcodes;
  const shown = rows.map((row, index) => [row, index] as const).filter(([row]) => !query || row.code.toLowerCase().includes(query.trim().toLowerCase()));

  return (
    <div className="flex flex-col gap-2">
      {lost.length > 0 ? <p role="status" className="note">ترکیب برخی بارکدها تغییر کرده است؛ ترکیب درست آن‌ها را دوباره انتخاب کنید.</p> : null}
      <div className="flex flex-wrap items-center gap-2">
        <input className="in" type="search" dir="ltr" aria-label="جستجوی بارکد" placeholder="جستجوی بارکد" value={query} onChange={(event) => setQuery(event.target.value)} />
        <button type="button" className="btn" disabled={readOnly || full} onClick={() => onChange([...rows, make(rows, '')])}>ساخت بارکد</button>
        {owners.length > 0 ? (
          <button type="button" className="btn" disabled={readOnly || bare.length === 0 || rows.length + bare.length > maxBarcodes}
            onClick={() => onChange(bare.reduce<Barcode[]>((list, owner) => [...list, make(list, owner.id)], [...rows]))}>
            ساخت برای ترکیب‌های بدون بارکد ({faNumber(bare.length)})
          </button>
        ) : null}
      </div>
      <Rows caption="بارکد" count={rows.length} readOnly={readOnly || full} empty="بارکدی ثبت نشده است."
        heads={['بارکد', 'ترکیب ویژگی', 'واحد سنجش', 'پیش‌فرض', 'فعال']}
        onAdd={() => onChange([...rows, { code: '', unitId: '', isDefault: rows.length === 0, isActive: true, combination: null }])}>
        {shown.map(([row, index]) => {
          const key = combinationKey(row.combination);
          return (
            <tr key={index}>
              <td data-label="بارکد">
                <input className="in min-w-[17ch]" dir="ltr" autoComplete="off" maxLength={64} aria-label={`بارکد ردیف ${faNumber(index + 1)}`} readOnly={readOnly}
                  value={row.code} onChange={(event) => onChange(replace(rows, index, { code: event.target.value }))}
                  onKeyDown={(event) => { if (event.key === 'Enter') event.preventDefault(); }} />
              </td>
              <td data-label="ترکیب ویژگی">
                <LinkCombo label={`ترکیب بارکد ${faNumber(index + 1)}`} items={items} value={key || 'item'} noClear disabled={readOnly}
                  onChange={(next) => onChange(replace(rows, index, { combination: next === 'item' ? null : next.split(','), isDefault: false }))} />
              </td>
              <td data-label="واحد سنجش">
                <LinkCombo label={`واحد بارکد ${faNumber(index + 1)}`} items={unitItems} value={row.unitId || mainUnitId} noClear disabled={readOnly}
                  onChange={(unitId) => onChange(replace(rows, index, { unitId: unitId === mainUnitId ? '' : unitId }))} />
              </td>
              <td data-label="پیش‌فرض">
                <input type="checkbox" aria-label={`بارکد پیش‌فرض ردیف ${faNumber(index + 1)}`} checked={row.isDefault} disabled={readOnly}
                  onChange={(event) => onChange(rows.map((entry, at) => (at === index ? { ...entry, isDefault: event.target.checked }
                    : event.target.checked && combinationKey(entry.combination) === key ? { ...entry, isDefault: false } : entry)))} />
              </td>
              <td data-label="فعال">
                <input type="checkbox" aria-label={`بارکد فعال ردیف ${faNumber(index + 1)}`} checked={row.isActive} disabled={readOnly}
                  onChange={(event) => onChange(replace(rows, index, { isActive: event.target.checked }))} />
              </td>
              <Remove label={`حذف بارکد ردیف ${faNumber(index + 1)}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))} />
            </tr>
          );
        })}
      </Rows>
    </div>
  );
}

const factorFlags = [
  ['affectsPrice', 'مؤثر در قیمت‌گذاری'],
  ['inStocktaking', 'مؤثر در انبارگردانی'],
  ['optionalInDraft', 'اختیاری در اسناد موقت'],
] as const;

export function ControlFactors({ rows, onChange, readOnly, items, onNew, onReload }: {
  rows: readonly StockFactor[];
  onChange: (next: StockFactor[]) => void;
  readOnly: boolean;
  items: readonly ComboItem[];
  onNew: (() => void) | undefined;
  onReload: () => void;
}) {
  const taken = rows.map((row) => row.factorId);
  return (
    <Rows caption="عامل کنترلی" count={rows.length} readOnly={readOnly} empty="عامل کنترلی ثبت نشده است."
      heads={['اولویت', 'نام عامل', ...factorFlags.map(([, label]) => label)]} onAdd={() => onChange([...rows, newFactor(rows, '')])}>
      {rows.map((row, index) => (
        <tr key={index}>
          <td data-label="اولویت">
            <input className="in narrow" dir="ltr" inputMode="numeric" maxLength={3} aria-label={`اولویت ردیف ${faNumber(index + 1)}`} readOnly={readOnly}
              value={row.priority} onChange={(event) => onChange(replace(rows, index, { priority: event.target.value }))} />
          </td>
          <td data-label="نام عامل">
            <LinkCombo label={`عامل ${faNumber(index + 1)}`} items={unused(items, taken, row.factorId)} value={row.factorId} required disabled={readOnly}
              onChange={(factorId) => onChange(replace(rows, index, { factorId }))} onNew={onNew} onReload={onReload} />
          </td>
          {factorFlags.map(([key, label]) => (
            <td key={key} data-label={label}>
              <input type="checkbox" aria-label={`${label} ردیف ${faNumber(index + 1)}`} checked={row[key]} disabled={readOnly}
                onChange={(event) => onChange(replace(rows, index, { [key]: event.target.checked }))} />
            </td>
          ))}
          <Remove label={`حذف عامل ردیف ${faNumber(index + 1)}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))} />
        </tr>
      ))}
    </Rows>
  );
}

const rules = [
  ['negative', 'موجودی منفی', 'خروجی بیشتر از موجودی'],
  ['belowMinimum', 'کمتر شدن از حداقل', 'خروجی که موجودی را زیر حداقلِ سفارش‌گذاری ببرد'],
  ['aboveMaximum', 'بیشتر شدن از حداکثر', 'ورودی که موجودی را بالاتر از حداکثر ببرد'],
  ['expired', 'خروج کالای تاریخ‌گذشته', 'خروج سری‌ای که تاریخ مصرفش گذشته است'],
] as const;
const modes = ['مجاز', 'هشدار', 'توقف'];
const levels = ['کل شرکت', 'هر انبار', 'هر انبار و ترکیب ویژگی'];

/** The rules a stock document will follow for this item. */
export function PolicySection({ policy, onChange, readOnly, expiry, hasCombinations }: {
  policy: StockPolicy | null;
  onChange: (next: StockPolicy) => void;
  readOnly: boolean;
  expiry: boolean;
  hasCombinations: boolean;
}) {
  const [folded, setFolded] = useState(false);
  const value = policy ?? defaultPolicy;
  const level = value.level === 2 && !hasCombinations ? 1 : value.level;
  const change = (patch: Partial<StockPolicy>) => onChange({ ...value, level, ...patch });
  return (
    <section className="panel p-3" aria-label="سیاست کنترل موجودی">
      <button type="button" className="btn" aria-expanded={!folded} onClick={() => setFolded(!folded)}>
        {folded ? '◂' : '▾'} سیاست کنترل موجودی
      </button>
      {folded ? (
        <p className="muted mt-2">
          {rules.filter(([key]) => key !== 'expired' || expiry).map(([key, title]) => `${title}: ${modes[value[key]]}`).join('، ')}، سطح: {levels[level]}
        </p>
      ) : (
        <div className="mt-3 flex flex-col gap-3">
          {rules.map(([key, title, hint]) => {
            const off = key === 'expired' && !expiry;
            return (
              <div key={key} className="flex flex-wrap items-center gap-3">
                <div className="min-w-[200px] flex-1">
                  <b className="block">{title}</b>
                  <span className="muted">{hint}{off ? ' — ابتدا «تاریخ مصرف» را در کنترل‌ها روشن کنید.' : ''}</span>
                </div>
                <div className="seg" role="group" aria-label={title}>
                  {modes.map((label, mode) => (
                    <button key={label} type="button" aria-pressed={value[key] === mode} disabled={readOnly || off} onClick={() => change({ [key]: mode })}>
                      {label}
                    </button>
                  ))}
                </div>
              </div>
            );
          })}
          <div className="flex flex-wrap items-center gap-3">
            <b>سطح کنترل مانده</b>
            <div className="seg" role="group" aria-label="سطح کنترل مانده">
              {levels.map((label, index) => (index === 2 && !hasCombinations ? null : (
                <button key={label} type="button" aria-pressed={level === index} disabled={readOnly} onClick={() => change({ level: index })}>{label}</button>
              )))}
            </div>
          </div>
          <label className="check-line">
            <input type="checkbox" checked={value.checkBackdated} disabled={readOnly} onChange={(event) => change({ checkBackdated: event.target.checked })} />
            سند با تاریخ گذشته هم کنترل شود
          </label>
          {value.negative !== 2 ? <div className="note">با موجودی منفی، بهای خروج تا رسیدن رسید ورود موقت است و ممکن است پس از محاسبهٔ دوباره تغییر کند.</div> : null}
          <p className="muted">این قانون‌ها هنگام ثبت اسناد انبار به‌کار می‌روند؛ اسناد انبار هنوز پیاده نشده‌اند.</p>
        </div>
      )}
    </section>
  );
}
