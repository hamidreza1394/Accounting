import { useState } from 'react';
import { formatPersianDate } from '@/lib/date';
import { faNumber } from '../model';
import { taxKinds } from '../taxid/api';
import { combinations } from './variants';
import { combinationKey, type AttributeOption, type CombinationTaxes, type Option, type TaxDetail, type Variants } from './api';
import { LinkCombo } from './LinkCombo';

const date = (iso: string) => (iso ? formatPersianDate(iso) : '—');

/** The VAT and validity of the item's identifier. */
export function TaxSummary({ taxId, taxIds, details }: { taxId: string; taxIds: readonly Option[]; details: readonly TaxDetail[] }) {
  const detail = details.find((entry) => entry.id === taxId);
  const facts = [
    ['ضریب ارزش افزوده', detail ? `${faNumber(detail.vatRate)}٪` : '—'],
    ['نوع', detail ? (taxKinds[detail.kind]?.[1] ?? '—') : 'نوع نامشخص'],
    ['شناسه مالیاتی کالا', taxIds.find((entry) => entry.id === taxId)?.title ?? 'هنوز شناسه‌ای انتخاب نشده است.'],
    ['تاریخ اجرا', date(detail?.effectiveOn ?? '')],
    ['تاریخ انقضا', date(detail?.expiresOn ?? '')],
  ];
  return (
    <dl className="flex flex-wrap gap-x-8 gap-y-2 rounded-xl border border-line bg-white p-3" aria-label="خلاصهٔ مالیاتی">
      {facts.map(([label, value]) => (
        <div key={label}>
          <dt className="muted">{label}</dt>
          <dd className="m-0 font-bold">{value}</dd>
        </div>
      ))}
    </dl>
  );
}

const sources = [['all', 'همه'], ['own', 'مخصوص ترکیب'], ['item', 'از کالا'], ['none', 'بدون شناسه']] as const;

/** A tax identifier of its own for each combination that needs one. */
export function CombinationTaxIds({ value, onChange, readOnly, taxId, taxIds, details, attributes, variants, onReload }: {
  value: CombinationTaxes | null;
  onChange: (next: CombinationTaxes) => void;
  readOnly: boolean;
  taxId: string;
  taxIds: readonly Option[];
  details: readonly TaxDetail[];
  attributes: readonly AttributeOption[];
  variants: Variants;
  onReload: () => void;
}) {
  const current = value ?? { enabled: false, rows: [] };
  const [query, setQuery] = useState('');
  const [source, setSource] = useState<(typeof sources)[number][0]>('all');
  const own = new Map(current.rows.map((row) => [combinationKey(row.combination), row.taxId]));
  const all = (combinations(attributes, variants).rows ?? []).map((row) => {
    const ids = row.map((entry) => entry.id);
    const key = combinationKey(ids);
    const mine = own.get(key) ?? '';
    return { ids, key, title: row.map((entry) => entry.title).join(' / '), mine, from: mine ? 'own' : taxId ? 'item' : 'none' };
  });
  if (all.length === 0) return null;
  const set = (key: string, ids: string[], next: string) => {
    const rest = current.rows.filter((row) => combinationKey(row.combination) !== key);
    onChange({ ...current, rows: next ? [...rest, { combination: ids, taxId: next }] : rest });
  };
  return (
    <div className="flex flex-col gap-2">
      <label className="l font-bold">
        <input type="checkbox" role="switch" checked={current.enabled} disabled={readOnly} onChange={(event) => onChange({ ...current, enabled: event.target.checked })} />
        شناسه مالیاتی جدا برای هر ترکیب ویژگی
      </label>
      <p className="muted">{current.enabled ? 'ترکیبی که شناسه ندارد از شناسهٔ کالا استفاده می‌کند.' : 'خاموش است: همین شناسه برای همهٔ ترکیب‌هاست.'}</p>
      {current.enabled ? (
        <>
          <div className="flex flex-wrap items-center gap-2">
            <input className="in max-w-60" aria-label="جستجوی ترکیب مالیاتی" placeholder="جستجوی ترکیب…" value={query} onChange={(event) => setQuery(event.target.value)} />
            {sources.map(([key, label]) => (
              <button key={key} type="button" className="btn" aria-pressed={source === key} onClick={() => setSource(key)}>
                {label} ({faNumber(all.filter((combo) => key === 'all' || combo.from === key).length)})
              </button>
            ))}
          </div>
          {all.filter((combo) => (source === 'all' || combo.from === source) && combo.title.includes(query.trim())).map((combo) => {
            const effective = details.find((entry) => entry.id === (combo.mine || taxId));
            return (
              <div key={combo.key} className="flex flex-wrap items-center gap-3 rounded-lg border border-line p-2">
                <b className="min-w-40">{combo.title}</b>
                <div className="min-w-60 flex-1">
                  <LinkCombo label={`شناسه مالیاتی ${combo.title}`} items={taxIds} value={combo.mine} disabled={readOnly}
                    onChange={(next) => set(combo.key, combo.ids, next)} onReload={onReload} />
                </div>
                <span>{effective ? `${faNumber(effective.vatRate)}٪` : '—'}</span>
                <span className="muted">{sources.find(([key]) => key === combo.from)?.[1]}</span>
              </div>
            );
          })}
        </>
      ) : null}
    </div>
  );
}
