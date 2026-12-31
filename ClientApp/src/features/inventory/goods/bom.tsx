import { useMemo, useState } from 'react';
import { latinNumber } from '../taxid/api';
import { faNumber } from '../model';
import type { Component, Formula, Goods, Option } from './api';
import { LinkCombo } from './LinkCombo';

const replace = <Row,>(rows: readonly Row[], index: number, patch: Partial<Row>) =>
  rows.map((row, at) => (at === index ? { ...row, ...patch } : row));
const value = (text: string) => Number(latinNumber(text || '0'));

/** `target` itself and every item made from it, directly or through other items: one walk over the formulas. */
function madeFrom(items: readonly Goods[], target: string): Set<string> {
  const usedBy = new Map<string, string[]>();
  for (const item of items) {
    for (const row of item.stock.formulas.flatMap((formula) => formula.items)) {
      const users = usedBy.get(row.goodsId);
      if (users) users.push(item.id);
      else usedBy.set(row.goodsId, [item.id]);
    }
  }
  const found = new Set([target]);
  // A set visits what is added while it is walked, and each item once, so a loop in old data ends.
  for (const id of found) for (const user of usedBy.get(id) ?? []) found.add(user);
  return found;
}

/** How much of a component making `need` units takes, waste included. */
export function componentNeed(formula: Formula, row: Component, need: string): string {
  const result = value(row.quantity) * (value(need) / value(formula.base)) * (1 + value(row.waste) / 100);
  return Number.isFinite(result) && result > 0 ? faNumber(Math.round(result * 10000) / 10000) : '—';
}

/** The formulas that make the item, and the items whose formulas use it. */
export function Formulas({ rows, onChange, readOnly, items, units, goodsId, onOpen, onReload }: {
  rows: readonly Formula[];
  onChange: (next: Formula[]) => void;
  readOnly: boolean;
  items: readonly Goods[];
  units: readonly Option[];
  goodsId: string | null;
  onOpen: (id: string | null) => void;
  onReload: () => void;
}) {
  const [need, setNeed] = useState('1');
  // The items made from this one cannot be its components; found once, not for every box on every render.
  const blocked = useMemo(() => (goodsId ? madeFrom(items, goodsId) : new Set<string>()), [items, goodsId]);
  const usedIn = items.filter((item) => item.id !== goodsId && item.stock.formulas.some((formula) => formula.items.some((row) => row.goodsId === goodsId)));
  return (
    <div className="flex flex-col gap-3">
      {rows.length === 0 ? <div className="empty">فرمولی برای ساخت این کالا ثبت نشده است.</div> : (
        <label className="l">مقدار مورد نیاز تولید
          <input className="in narrow" dir="ltr" inputMode="decimal" maxLength={15} value={need} onChange={(event) => setNeed(event.target.value)} />
        </label>
      )}
      {rows.map((formula, index) => {
        const number = faNumber(index + 1);
        const change = (patch: Partial<Formula>) => onChange(replace(rows, index, patch));
        const taken = formula.items.map((row) => row.goodsId);
        return (
          <section key={index} className="panel flex flex-col gap-2 p-3" aria-label={`فرمول ${number}`}>
            <div className="flex flex-wrap items-end gap-2">
              {([['code', 'کد فرمول', 20], ['title', 'عنوان فرمول', 100], ['base', 'مقدار تولید مبنا', 15], ['note', 'توضیحات', 500]] as const).map(([key, label, max]) => (
                <label key={key} className="l">{label}
                  <input className={key === 'code' || key === 'base' ? 'in narrow' : 'in'} maxLength={max} aria-label={`${label} ${number}`} readOnly={readOnly}
                    value={formula[key]} onChange={(event) => change({ [key]: event.target.value })} />
                </label>
              ))}
              <button type="button" className="btn" aria-label={`حذف فرمول ${number}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))}>حذف فرمول</button>
            </div>
            {formula.items.map((row, at) => {
              const line = `${number}-${faNumber(at + 1)}`;
              const part = (patch: Partial<Component>) => change({ items: replace(formula.items, at, patch) });
              const component = items.find((item) => item.id === row.goodsId);
              const own = component ? [component.unitId, ...component.stock.units.map((unit) => unit.unitId)] : [];
              return (
                <div key={at} className="flex flex-wrap items-center gap-2">
                  <LinkCombo label={`جزء ${line}`} required disabled={readOnly} value={row.goodsId}
                    items={items.filter((item) => item.id === row.goodsId || (item.kind !== 'service' && !taken.includes(item.id) && !blocked.has(item.id)))
                      .map((item) => ({ id: item.id, title: item.title, code: item.code, isActive: item.status === 'active' }))}
                    onChange={(chosen) => part({ goodsId: chosen, unitId: '' })} onNew={() => onOpen(null)} onEdit={onOpen} onReload={onReload} />
                  <input className="in narrow" dir="ltr" inputMode="decimal" maxLength={15} placeholder="مقدار" aria-label={`مقدار جزء ${line}`} readOnly={readOnly}
                    value={row.quantity} onChange={(event) => part({ quantity: event.target.value })} />
                  <LinkCombo label={`واحد جزء ${line}`} noClear disabled={readOnly || !component} items={units.filter((unit) => own.includes(unit.id))}
                    value={row.unitId || component?.unitId || ''} onChange={(unitId) => part({ unitId: unitId === component?.unitId ? '' : unitId })} />
                  <input className="in narrow" dir="ltr" inputMode="decimal" maxLength={7} placeholder="ضایعات ٪" aria-label={`درصد ضایعات جزء ${line}`} readOnly={readOnly}
                    value={row.waste} onChange={(event) => part({ waste: event.target.value })} />
                  <span className="muted">نیاز: {componentNeed(formula, row, need)}</span>
                  <button type="button" className="btn" aria-label={`حذف جزء ${line}`} disabled={readOnly} onClick={() => change({ items: formula.items.filter((_, i) => i !== at) })}>حذف</button>
                </div>
              );
            })}
            <div><button type="button" className="btn" disabled={readOnly} onClick={() => change({ items: [...formula.items, { goodsId: '', quantity: '', unitId: '', waste: '' }] })}>+ جزء</button></div>
          </section>
        );
      })}
      <div>
        <button type="button" className="btn" disabled={readOnly}
          onClick={() => onChange([...rows, { code: String(Math.max(0, ...rows.map((row) => Number(row.code)).filter(Number.isInteger)) + 1), title: '', base: '1', note: '', items: [] }])}>+ فرمول</button>
      </div>
      {usedIn.length > 0 ? (
        <div className="note">
          <strong>این کالا جزءِ:</strong>
          <ul className="flex flex-wrap gap-2">
            {usedIn.map((item) => <li key={item.id}><button type="button" className="btn" onClick={() => onOpen(item.id)}>{item.title}</button></li>)}
          </ul>
        </div>
      ) : null}
    </div>
  );
}
