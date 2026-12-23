import type { CSSProperties } from 'react';
import { capacity, duplicated, faNumber, limits, newKey, sampleCode, type CodingSettings, type Layer } from '../model';
import { accent, AutoBadge, Headings, KindSegment, RemoveButton, Section, Stepper, Switch } from './controls';
import { inventoryCopy } from '../copy';

export type SectionProps = {
  settings: CodingSettings;
  onChange: (next: CodingSettings) => void;
  /** No permission for this save, or a closed fiscal period. */
  readOnly: boolean;
  /** Items already exist: the code structure is frozen, titles stay editable. */
  locked: boolean;
};

const locations = [
  { field: 'warehouseCodeLength', title: inventoryCopy.layers.warehouseLength, color: '2' },
  { field: 'storageCenterCodeLength', title: inventoryCopy.layers.storageCenterLength, color: '0' },
] as const;

export function LayersSection({ settings, onChange, readOnly, locked }: SectionProps) {
  const frozen = readOnly || locked;
  const update = (key: string, patch: Partial<Layer>) =>
    onChange({ ...settings, layers: settings.layers.map((layer) => (layer.key === key ? { ...layer, ...patch } : layer)) });
  const serial = settings.itemSerial;
  const setSerial = (patch: Partial<typeof serial>) => onChange({ ...settings, itemSerial: { ...serial, ...patch } });

  return (
    <Section id="layers" icon="layers" title={inventoryCopy.layers.title} subtitle={inventoryCopy.layers.subtitle} count={inventoryCopy.layers.count(faNumber(settings.layers.length), faNumber(limits.layers))}>
      <div className="auto-row">
        <Switch label={inventoryCopy.layers.autoCode} checked={settings.autoCode} disabled={readOnly} onChange={(autoCode) => onChange({ ...settings, autoCode })} />
        <div>
          <b className="block">{inventoryCopy.layers.autoCode}</b>
          <span className="sub">{inventoryCopy.layers.autoCodeHint}</span>
        </div>
      </div>

      <Headings grid="layers" names={inventoryCopy.layers.headings} />
      <ol className="stack" aria-label={inventoryCopy.layers.list}>
        {settings.layers.map((layer, i) => (
          <li key={layer.key} className="row cols layers" data-c={accent(i)}>
            <span className="num" aria-hidden="true">{faNumber(i + 1)}</span>
            <div className="grow step-in" style={{ '--depth': i } as CSSProperties}>
              <input
                type="text"
                aria-label={inventoryCopy.layers.titleLabel(faNumber(i + 1))}
                aria-invalid={!layer.title.trim() || duplicated(settings.layers.map((item) => item.title), layer.title)}
                placeholder={inventoryCopy.layers.titlePlaceholder}
                maxLength={limits.title}
                readOnly={readOnly}
                value={layer.title}
                onChange={(event) => update(layer.key, { title: event.target.value })}
              />
            </div>
            <div className="kind"><KindSegment label={inventoryCopy.layers.kindLabel(faNumber(i + 1))} value={layer.kind} disabled={frozen} onChange={(kind) => update(layer.key, { kind })} /></div>
            <Stepper label={inventoryCopy.layers.lengthLabel(faNumber(i + 1))} value={layer.length} min={1} max={limits.layerLength} disabled={frozen} onChange={(length) => update(layer.key, { length })} />
            <span className="sub">{inventoryCopy.common.codesUpTo(capacity(layer.length, layer.kind))}</span>
            <AutoBadge automatic={settings.autoCode && layer.kind === 'numeric'} />
            <RemoveButton
              label={inventoryCopy.layers.removeLabel(faNumber(i + 1))}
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
        {inventoryCopy.layers.add}
      </button>

      <div className="row serial cols layers">
        <Switch label={inventoryCopy.layers.serialSwitch} checked={serial.enabled} disabled={frozen} onChange={(enabled) => setSerial({ enabled })} />
        <div className="grow">
          <b className="block">{inventoryCopy.layers.serialTitle}</b>
          <span className="sub">{inventoryCopy.layers.serialHint}</span>
        </div>
        <div className="kind"><KindSegment label={inventoryCopy.layers.serialKind} value={serial.kind} disabled={frozen || !serial.enabled} onChange={(kind) => setSerial({ kind })} /></div>
        <Stepper label={inventoryCopy.layers.serialLength} value={serial.length} min={limits.serialMin} max={limits.serialMax} disabled={frozen || !serial.enabled} onChange={(length) => setSerial({ length })} />
        <span className="sub">{inventoryCopy.common.codesUpTo(capacity(serial.length, serial.kind))}</span>
        <AutoBadge automatic={settings.autoCode && serial.enabled && serial.kind === 'numeric'} />
      </div>

      <div className="sites">
        {locations.map(({ field, title, color }) => (
          <div key={field} className="row site" data-c={color}>
            <div>
              <b>{title}</b>
              <div className="sub">{inventoryCopy.layers.numericSample} <bdi dir="ltr">{sampleCode(settings[field], 'numeric')}</bdi></div>
            </div>
            <Stepper label={title} value={settings[field]} min={1} max={limits.locationLength} disabled={readOnly} onChange={(length) => onChange({ ...settings, [field]: length })} />
          </div>
        ))}
      </div>
    </Section>
  );
}
