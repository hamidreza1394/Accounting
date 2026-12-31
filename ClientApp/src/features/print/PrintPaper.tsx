import { type CSSProperties, type KeyboardEvent, type PointerEvent } from 'react';
import { code128, qrCode } from '../inventory/storage/codes';
import { fa } from '../inventory/storage/formModel';
import {
  elementTypes,
  isHeadingLine,
  pageSize,
  placed,
  type CardData,
  type PrintProfile,
  type PrintCells,
  type PrintDoc,
  type PrintElement,
  type PrintLine,
} from './printModel';

export type { CardData };
export type PaperContext = { company: string; period: string; user: string; date: string; logo: string };

export type ElementEvents = {
  selected: number | null;
  onSelect: (id: number | null) => void;
  onDown: (event: PointerEvent<HTMLDivElement>, element: PrintElement) => void;
  onMove: (event: PointerEvent<HTMLDivElement>, element: PrintElement) => void;
  onUp: () => void;
  onKey: (event: KeyboardEvent<HTMLDivElement>, element: PrintElement) => void;
};

function Qr({ text }: { text: string }) {
  const grid = qrCode(text);
  if (!grid) return <div className="holder">متن QR طولانی است</div>;
  const size = grid.length + 4;
  return (
    <svg viewBox={`-2 -2 ${size} ${size}`} className="code" role="img" aria-label={`کد QR: ${text}`} shapeRendering="crispEdges">
      <rect x={-2} y={-2} width={size} height={size} fill="#fff" />
      <path fill="#000" d={grid.map((row, y) => row.map((dark, x) => (dark ? `M${x} ${y}h1v1h-1z` : '')).join('')).join('')} />
    </svg>
  );
}

function Barcode({ text }: { text: string }) {
  const widths = code128(text);
  if (!widths) return <div className="holder">بارکد فقط حروف و رقم لاتین می‌پذیرد</div>;
  const total = widths.reduce((a, b) => a + b, 0) + 20;
  let x = 10;
  const path = widths
    .map((width, index) => {
      const bar = index % 2 === 0 ? `M${x} 0h${width}v1h-${width}z` : '';
      x += width;
      return bar;
    })
    .join('');
  return (
    <figure className="barcode">
      <svg viewBox={`0 0 ${total} 1`} preserveAspectRatio="none" role="img" aria-label={`بارکد: ${text}`} shapeRendering="crispEdges">
        <rect width={total} height={1} fill="#fff" />
        <path fill="#000" d={path} />
      </svg>
      <figcaption dir="ltr">{text}</figcaption>
    </figure>
  );
}

export function fieldText(element: PrintElement, context: PaperContext, count: number): string {
  if (element.field === 'company') return context.company;
  if (element.field === 'date') return context.date;
  if (element.field === 'user') return context.user;
  if (element.field === 'period') return context.period;
  return `${fa(count)} مورد`;
}

export const elementName = (element: PrintElement) => `${elementTypes[element.type].glyph}  ${element.text || elementTypes[element.type].label}`;

function position(element: PrintElement, doc: PrintDoc): CSSProperties {
  const at = placed(element, doc);
  return { left: at.x, top: at.y, width: at.w };
}

