import { JalaliDateField, dateToIso } from '@/components/ui/JalaliDateField';
import { combinations } from './variants';
import { combinationKey, saleStopped, type AttributeOption, type SaleStop, type Variants } from './api';

const reasons = ['مشکل کیفی', 'قطع تأمین', 'بازنگری قیمت', 'پایان عرضه'];
const off: SaleStop = { on: false, reason: '', until: '', combinations: [] };

/** Stops new sales of the item without touching its stock; apart from its status. */
export function SaleStopCard({ value, onChange, disabled, attributes, variants }: {
  value: SaleStop | null;
  onChange: (next: SaleStop) => void;
  disabled: boolean;
  attributes: readonly AttributeOption[];
  variants: Variants;
}) {
  const stop = value ?? off;
  const all = (combinations(attributes, variants).rows ?? []).map((row) => ({
    ids: row.map((entry) => entry.id), title: row.map((entry) => entry.title).join(' / '),
  }));
  const chosen = new Set(stop.combinations.map((ids) => combinationKey(ids)));
  const patch = (part: Partial<SaleStop>) => onChange({ ...stop, ...part });
  return (
    <section className="rounded-xl border border-line bg-white p-3" aria-label="توقف فروش">
      <label className="l font-bold">
        <input type="checkbox" role="switch" checked={stop.on} disabled={disabled}
          onChange={(event) => onChange(event.target.checked ? { ...stop, on: true } : off)} />
        فروش این کالا متوقف است
      </label>
      <p className="muted">انبار، خرید و گردش موجودی تغییری نمی‌کند؛ فقط فروش تازه بسته می‌شود.</p>
      {stop.on ? (
        <div className="flex flex-col gap-2">
          {stop.until && !saleStopped(stop, dateToIso(new Date())) ? <p className="text-danger">تاریخ پایان گذشته است؛ توقف دیگر اعمال نمی‌شود.</p> : null}
          <label className="l">دلیل توقف
            <input className="in" aria-required maxLength={80} readOnly={disabled} value={stop.reason} onChange={(event) => patch({ reason: event.target.value })} />
          </label>
          <div className="flex flex-wrap gap-2">
            {reasons.map((reason) => (
              <button key={reason} type="button" className="btn" aria-pressed={stop.reason === reason} disabled={disabled} onClick={() => patch({ reason })}>{reason}</button>
            ))}
          </div>
          <div className="flex max-w-sm flex-col gap-1">
            <span>تا تاریخ (خالی: تا رفع دستی)</span>
            <JalaliDateField value={stop.until} min={dateToIso(new Date())} disabled={disabled} onChange={(until) => patch({ until })} />
          </div>
          {all.length > 0 ? (
            <fieldset className="flex flex-wrap gap-2">
              <legend>دامنه (بدون انتخاب: کل کالا)</legend>
              {all.map((combo) => {
                const key = combinationKey(combo.ids);
                return (
                  <button key={key} type="button" className="btn" aria-pressed={chosen.has(key)} disabled={disabled}
                    onClick={() => patch({
                      combinations: chosen.has(key) ? stop.combinations.filter((ids) => combinationKey(ids) !== key) : [...stop.combinations, combo.ids],
                    })}>
                    {combo.title}
                  </button>
                );
              })}
            </fieldset>
          ) : null}
        </div>
      ) : null}
    </section>
  );
}
