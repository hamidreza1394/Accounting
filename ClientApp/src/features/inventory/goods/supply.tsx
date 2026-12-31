import { faNumber } from '../model';
import { combinationKey, reorderNumbers, reorderTexts, type Goods, type GoodsNote, type Option, type Reorder, type Substitute } from './api';
import { LinkCombo } from './LinkCombo';

const replace = <Row,>(rows: readonly Row[], index: number, patch: Partial<Row>) =>
  rows.map((row, at) => (at === index ? { ...row, ...patch } : row));

/** The items that may replace this one, and the items that name this one as their replacement. */
export function Substitutes({ rows, onChange, readOnly, items, goodsId, onOpen, onReload, combos = [] }: {
  /** The attribute combinations of this item; a substitute can be for one of them. */
  combos?: readonly { ids: string[]; title: string }[];
  rows: readonly Substitute[];
  onChange: (next: Substitute[]) => void;
  readOnly: boolean;
  items: readonly Goods[];
  goodsId: string | null;
  onOpen: (id: string | null) => void;
  onReload: () => void;
}) {
  const usedBy = items.filter((item) => item.id !== goodsId && item.stock.substitutes.some((row) => row.goodsId === goodsId));
  return (
    <div className="flex flex-col gap-2">
      {rows.length === 0 ? <div className="empty">کالای جایگزینی ثبت نشده است.</div> : null}
      {rows.map((row, index) => {
        const number = faNumber(index + 1);
        const scope = combinationKey(row.combination ?? null);
        // One item once per combination.
        const taken = rows.filter((entry) => combinationKey(entry.combination ?? null) === scope).map((entry) => entry.goodsId);
        return (
          <div key={index} className="flex flex-wrap items-center gap-2">
            {combos.length > 0 ? (
              <LinkCombo label={`ترکیب جایگزین ${number}`} disabled={readOnly} value={scope}
                items={combos.map((combo) => ({ id: combinationKey(combo.ids), title: combo.title }))}
                onChange={(key) => onChange(replace(rows, index, { combination: combos.find((combo) => combinationKey(combo.ids) === key)?.ids ?? null }))} />
            ) : null}
            <label className="l">اولویت
              <input className="in narrow" dir="ltr" inputMode="numeric" maxLength={3} aria-label={`اولویت جایگزین ${number}`} readOnly={readOnly}
                value={row.priority} onChange={(event) => onChange(replace(rows, index, { priority: event.target.value }))} />
            </label>
            <LinkCombo label={`کالای جایگزین ${number}`} required disabled={readOnly} value={row.goodsId}
              items={items.filter((item) => item.id !== goodsId && (item.id === row.goodsId || !taken.includes(item.id)))
                .map((item) => ({ id: item.id, title: item.title, code: item.code, isActive: item.status === 'active' }))}
              onChange={(chosen) => onChange(replace(rows, index, { goodsId: chosen }))} onNew={() => onOpen(null)} onEdit={onOpen} onReload={onReload} />
            <label className="l">نسبت مقداری
              <input className="in narrow" dir="ltr" inputMode="decimal" maxLength={15} aria-label={`نسبت مقداری ${number}`} readOnly={readOnly}
                value={row.ratio} onChange={(event) => onChange(replace(rows, index, { ratio: event.target.value }))} />
            </label>
            <label className="check-line">
              <input type="checkbox" aria-label={`رابطهٔ عکس ردیف ${faNumber(index + 1)}`} checked={row.reverse} disabled={readOnly} onChange={(event) => onChange(replace(rows, index, { reverse: event.target.checked }))} />
              رابطهٔ عکس
            </label>
            <button type="button" className="btn" aria-label={`حذف جایگزین ${number}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))}>حذف</button>
          </div>
        );
      })}
      <div>
        <button type="button" className="btn" disabled={readOnly}
          onClick={() => onChange([...rows, { goodsId: '', priority: String(rows.length + 1), ratio: '1', reverse: false }])}>+ کالای جایگزین</button>
      </div>
      {usedBy.length > 0 ? (
        <div className="note">
          <strong>این کالا جایگزینِ:</strong>
          <ul className="flex flex-wrap gap-2">
            {usedBy.map((item) => <li key={item.id}><button type="button" className="btn" onClick={() => onOpen(item.id)}>{item.title}</button></li>)}
          </ul>
        </div>
      ) : null}
    </div>
  );
}

const emptyReorder: Reorder = {
  centerId: '', safety: '', minimum: '', maximum: '', point: '', economicQuantity: '', orderable: '', leadDays: '', monthlyUse: '',
  planCode: '', peakFrom: '', peakTo: '', previousCode: '', note: '',
};

export function Reorders({ rows, onChange, readOnly, centers, onReload }: {
  rows: readonly Reorder[];
  onChange: (next: Reorder[]) => void;
  readOnly: boolean;
  centers: readonly Option[];
  onReload: () => void;
}) {
  const taken = rows.map((row) => row.centerId);
  return (
    <section className="flex flex-col gap-2" aria-label="اطلاعات سفارش‌گذاری">
      <strong>اطلاعات سفارش‌گذاری</strong>
      {rows.length === 0 ? <div className="empty">برای هیچ مرکز نگهداری اطلاعات سفارش ثبت نشده است.</div> : null}
      {rows.map((row, index) => {
        const number = faNumber(index + 1);
        return (
          <div key={index} className="panel flex flex-col gap-2 p-3">
            <div className="flex flex-wrap items-center gap-2">
              <LinkCombo label={`مرکز نگهداری سفارش ${number}`} required disabled={readOnly} value={row.centerId}
                items={centers.filter((center) => center.id === row.centerId || !taken.includes(center.id))}
                onChange={(centerId) => onChange(replace(rows, index, { centerId }))} onReload={onReload} />
              <button type="button" className="btn" aria-label={`حذف سفارش ${number}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))}>حذف</button>
            </div>
            <div className="fgrid">
              {[...reorderNumbers, ...reorderTexts].map(([key, label]) => {
                const numeric = reorderNumbers.some(([name]) => name === key);
                return (
                  <label key={key} className="l">{label}
                    <input className="in" dir={numeric ? 'ltr' : undefined} inputMode={numeric ? 'decimal' : undefined} maxLength={key === 'note' ? 500 : 40}
                      aria-label={`${label} ${number}`} readOnly={readOnly} value={row[key]} onChange={(event) => onChange(replace(rows, index, { [key]: event.target.value }))} />
                  </label>
                );
              })}
            </div>
          </div>
        );
      })}
      <div><button type="button" className="btn" disabled={readOnly} onClick={() => onChange([...rows, { ...emptyReorder }])}>+ مرکز نگهداری</button></div>
    </section>
  );
}