export function PrintPaper({
  profile,
  doc,
  context,
  lines,
  records,
  page,
  pages,
  card,
  events,
}: {
  profile: PrintProfile;
  doc: PrintDoc;
  context: PaperContext;
  lines: PrintLine[];
  records: PrintCells[];
  page: number;
  pages: number;
  card: CardData | null;
  events?: ElementEvents;
}) {
  const { width, height } = pageSize(doc);
  const list = doc.kind === 'list';
  const columns = [
    ...(doc.rowNo ? [{ id: 'row' as const, label: 'ردیف', w: 0.8 }] : []),
    ...doc.cols.filter((c) => c.on).map((c) => ({ id: c.id, label: profile.columns[c.id] ?? '', w: c.w })),
  ];
  const statusShown = doc.cols.some((c) => c.id === 'status' && c.on);
  const accent = { '--accent': doc.accent } as CSSProperties;
  const style: CSSProperties = {
    ...accent,
    width,
    // A card with long notes continues on the next sheet instead of being cut off.
    ...(list ? { height } : { minHeight: height }),
    padding: Math.round(doc.margin * 2.83),
    fontSize: doc.font,
  };
  const pageText = `صفحهٔ ${fa(page)} از ${fa(pages)}`;
  const last = page === pages;
  const sign = (record: PrintCells, id: string) => {
    if (!doc.mark || record.statusId === 'active') return '';
    if (id !== 'status' && !(id === 'name' && !statusShown)) return '';
    return record.statusId === 'inactive' ? '⊘ ' : '❚❚ ';
  };
  return (
    <div
      className={`paper theme-${doc.theme} sheet-${doc.size.toLowerCase()}${doc.orient}${doc.bw ? ' bw' : ''}${doc.borders ? ' ruled' : ''}`}
      dir="rtl"
      style={style}
      onPointerDown={events ? (event) => event.target === event.currentTarget && events.onSelect(null) : undefined}
    >
      {doc.watermark ? <div className="watermark">{doc.watermark}</div> : null}
      <div className="paper-head">
        {doc.logo ? <div className="logo">{context.logo ? <img src={context.logo} alt="لوگو" /> : 'لوگو'}</div> : null}
        <div className="paper-title">
          {doc.company ? <div>{context.company}</div> : null}
          <strong>{doc.title}</strong>
        </div>
        <div className="paper-meta">
          {doc.date ? <div>تاریخ: {context.date}</div> : null}
          {doc.company ? <div>{context.period}</div> : null}
        </div>
      </div>
      {list ? (
        <>
          <div className="paper-table">
            <div className="paper-row paper-th" style={{ lineHeight: `${doc.rowH}px` }}>
              {columns.map((c) => (
                <div key={c.id} style={{ flex: `${c.w} 1 0` }}>
                  {c.label}
                </div>
              ))}
            </div>
            {lines.map((line, index) =>
              isHeadingLine(line) ? (
                <div key={`g${line.group}`} className="paper-row paper-group" style={{ lineHeight: `${doc.rowH}px` }}>
                  <div>{line.group}</div>
                </div>
              ) : (
                <div
                  key={line.row}
                  className={`paper-row${doc.mark && line.statusId !== 'active' ? ` is-${line.statusId}` : doc.zebra && index % 2 ? ' zebra' : ''}`}
                  style={{ lineHeight: `${doc.rowH}px` }}
                >
                  {columns.map((c) => (
                    <div key={c.id} style={{ flex: `${c.w} 1 0` }}>
                      {c.id === 'row' ? line.row : `${sign(line, c.id)}${line[c.id]}`}
                    </div>
                  ))}
                </div>
              ),
            )}
          </div>
          {doc.total && last ? <div className="paper-total">تعداد کل: {fa(records.length)}</div> : null}
          {doc.summary && last ? (
            <div className="paper-summary">
              {(['active', 'suspended', 'inactive'] as const)
                .filter((id) => doc.statuses[id])
                .map((id) => (
                  <div key={id}>
                    <span>{id === 'active' ? 'فعال' : id === 'suspended' ? 'معلق' : 'غیرفعال'}</span>
                    <b>{fa(records.filter((r) => r.statusId === id).length)}</b>
                  </div>
                ))}
            </div>
          ) : null}
        </>
      ) : (
        <div className="paper-card">
          {Object.keys(profile.sections)
            .filter((id) => doc.sec[id])
            .map((id) => {
              const items = card?.sections[id] ?? [];
              return (
                <section key={id}>
                  <h4>{profile.sections[id]}</h4>
                  <dl className={id === 'notes' ? 'one' : undefined}>
                    {items.length === 0 ? <div>ثبت نشده</div> : null}
                    {items.map(([key, value], i) => (
                      // eslint-disable-next-line react/no-array-index-key
                      <div key={i} className={key === 'آدرس' ? 'wide' : undefined}>
                        <dt>{key}</dt> <dd>{value}</dd>
                      </div>
                    ))}
                  </dl>
                </section>
              );
            })}
        </div>
      )}
      <div className="paper-foot">
        <span>{doc.user ? `چاپ‌کننده: ${context.user}` : ''}</span>
        <span>{doc.footer}</span>
        <span>{doc.pageNo ? pageText : ''}</span>
      </div>
      {doc.extras.map((element) => {
        // A picture's natural height is only known once drawn: it scales into the space left under it —
        // the paper edge and the foot kept out — instead of being cut off by the paper.
        const fit = element.type === 'image' ? { maxHeight: Math.max(16, height - placed(element, doc).y - 24 - 8), objectFit: 'contain' } as CSSProperties : undefined;
        return (
          <div
            key={element.id}
            className={`element${element.lock ? ' locked' : ''}${events?.selected === element.id ? ' selected' : ''}`}
            style={{ ...position(element, doc), fontSize: element.fs, textAlign: element.align, fontWeight: element.bold ? 700 : 400, color: element.color }}
            {...(events
              ? {
                  role: 'button',
                  tabIndex: 0,
                  'aria-label': `${elementName(element)}؛ با کلیدهای جهت جابه‌جا می‌شود`,
                  onPointerDown: (event: PointerEvent<HTMLDivElement>) => events.onDown(event, element),
                  onPointerMove: (event: PointerEvent<HTMLDivElement>) => events.onMove(event, element),
                  onPointerUp: events.onUp,
                  onPointerCancel: events.onUp,
                  onLostPointerCapture: events.onUp,
                  onKeyDown: (event: KeyboardEvent<HTMLDivElement>) => events.onKey(event, element),
                }
              : {})}
          >
            <ElementBody element={element} context={context} count={records.length} code={card?.code ?? ''} fit={fit} />
          </div>
        );
      })}
    </div>
  );
}

function ElementBody({ element, context, count, code, fit }: { element: PrintElement; context: PaperContext; count: number; code: string; fit?: CSSProperties | undefined }) {
  switch (element.type) {
    case 'text':
      return <div className="pre">{element.text}</div>;
    case 'field':
      return <div className="pre">{fieldText(element, context, count)}</div>;
    case 'image':
      return element.src ? <img src={element.src} alt="تصویر" draggable={false} style={fit} /> : <div className="holder">تصویر (از پنل انتخاب کنید)</div>;
    case 'line':
      return <div className="shape-line" />;
    case 'rect':
      return <div className="shape-rect" />;
    case 'sign':
      return <div className="shape-sign">{element.text}</div>;
    case 'stamp':
      return <div className="shape-stamp">مهر</div>;
    case 'qr':
      return <Qr text={element.text || code || context.company} />;
    default:
      return element.text || code ? <Barcode text={element.text || code} /> : <div className="holder">بارکد (متن را از پنل وارد کنید)</div>;
  }
}
