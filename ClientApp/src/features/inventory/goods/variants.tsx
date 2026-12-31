import { useState } from 'react';
import { faNumber } from '../model';
import { faCode } from '../taxid/text';
import { combinationStatuses, maxCombinations, type AttributeOption, type Combination, type Option, type Variants } from './api';
import { LinkCombo } from './LinkCombo';

const keyOf = (values: readonly string[]) => values.join('|');

/** Every way of picking one value of each attribute that has values; null when there are too many. */
export function combinations(attributes: readonly AttributeOption[], variants: Variants) {
  const axes = variants.attributes
    .filter((chosen) => chosen.values.length > 0)
    .map((chosen) => {
      const option = attributes.find((entry) => entry.id === chosen.attributeId);
      return {
        title: option?.title ?? '؟',
        values: chosen.values.map((id) => option?.values.find((value) => value.id === id) ?? { id, code: '', title: '؟' }),
      };
    });
  if (axes.reduce((total, axis) => total * axis.values.length, 1) > maxCombinations) return { axes, rows: null };
  const rows = axes.length === 0 ? [] : axes.reduce<(typeof axes)[number]['values'][]>(
    (list, axis) => list.flatMap((row) => axis.values.map((value) => [...row, value])), [[]]);
  return { axes, rows };
}

/** Keeps the chosen values in the order of the settings and drops the combinations that no longer exist. */
function choose(attributes: readonly AttributeOption[], variants: Variants, attributeId: string, values: string[] | null): Variants {
  const next = attributes.flatMap((option) => {
    const current = variants.attributes.find((entry) => entry.attributeId === option.id);
    if (option.id !== attributeId) return current ? [current] : [];
    return values === null ? [] : [{ attributeId, values: option.values.filter((value) => values.includes(value.id)).map((value) => value.id) }];
  });
  const axes = next.filter((entry) => entry.values.length > 0);
  return {
    attributes: next,
    combinations: variants.combinations.filter(
      (entry) => entry.values.length === axes.length && entry.values.every((value, index) => axes[index]!.values.includes(value))),
  };
}

