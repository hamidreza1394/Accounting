import { duplicated, faNumber, levelSum, limits, newKey, type Attribute } from '../model';
import { accent, addClass, inputClass, KindSegment, RemoveButton, Section, Stepper, Switch } from './controls';
import type { SectionProps } from './LayersSection';

const row = 'grid items-center gap-3 rounded-2xl border border-line border-s-8 bg-white p-3 xl:grid-cols-[2.75rem_minmax(11rem,1fr)_15.5rem_8.5rem_3.5rem_minmax(12rem,1.4fr)_2.75rem]';

export function AttributesSection({ settings, onChange, readOnly, lockedIds, onOpen }: Omit<SectionProps, 'locked'> & { lockedIds: string[]; onOpen: (key: string) => void }) {
  const update = (key: string, patch: Partial<Attribute>) =>
    onChange({ ...settings, attributes: settings.attributes.map((item) => (item.key === key ? { ...item, ...patch } : item)) });

  return (
    <Section id="attrs" title="ساختار ویژگی‌های کالا" subtitle="مانند رنگ، رم و حافظه" count={`${faNumber(settings.attributes.length)} از ${faNumber(limits.attributes)} ویژگی`}>
      {settings.attributes.length === 0 ? <p className="text-sm text-sub">هنوز ویژگی‌ای تعریف نشده است.</p> : null}
      <ol className="flex flex-col gap-3" aria-label="ویژگی‌ها">
        {settings.attributes.map((attribute, i) => {
          const number = faNumber(i + 1);
          // Each attribute is frozen on its own, once an item variant uses it.
          const frozen = readOnly || (attribute.id !== null && lockedIds.includes(attribute.id));
          const items = attribute.isTree ? attribute.levels : attribute.values;
          const minLength = attribute.isTree ? Math.max(1, levelSum(attribute.levels)) : 1;
          return (
            <li key={attribute.key} className={`${row} ${accent(i).edge}`}>
              <span className={`flex size-11 items-center justify-center rounded-xl font-extrabold text-white ${accent(i).badge}`} aria-hidden="true">{number}</span>
              <input
                className={inputClass}
                aria-label={`نام ویژگی ${number}`}
                aria-invalid={!attribute.title.trim() || duplicated(settings.attributes.map((item) => item.title), attribute.title)}
                placeholder="نام ویژگی"
                maxLength={limits.title}
                readOnly={readOnly}
                value={attribute.title}
                onChange={(event) => update(attribute.key, { title: event.target.value })}
              />
              {attribute.isTree ? (
                <span className="text-sm text-sub">در هر لایه درخت تعیین می‌شود</span>
              ) : (
                <KindSegment label={`نوع کد ویژگی ${number}`} value={attribute.kind} disabled={frozen} onChange={(kind) => update(attribute.key, { kind })} />
              )}
              <Stepper label={`طول کد ویژگی ${number}`} value={attribute.length} min={minLength} max={limits.attributeLength} disabled={frozen} onChange={(length) => update(attribute.key, { length })} />
              <Switch
                label={`ساختار درختی ویژگی ${number}`}
                checked={attribute.isTree}
                disabled={frozen}
                onChange={(isTree) =>
                  update(attribute.key, { isTree, length: isTree ? Math.max(attribute.length, levelSum(attribute.levels)) : attribute.length })
                }
              />
              <div className="flex flex-wrap items-center gap-1.5">
                <button
                  type="button"
                  onClick={() => onOpen(attribute.key)}
                  className={
                    'h-10 rounded-xl border border-teal-deep px-4 text-sm font-extrabold outline-none focus-visible:ring-3 focus-visible:ring-teal-deep ' +
                    (attribute.isTree ? 'bg-teal-deep text-white' : 'bg-white text-teal-deep hover:bg-teal-soft')
                  }
                >
                  {attribute.isTree ? (items.length ? 'ساختار درختی' : 'تعیین ساختار') : `مقادیر (${faNumber(items.length)})`}
                </button>
                {items.slice(0, 4).map((item, index) => (
                  <span key={item.key} className="flex items-center gap-1.5">
                    {attribute.isTree && index > 0 ? <span aria-hidden="true" className="text-faint">‹</span> : null}
                    <span className="rounded-lg border border-line bg-wash-top px-2 text-xs">{item.title || 'بدون عنوان'}</span>
                  </span>
                ))}
                {items.length > 4 ? <span className="text-xs text-sub">+{faNumber(items.length - 4)}</span> : null}
              </div>
              <RemoveButton
                label={`حذف ویژگی ${number}`}
                disabled={frozen}
                onClick={() => onChange({ ...settings, attributes: settings.attributes.filter((item) => item.key !== attribute.key) })}
              />
            </li>
          );
        })}
      </ol>
      <button
        type="button"
        className={addClass}
        disabled={readOnly || settings.attributes.length >= limits.attributes}
        onClick={() =>
          onChange({
            ...settings,
            attributes: [...settings.attributes, { key: newKey(), id: null, title: '', kind: 'numeric', length: 2, isTree: false, values: [], levels: [] }],
          })
        }
      >
        + افزودن ویژگی
      </button>
    </Section>
  );
}
