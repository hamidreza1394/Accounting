import { capacity, duplicated, faNumber, limits, newKey, sampleCode, type CodingSettings, type Layer } from '../model';
import { accent, addClass, inputClass, KindSegment, RemoveButton, Section, Stepper, Switch } from './controls';

export type SectionProps = {
  settings: CodingSettings;
  onChange: (next: CodingSettings) => void;
  /** No edit permission or a closed fiscal period. */
  readOnly: boolean;
  /** Items already exist: the code structure is frozen, titles stay editable. */
  locked: boolean;
};

const row = 'grid items-center gap-3 rounded-2xl border border-line border-s-8 bg-white p-3 xl:grid-cols-[2.75rem_minmax(12rem,1fr)_15.5rem_8.5rem_9rem_5rem_2.75rem]';
const badge = 'flex size-11 items-center justify-center rounded-xl font-extrabold text-white';

function AutoBadge({ automatic }: { automatic: boolean }) {
  return (
    <span className={'w-fit rounded-full px-3 py-0.5 text-xs font-bold ' + (automatic ? 'bg-success-soft text-success' : 'bg-cool text-sub')}>
      {automatic ? 'خودکار' : 'دستی'}
    </span>
  );
}

export function LayersSection({ settings, onChange, readOnly, locked }: SectionProps) {
  const frozen = readOnly || locked;
  const update = (key: string, patch: Partial<Layer>) =>
    onChange({ ...settings, layers: settings.layers.map((layer) => (layer.key === key ? { ...layer, ...patch } : layer)) });
  const serial = settings.itemSerial;
  const setSerial = (patch: Partial<typeof serial>) => onChange({ ...settings, itemSerial: { ...serial, ...patch } });
  const locations = [
    { field: 'warehouseCodeLength', title: 'طول کد انبار' },
    { field: 'storageCenterCodeLength', title: 'طول کد مرکز نگهداری کالا' },
  ] as const;

  return (
    <Section id="layers" title="لایه‌های کدینگ کالا" subtitle="گروه‌بندی کالا، از کلی به جزئی" count={`${faNumber(settings.layers.length)} از ${faNumber(limits.layers)} لایه`}>
      <div className="flex flex-wrap items-center gap-4 rounded-2xl border border-teal/30 bg-teal-soft/60 px-4 py-3">
        <Switch label="تعریف خودکار کد" checked={settings.autoCode} disabled={readOnly} onChange={(autoCode) => onChange({ ...settings, autoCode })} />
        <div className="flex-1">
          <b className="block">تعریف خودکار کد</b>
          <span className="text-sm text-sub">در لایه‌های «عددی»، سیستم کد بعدی را به اندازه طول همان لایه می‌دهد. کد «متنی» و «ترکیبی» را کاربر وارد می‌کند.</span>
        </div>
      </div>

      <ol className="flex flex-col gap-3" aria-label="لایه‌ها">
        {settings.layers.map((layer, i) => (
          <li key={layer.key} className={`${row} ${accent(i).edge}`}>
            <span className={`${badge} ${accent(i).badge}`} aria-hidden="true">{faNumber(i + 1)}</span>
            <input
              className={inputClass}
              aria-label={`عنوان لایه ${faNumber(i + 1)}`}
              aria-invalid={!layer.title.trim() || duplicated(settings.layers.map((item) => item.title), layer.title)}
              placeholder="عنوان لایه"
              maxLength={limits.title}
              readOnly={readOnly}
              value={layer.title}
              onChange={(event) => update(layer.key, { title: event.target.value })}
            />
            <KindSegment label={`نوع کد لایه ${faNumber(i + 1)}`} value={layer.kind} disabled={frozen} onChange={(kind) => update(layer.key, { kind })} />
            <Stepper label={`طول کد لایه ${faNumber(i + 1)}`} value={layer.length} min={1} max={limits.layerLength} disabled={frozen} onChange={(length) => update(layer.key, { length })} />
            <span className="text-sm text-sub">تا {capacity(layer.length, layer.kind)} کد</span>
            <AutoBadge automatic={settings.autoCode && layer.kind === 'numeric'} />
            <RemoveButton
              label={`حذف لایه ${faNumber(i + 1)}`}
              disabled={frozen || settings.layers.length < 2}
              onClick={() => onChange({ ...settings, layers: settings.layers.filter((item) => item.key !== layer.key) })}
            />
          </li>
        ))}
      </ol>
      <button
        type="button"
        className={addClass}
        disabled={frozen || settings.layers.length >= limits.layers}
        onClick={() => onChange({ ...settings, layers: [...settings.layers, { key: newKey(), id: null, title: '', kind: 'numeric', length: 2 }] })}
      >
        + افزودن لایه
      </button>

      <div className={`${row} border-s-warning bg-warning-soft`}>
        <Switch label="ردیف کالا در انتهای کد" checked={serial.enabled} disabled={frozen} onChange={(enabled) => setSerial({ enabled })} />
        <div>
          <b className="block">ردیف کالا (انتهای کد)</b>
          <span className="text-sm text-sub">کالاهای یک طبقه را از هم جدا می‌کند</span>
        </div>
        <KindSegment label="نوع کد ردیف کالا" value={serial.kind} disabled={frozen || !serial.enabled} onChange={(kind) => setSerial({ kind })} />
        <Stepper label="طول ردیف کالا" value={serial.length} min={limits.serialMin} max={limits.serialMax} disabled={frozen || !serial.enabled} onChange={(length) => setSerial({ length })} />
        <span className="text-sm text-sub">تا {capacity(serial.length, serial.kind)} کد</span>
        <AutoBadge automatic={settings.autoCode && serial.enabled && serial.kind === 'numeric'} />
      </div>

      <div className="grid gap-3 md:grid-cols-2">
        {locations.map(({ field, title }) => (
          <div key={field} className="flex flex-wrap items-center gap-3 rounded-2xl border border-line border-s-8 border-s-teal-deep bg-white p-3">
            <div className="flex-1">
              <b className="block">{title}</b>
              <span className="text-sm text-sub">
                عددی، نمونه <bdi dir="ltr" className="font-bold text-ink">{sampleCode(settings[field], 'numeric')}</bdi>
              </span>
            </div>
            <Stepper label={title} value={settings[field]} min={1} max={limits.locationLength} disabled={readOnly} onChange={(length) => onChange({ ...settings, [field]: length })} />
          </div>
        ))}
      </div>
    </Section>
  );
}
