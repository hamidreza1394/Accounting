import type { ReactNode } from 'react';
import { capacity, faNumber, kindLabel, sampleCode, type CodeKind, type CodingSettings } from '../model';
import { Icon } from './controls';
import { inventoryCopy } from '../copy';

type Segment = { key: string; title: string; code: string; kind: CodeKind; length: number; tone: string };

const sampleIndexes = [1, 3, 7, 2];

/** Page header: title, actions and a live preview of the item code built from the current settings. */
export function CodeBand({ settings, companyName, periodTitle, actions }: { settings: CodingSettings; companyName: string; periodTitle: string; actions: ReactNode }) {
  const segments: Segment[] = settings.layers.map((layer, i) => ({
    key: layer.key,
    title: layer.title.trim() || inventoryCopy.common.untitled,
    code: sampleCode(layer.length, layer.kind, sampleIndexes[i] ?? 1),
    kind: layer.kind,
    length: layer.length,
    tone: String(i % 3),
  }));
  if (settings.itemSerial.enabled) {
    segments.push({
      key: 'serial',
      title: inventoryCopy.band.serialTitle,
      code: sampleCode(settings.itemSerial.length, settings.itemSerial.kind),
      kind: settings.itemSerial.kind,
      length: settings.itemSerial.length,
      tone: 'serial',
    });
  }

  const itemCode = segments.map((segment) => segment.code).join(settings.separator);
  const suffix = settings.attributes
    .map((attribute) =>
      attribute.isTree && attribute.levels.length > 0
        ? attribute.levels.map((level) => sampleCode(level.length, level.kind)).join('')
        : sampleCode(attribute.length, attribute.kind),
    )
    .join('-');
  const stats = [
    { label: inventoryCopy.band.netLength, value: faNumber(segments.reduce((sum, segment) => sum + segment.length, 0)) },
    { label: inventoryCopy.band.displayLength, value: faNumber(itemCode.length) },
    { label: inventoryCopy.band.layers, value: faNumber(settings.layers.length) },
    {
      label: inventoryCopy.band.categoryCapacity,
      value: settings.itemSerial.enabled ? capacity(settings.itemSerial.length, settings.itemSerial.kind) : '—',
    },
  ];

  return (
    <header className="band">
      <div className="band-top">
        <span className="band-icon"><Icon name="box" size={27} /></span>
        <div>
          <h1>{inventoryCopy.band.title}</h1>
          <div className="band-path">{inventoryCopy.band.path(companyName, periodTitle)}</div>
        </div>
        <div className="band-actions">{actions}</div>
      </div>

      <section className="plate" aria-label={inventoryCopy.band.preview}>
        <div dir="ltr" className="ruler">
          {segments.map((segment) => (
            <div key={segment.key} className="cell" style={{ flex: `${Math.max(2, segment.code.length)} 1 0` }}>
              <div className="digits" data-d={segment.tone}>{segment.code}</div>
              <div className="dim" aria-hidden="true" />
              <div dir="rtl" className="cell-title">{segment.title}</div>
              <div dir="rtl" className="mini">{kindLabel[segment.kind]} · {faNumber(segment.length)}</div>
            </div>
          ))}
        </div>
        <div className="full-code">
          <b>{inventoryCopy.band.fullCode}</b>
          <div dir="ltr" className="code-parts">
            <bdi className="code-item">{itemCode}</bdi>
            {suffix ? (
              <>
                <span aria-hidden="true" className="code-slash">/</span>
                <bdi className="code-suffix">{suffix}</bdi>
              </>
            ) : null}
          </div>
          <div className="stats">
            {stats.map((stat) => (
              <span key={stat.label} className="chip">{stat.label} <b>{stat.value}</b></span>
            ))}
          </div>
        </div>
      </section>
    </header>
  );
}
