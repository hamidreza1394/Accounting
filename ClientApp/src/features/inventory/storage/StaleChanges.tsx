import { useState } from 'react';
import { Button } from '@/components/ui/button';

export type StaleField<T> = [key: keyof T & string, label: string, show?: (value: unknown) => string];

const plain = (value: unknown): string => {
  if (typeof value === 'boolean') return value ? 'بله' : 'خیر';
  if (Array.isArray(value)) return `${value.length.toLocaleString('fa-IR')} ردیف`;
  return value === null || value === undefined || value === '' ? '—' : String(value);
};

/** Rows carry a key made on the client, which says nothing about their content. */
const content = (value: unknown) => JSON.stringify(value, (name, part: unknown) => (name === 'key' ? undefined : part));

/**
 * After a save lost to another user's change: what differs between the form and the stored record, read without
 * touching what is typed. Loading the stored version stays a separate, explicit step.
 */
export function StaleChanges<T extends object>({ mine, load, fields }: { mine: T; load: () => Promise<T>; fields: readonly StaleField<T>[] }) {
  const [theirs, setTheirs] = useState<T | null>(null);
  const [state, setState] = useState<'closed' | 'loading' | 'failed'>('closed');

  const compare = () => {
    setState('loading');
    load().then(
      (next) => {
        setTheirs(next);
        setState('closed');
      },
      () => setState('failed'),
    );
  };

  const rows = theirs ? fields.filter(([key]) => content(mine[key]) !== content(theirs[key])) : [];
  return (
    <div className="stale">
      {!theirs ? (
        <Button type="button" variant="outline" disabled={state === 'loading'} onClick={compare}>
          دیدن تفاوت‌ها
        </Button>
      ) : null}
      {state === 'failed' ? <p role="alert">نسخهٔ ذخیره‌شده دریافت نشد؛ دوباره تلاش کنید.</p> : null}
      {theirs && rows.length === 0 ? <p role="status">در فیلدهای این فرم تفاوتی دیده نشد.</p> : null}
      {theirs && rows.length > 0 ? (
        <table aria-label="تفاوت با نسخهٔ ذخیره‌شده">
          <thead>
            <tr>
              <th>مورد</th>
              <th>مقدار شما (ذخیره‌نشده)</th>
              <th>مقدار ذخیره‌شده</th>
            </tr>
          </thead>
          <tbody>
            {rows.map(([key, label, show = plain]) => {
              const own = show(mine[key]);
              const stored = show(theirs[key]);
              return (
                <tr key={key}>
                  <th scope="row">{label}</th>
                  <td>{own}</td>
                  {/* Lists of the same length can still differ in their rows. */}
                  <td>{own === stored ? `${stored} (محتوا تغییر کرده)` : stored}</td>
                </tr>
              );
            })}
          </tbody>
        </table>
      ) : null}
    </div>
  );
}