export function Notes({ rows, onChange, readOnly }: { rows: readonly GoodsNote[]; onChange: (next: GoodsNote[]) => void; readOnly: boolean }) {
  // Pinned notes come first; the stored order stays as written.
  const ordered = rows.map((row, index) => [row, index] as const).sort(([a], [b]) => Number(b.pinned) - Number(a.pinned));
  return (
    <div className="flex flex-col gap-2">
      {rows.length === 0 ? <div className="empty">یادداشتی ثبت نشده است.</div> : null}
      {ordered.map(([row, index]) => {
        const number = faNumber(index + 1);
        return (
          <div key={index} className="flex flex-wrap items-center gap-2">
            <input className="in" maxLength={100} placeholder="عنوان" aria-label={`عنوان یادداشت ${number}`} readOnly={readOnly} value={row.title}
              onChange={(event) => onChange(replace(rows, index, { title: event.target.value }))} />
            <textarea className="in min-w-[16rem] flex-1" rows={2} maxLength={2000} placeholder="متن یادداشت" aria-label={`متن یادداشت ${number}`} readOnly={readOnly}
              value={row.text} onChange={(event) => onChange(replace(rows, index, { text: event.target.value }))} />
            <label className="check-line">
              <input type="checkbox" aria-label={`سنجاق یادداشت ${faNumber(index + 1)}`} checked={row.pinned} disabled={readOnly} onChange={(event) => onChange(replace(rows, index, { pinned: event.target.checked }))} />
              سنجاق
            </label>
            <button type="button" className="btn" aria-label={`حذف یادداشت ${number}`} disabled={readOnly} onClick={() => onChange(rows.filter((_, at) => at !== index))}>حذف</button>
          </div>
        );
      })}
      <div><button type="button" className="btn" disabled={readOnly} onClick={() => onChange([...rows, { title: '', text: '', pinned: false }])}>+ یادداشت</button></div>
    </div>
  );
}
