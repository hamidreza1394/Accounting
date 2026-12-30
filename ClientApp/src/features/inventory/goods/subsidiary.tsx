import { latinDigits } from '../storage/formModel';
import type { Subsidiary } from './api';

/** The item's subsidiary account. Emptying both fields removes it on save. */
export function SubsidiaryCard({ value, onChange, readOnly }: { value: Subsidiary | null; onChange: (next: Subsidiary) => void; readOnly: boolean }) {
  const current = value ?? { code: '', title: '' };
  return (
    <div className="fgrid">
      <label className="l" htmlFor="goods-subsidiary-code">کد تفصیلی</label>
      <input id="goods-subsidiary-code" className="in" dir="ltr" inputMode="numeric" maxLength={20} readOnly={readOnly} value={current.code}
        onChange={(event) => onChange({ ...current, code: latinDigits(event.target.value).replace(/\D/g, '') })} />
      <label className="l" htmlFor="goods-subsidiary-title">عنوان تفصیلی</label>
      <input id="goods-subsidiary-title" className="in" maxLength={200} readOnly={readOnly} value={current.title}
        onChange={(event) => onChange({ ...current, title: event.target.value })} />
    </div>
  );
}
