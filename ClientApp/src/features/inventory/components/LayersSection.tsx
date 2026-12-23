import type { CSSProperties } from 'react';
import { capacity, duplicated, faNumber, limits, newKey, sampleCode, type CodingSettings, type Layer } from '../model';
import { accent, AutoBadge, Headings, KindSegment, RemoveButton, Section, Stepper, Switch } from './controls';

export type SectionProps = {
  settings: CodingSettings;
  onChange: (next: CodingSettings) => void;
  /** No permission for this save, or a closed fiscal period. */
  readOnly: boolean;
  /** Items already exist: the code structure is frozen, titles stay editable. */
  locked: boolean;
};

const locations = [
  { field: 'warehouseCodeLength', title: 'طول کد انبار', color: '2' },
  { field: 'storageCenterCodeLength', title: 'طول کد مرکز نگهداری کالا', color: '0' },
] as const;

export function LayersSection({ settings, onChange, readOnly, locked }: SectionProps) {
  const frozen = readOnly || locked;
  const update = (key: string, patch: Partial<Layer>) =>
    onChange({ ...settings, layers: settings.layers.map((layer) => (layer.key === key ? { ...layer, ...patch } : layer)) });
  const serial = settings.itemSerial;
  const setSerial = (patch: Partial<typeof serial>) => onChange({ ...settings, itemSerial: { ...serial, ...patch } });

  return (
    <Section id="layers" icon="layers" title="لایه‌های کدینگ کالا" subtitle="گروه‌بندی کالا، از کلی به جزئی" count={`${faNumber(settings.layers.length)} از ${faNumber(limits.layers)} لایه`}>
      <div className="auto-row">
        <Switch label="تعریف خودکار کد" checked={settings.autoCode} disabled={readOnly} onChange={(autoCode) => onChange({ ...settings, autoCode })} />
        <div>
          <b className="block">تعریف خودکار کد</b>
          <span className="sub">در لایه‌های «عددی»، سیستم کد بعدی را به اندازه طول همان لایه می‌دهد. کد «متنی» و «ترکیبی» را کاربر وارد می‌کند.</span>
        </div>
      </div>

      <Headings grid="layers" names={['لایه', 'عنوان', 'نوع کد', 'طول کد', 'ظرفیت', 'کددهی', 'حذف']} />
      <ol className="stack" aria-label="لایه‌ها">
        {settings.layers.map((layer, i) => (
          <li key={layer.key} className="row cols layers" data-c={accent(i)}>
            <span className="num" aria-hidden="true">{faNumber(i + 1)}</span>
            <div className="grow step-in" style={{ '--depth': i } as CSSProperties}>
              <input
                type="text"
                aria-label={`عنوان لایه ${faNumber(i + 1)}`}
                aria-invalid={!layer.title.trim() || duplicated(settings.layers.map((item) => item.title), layer.title)}
                placeholder="عنوان لایه"
                maxLength={limits.title}
                readOnly={readOnly}
                value={layer.title}
                onChange={(event) => update(layer.key, { title: event.target.value })}
              />
            </div>
            <div className="kind"><KindSegment label={`نوع کد لایه ${faNumber(i + 1)}`} value={layer.kind} disabled={frozen} onChange={(kind) => update(layer.key, { kind })} /></div>
            <Stepper label={`طول کد لایه ${faNumber(i + 1)}`} value={layer.length} min={1} max={limits.layerLength} disabled={frozen} onChange={(length) => update(layer.key, { length })} />
            <span className="sub">تا {capacity(layer.length, layer.kind)} کد</span>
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
        className="add"
        disabled={frozen || settings.layers.length >= limits.layers}
        onClick={() => onChange({ ...settings, layers: [...settings.layers, { key: newKey(), id: null, title: '', kind: 'numeric', length: 2 }] })}
      >
        + افزودن لایه
      </button>

      <div className="row serial cols layers">
        <Switch label="ردیف کالا در انتهای کد" checked={serial.enabled} disabled={frozen} onChange={(enabled) => setSerial({ enabled })} />
        <div className="grow">
          <b className="block">ردیف کالا (انتهای کد)</b>
          <span className="sub">کالاهای یک طبقه را از هم جدا می‌کند</span>
        </div>
        <div className="kind"><KindSegment label="نوع کد ردیف کالا" value={serial.kind} disabled={frozen || !serial.enabled} onChange={(kind) => setSerial({ kind })} /></div>
        <Stepper label="طول ردیف کالا" value={serial.length} min={limits.serialMin} max={limits.serialMax} disabled={frozen || !serial.enabled} onChange={(length) => setSerial({ length })} />
        <span className="sub">تا {capacity(serial.length, serial.kind)} کد</span>
        <AutoBadge automatic={settings.autoCode && serial.enabled && serial.kind === 'numeric'} />
      </div>

      <div className="sites">
        {locations.map(({ field, title, color }) => (
          <div key={field} className="row site" data-c={color}>
            <div>
              <b>{title}</b>
              <div className="sub">عددی، نمونه <bdi dir="ltr">{sampleCode(settings[field], 'numeric')}</bdi></div>
            </div>
            <Stepper label={title} value={settings[field]} min={1} max={limits.locationLength} disabled={readOnly} onChange={(length) => onChange({ ...settings, [field]: length })} />
          </div>
        ))}
      </div>
    </Section>
  );
}