export function VariantsSection({
  attributes, value, onChange, readOnly, code, separator, units, unitId, onOpenAttributes,
}: {
  attributes: readonly AttributeOption[];
  value: Variants;
  onChange: (next: Variants) => void;
  readOnly: boolean;
  /** Code of the item; empty before a group is chosen. */
  code: string;
  separator: string;
  units: readonly Option[];
  unitId: string;
  onOpenAttributes: () => void;
}) {
  const [showOff, setShowOff] = useState(false);
  const { axes, rows } = combinations(attributes, value);
  const chosen = attributes.filter((option) => value.attributes.some((entry) => entry.attributeId === option.id));
  const set = (attributeId: string, values: string[] | null) => onChange(choose(attributes, value, attributeId, values));

  const setCombination = (values: string[], patch: Partial<Combination>) => {
    const key = keyOf(values);
    const current = value.combinations.find((entry) => keyOf(entry.values) === key) ?? { values, status: 0, unitId: null };
    const next = { ...current, ...patch };
    if (next.unitId === unitId) next.unitId = null;
    const others = value.combinations.filter((entry) => keyOf(entry.values) !== key);
    onChange({ ...value, combinations: next.status === 0 && next.unitId === null ? others : [...others, next] });
  };

  if (attributes.length === 0) {
    return (
      <div className="empty">
        در تنظیمات کدینگ ویژگی‌ای تعریف نشده است.
        <button type="button" className="btn" onClick={onOpenAttributes}>فهرست ویژگی‌ها</button>
      </div>
    );
  }

  return (
    <div className="flex flex-col gap-3">
      <div className="flex flex-wrap items-center gap-2" role="group" aria-label="ویژگی‌های مرتبط با این کالا">
        {attributes.map((option) => {
          const on = chosen.includes(option);
          return (
            <button key={option.id} type="button" className="btn" aria-pressed={on} disabled={readOnly} onClick={() => set(option.id, on ? null : [])}>
              {on ? '✓' : '+'} {option.title}
            </button>
          );
        })}
        <div className="flex-1" />
        <button type="button" className="btn" onClick={onOpenAttributes}>فهرست ویژگی‌ها</button>
      </div>

      {chosen.length > 0 ? (
        <label className="check-line">
          <input type="checkbox" checked={showOff} onChange={(event) => setShowOff(event.target.checked)} />
          نمایش مقدارهای غیرفعال
        </label>
      ) : null}
      {chosen.map((option) => {
        const picked = value.attributes.find((entry) => entry.attributeId === option.id)!.values;
        const usable = option.values.filter((entry) => entry.isActive && !entry.isGroup).map((entry) => entry.id);
        // What the item already has stays listed and can be removed, whatever its state is now.
        const listed = option.values.filter((entry) => picked.includes(entry.id) || (!entry.isGroup && (entry.isActive || showOff)));
        return (
          <fieldset key={option.id} className="panel p-3">
            <legend className="px-1 font-semibold">{option.title} ({faNumber(picked.length)})</legend>
            <div className="mb-2 flex flex-wrap gap-2">
              <button type="button" className="btn" disabled={readOnly} onClick={() => set(option.id, [...new Set([...picked, ...usable])])}>انتخاب همه</button>
              <button type="button" className="btn" disabled={readOnly} onClick={() => set(option.id, [])}>هیچ‌کدام</button>
              <button type="button" className="btn" disabled={readOnly} onClick={() => set(option.id, [
                ...usable.filter((id) => !picked.includes(id)),
                ...picked.filter((id) => !usable.includes(id)),
              ])}>معکوس کردن</button>
            </div>
            <div className="flex flex-wrap gap-2">
              {listed.map((entry) => {
                const on = picked.includes(entry.id);
                return (
                  <label key={entry.id} className="btn check-line">
                    <input type="checkbox" checked={on} disabled={readOnly || (!on && !entry.isActive)}
                      onChange={() => set(option.id, on ? picked.filter((id) => id !== entry.id) : [...picked, entry.id])} />
                    <bdi dir="ltr">{faCode(entry.code)}</bdi> {entry.title}
                    {entry.isActive ? null : <span className="muted">(غیرفعال)</span>}
                  </label>
                );
              })}
              {listed.length === 0 ? <span className="muted">مقداری برای انتخاب نیست.</span> : null}
            </div>
          </fieldset>
        );
      })}

      {rows === null ? (
        <div role="alert" className="note">ترکیب‌ها بیش از {faNumber(maxCombinations)} می‌شود؛ مقدارهای کمتری انتخاب کنید.</div>
      ) : rows.length === 0 ? (
        chosen.length > 0 ? <div className="empty">با انتخاب مقدارها، ترکیب‌های کالا اینجا ساخته می‌شود.</div> : null
      ) : (
        <div>
          {/* No scrolling box around the table: it would cut off the open list of a combobox. */}
          {/* The roles keep the table for screen readers where the narrow layout turns it into cards. */}
          <table role="table" className="variants">
            <caption className="mb-2 text-start font-semibold">ترکیب‌های کالا ({faNumber(rows.length)})</caption>
            <thead role="rowgroup">
              <tr role="row">
                <th role="columnheader" scope="col">ردیف</th>
                {axes.map((axis, index) => <th role="columnheader" scope="col" key={index}>{axis.title}</th>)}
                <th role="columnheader" scope="col">کد ترکیب</th>
                <th role="columnheader" scope="col">واحد سنجش</th>
                <th role="columnheader" scope="col">وضعیت</th>
              </tr>
            </thead>
            <tbody role="rowgroup">
              {rows.map((row, index) => {
                const ids = row.map((entry) => entry.id);
                const current = value.combinations.find((entry) => keyOf(entry.values) === keyOf(ids));
                const name = row.map((entry) => entry.title).join(' / ');
                return (
                  <tr role="row" key={keyOf(ids)}>
                    <td role="cell" data-label="ردیف">{faNumber(index + 1)}</td>
                    {row.map((entry, axis) => <td role="cell" key={entry.id} data-label={axes[axis]!.title}>{entry.title}</td>)}
                    <td role="cell" data-label="کد ترکیب"><bdi dir="ltr">{faCode([code || '—', ...row.map((entry) => entry.code)].join(separator))}</bdi></td>
                    <td role="cell" data-label="واحد سنجش">
                      <LinkCombo label={`واحد سنجش ${name}`} items={units} value={current?.unitId ?? unitId} noClear disabled={readOnly}
                        onChange={(next) => setCombination(ids, { unitId: next })} />
                    </td>
                    <td role="cell" data-label="وضعیت">
                      <LinkCombo label={`وضعیت ${name}`} items={combinationStatuses} value={String(current?.status ?? 0)} noClear disabled={readOnly}
                        onChange={(next) => setCombination(ids, { status: Number(next) })} />
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      )}
    </div>
  );
}
