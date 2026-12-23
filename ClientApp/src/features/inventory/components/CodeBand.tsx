import type { ReactNode } from 'react';
import { capacity, faNumber, kindLabel, sampleCode, type CodeKind, type CodingSettings } from '../model';
import { accent } from './controls';

type Segment = { key: string; title: string; code: string; kind: CodeKind; length: number; digits: string };

const sampleIndexes = [1, 3, 7, 2];

/** Page header: title, actions and a live preview of the item code built from the current settings. */
export function CodeBand({ settings, periodTitle, actions }: { settings: CodingSettings; periodTitle: string; actions: ReactNode }) {
  const segments: Segment[] = settings.layers.map((layer, i) => ({
    key: layer.key,
    title: layer.title.trim() || 'بدون عنوان',
    code: sampleCode(layer.length, layer.kind, sampleIndexes[i] ?? 1),
    kind: layer.kind,
    length: layer.length,
    digits: accent(i).digits,
  }));
  if (settings.itemSerial.enabled) {
    segments.push({
      key: 'serial',
      title: 'ردیف کالا',
      code: sampleCode(settings.itemSerial.length, settings.itemSerial.kind),
      kind: settings.itemSerial.kind,
      length: settings.itemSerial.length,
      digits: 'text-warning border-t-warning',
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
    { label: 'طول خالص', value: faNumber(segments.reduce((sum, segment) => sum + segment.length, 0)) },
    { label: 'طول نمایشی', value: faNumber(itemCode.length) },
    { label: 'لایه', value: faNumber(settings.layers.length) },
    {
      label: 'ظرفیت هر طبقه',
      value: settings.itemSerial.enabled ? capacity(settings.itemSerial.length, settings.itemSerial.kind) : '—',
    },
  ];

  return (
    <header className="flex flex-col gap-4 rounded-3xl bg-linear-to-l from-night via-navy to-teal-deep p-5 text-white shadow-lg">
      <div className="flex flex-wrap items-center gap-3">
        <div>
          <h1 className="text-2xl font-extrabold">ساختار کدینگ کالا و ویژگی</h1>
          <p className="text-xs text-on-navy">انبار ‹ تنظیمات ‹ تنظیمات انبار، کالا و ویژگی — دوره مالی {periodTitle}</p>
        </div>
        <div className="ms-auto flex flex-wrap gap-2">{actions}</div>
      </div>

      <section aria-label="پیش‌نمایش زنده کد کالا" className="rounded-2xl bg-white p-4 text-title">
        <div dir="ltr" className="flex items-start gap-1.5 overflow-x-auto pb-1">
          {segments.map((segment) => (
            <div key={segment.key} className="min-w-24 flex-1 text-center">
              <div className={`whitespace-nowrap rounded-xl border border-line border-t-4 bg-wash-top px-2 text-3xl font-extrabold leading-[3.6rem] tracking-widest ${segment.digits}`}>
                {segment.code}
              </div>
              <div aria-hidden="true" className="mx-2 mt-1.5 h-2 rounded-b-md border-2 border-t-0 border-line" />
              <div dir="rtl" className="text-sm font-extrabold">{segment.title}</div>
              <div dir="rtl" className="text-xs text-sub">
                {kindLabel[segment.kind]}، {faNumber(segment.length)} رقم
              </div>
            </div>
          ))}
        </div>
        <div className="mt-3 flex flex-wrap items-center gap-3 border-t border-line pt-3">
          <b className="text-sm">کد کامل همراه ویژگی‌ها</b>
          <div dir="ltr" className="flex flex-wrap items-center gap-1.5 font-extrabold tracking-wide">
            <bdi className="rounded-lg bg-navy px-3 py-0.5 text-white">{itemCode}</bdi>
            {suffix ? (
              <>
                <span aria-hidden="true" className="text-faint">/</span>
                <bdi className="rounded-lg border border-teal/30 bg-teal-soft px-3 py-0.5 text-teal-deep">{suffix}</bdi>
              </>
            ) : null}
          </div>
          <ul className="ms-auto flex flex-wrap gap-2">
            {stats.map((stat) => (
              <li key={stat.label} className="rounded-full border border-line px-3 text-xs">
                {stat.label} <b className="text-teal-deep">{stat.value}</b>
              </li>
            ))}
          </ul>
        </div>
      </section>
    </header>
  );
}
