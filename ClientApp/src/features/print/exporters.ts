import { fa } from '../inventory/storage/formModel';
import { isHeadingLine, printLines, type CardData, type PrintCells, type PrintDoc, type PrintProfile } from './printModel';

/** What every file format receives: the same rows and columns as the printed layout. */
export type OutTable = { title: string; subtitle: string; headers: string[]; widths: number[]; rows: string[][]; marked: boolean[]; signatures: string[] };
export type OutFormat = 'pdf' | 'xlsx' | 'docx' | 'csv' | 'html';
export const outFormats: readonly (readonly [OutFormat, string, string])[] = [
  ['pdf', 'PDF', 'جدول آمادهٔ ارسال'],
  ['xlsx', 'Excel', 'کاربرگ راست‌به‌چپ'],
  ['docx', 'Word', 'سند قابل ویرایش'],
  ['csv', 'CSV', 'متن جداشده'],
  ['html', 'HTML', 'صفحهٔ وب'],
];

export function outTable(
  profile: PrintProfile,
  doc: PrintDoc,
  cells: readonly PrintCells[],
  card: CardData | null,
  who: { company: string; period: string; date: string },
  fromList?: Parameters<typeof printLines>[2],
): OutTable {
  const subtitle = [who.company, who.period, who.date && `تاریخ تهیه: ${who.date}`].filter(Boolean).join(' — ');
  const signatures = doc.extras.filter((e) => e.type === 'sign').map((e) => e.text);
  const base = { title: doc.title, subtitle, signatures };
  if (doc.kind === 'card') {
    const rows = Object.keys(profile.sections)
      .filter((id) => doc.sec[id])
      .flatMap((id) => (card?.sections[id] ?? []).map(([key, value]) => [profile.sections[id]!, key, value]));
    return { ...base, headers: ['بخش', 'مشخصه', 'مقدار'], widths: [2, 2, 5], rows, marked: rows.map(() => false) };
  }
  const columns = [
    ...(doc.rowNo ? [{ id: 'row', label: 'ردیف', w: 0.8 }] : []),
    ...doc.cols.filter((c) => c.on).map((c) => ({ id: c.id, label: profile.columns[c.id] ?? '', w: c.w })),
  ];
  const { lines } = printLines(cells, doc, fromList);
  // The group headings the paper draws between the records go to the export too, in the first column
  // that is not the row number; the row numbers themselves are the ones `printLines` gave the records.
  const headingAt = columns[0]?.id === 'row' && columns.length > 1 ? 1 : 0;
  const rows: string[][] = [];
  const marked: boolean[] = [];
  for (const line of lines) {
    if (isHeadingLine(line)) {
      rows.push(columns.map((_, i) => (i === headingAt ? line.group : '')));
      marked.push(false);
    } else {
      rows.push(columns.map((c) => (c.id === 'row' ? line.row : (line[c.id] ?? ''))));
      marked.push(doc.mark && line.statusId !== 'active');
    }
  }
  return {
    ...base,
    headers: columns.map((c) => c.label),
    widths: columns.map((c) => c.w),
    rows,
    marked,
  };
}

/** Characters XML 1.0 cannot hold would make Word and Excel refuse the whole file. */
const xml = (value: string) =>
  // eslint-disable-next-line no-control-regex
  value.replace(/[\u0000-\u0008\u000b\u000c\u000e-\u001f\ufffe\uffff]/g, '').replace(/[&<>"]/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' })[c]!);

const crcTable = Array.from({ length: 256 }, (_, n) => {
  let c = n;
  for (let k = 0; k < 8; k += 1) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  return c >>> 0;
});
const crc32 = (bytes: Uint8Array) => {
  let c = 0xffffffff;
  for (const byte of bytes) c = crcTable[(c ^ byte) & 255]! ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
};

/** A zip without compression, which is all an Office file needs. */
export function zip(files: readonly (readonly [string, string])[]): Uint8Array[] {
  const encoder = new TextEncoder();
  const parts: Uint8Array[] = [];
  const directory: Uint8Array[] = [];
  let offset = 0;
  const record = (length: number, fields: readonly (readonly [2 | 4, number])[]) => {
    const view = new DataView(new ArrayBuffer(length));
    let at = 0;
    for (const [size, value] of fields) {
      if (size === 4) view.setUint32(at, value, true);
      else view.setUint16(at, value, true);
      at += size;
    }
    return new Uint8Array(view.buffer);
  };
  for (const [path, text] of files) {
    const name = encoder.encode(path);
    const data = encoder.encode(text);
    const crc = crc32(data);
    const shared = [[2, 20], [2, 0x800], [2, 0], [2, 0], [2, 0x21], [4, crc], [4, data.length], [4, data.length], [2, name.length], [2, 0]] as const;
    const local = record(30, [[4, 0x04034b50], ...shared]);
    directory.push(record(46, [[4, 0x02014b50], [2, 20], ...shared, [2, 0], [2, 0], [2, 0], [4, 0], [4, offset]]), name);
    parts.push(local, name, data);
    offset += local.length + name.length + data.length;
  }
  const size = directory.reduce((a, b) => a + b.length, 0);
  const end = record(22, [[4, 0x06054b50], [2, 0], [2, 0], [2, files.length], [2, files.length], [4, size], [4, offset], [2, 0]]);
  return [...parts, ...directory, end];
}

const head = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>';
const relationships = 'http://schemas.openxmlformats.org/officeDocument/2006/relationships';
const rels = (list: readonly (readonly [string, string])[]) =>
  `${head}<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">${list
    .map(([type, target], i) => `<Relationship Id="rId${i + 1}" Type="${relationships}/${type}" Target="${target}"/>`)
    .join('')}</Relationships>`;
const contentTypes = (parts: readonly (readonly [string, string])[]) =>
  `${head}<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/>${parts
    .map(([part, type]) => `<Override PartName="${part}" ContentType="application/vnd.openxmlformats-officedocument.${type}+xml"/>`)
    .join('')}</Types>`;

export function xlsxFiles(table: OutTable): [string, string][] {
  const column = (i: number) => String.fromCharCode(65 + i);
  const cell = (ref: string, value: string, style: number) => `<c r="${ref}" s="${style}" t="inlineStr"><is><t xml:space="preserve">${xml(value)}</t></is></c>`;
  const row = (number: number, values: readonly string[], style: number) => `<row r="${number}">${values.map((v, i) => cell(`${column(i)}${number}`, v, style)).join('')}</row>`;
  const last = column(Math.max(0, table.headers.length - 1));
  const merged = table.headers.length > 1 ? `<mergeCells count="2"><mergeCell ref="A1:${last}1"/><mergeCell ref="A2:${last}2"/></mergeCells>` : '';
  const sheet = `${head}<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetPr><pageSetUpPr fitToPage="1"/></sheetPr><sheetViews><sheetView workbookViewId="0" rightToLeft="1"><pane ySplit="3" topLeftCell="A4" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><sheetFormatPr defaultRowHeight="18"/><cols>${table.widths
    .map((w, i) => `<col min="${i + 1}" max="${i + 1}" width="${Math.round(w * 9)}" customWidth="1"/>`)
    .join('')}</cols><sheetData>${[
    row(1, table.headers.map((_, i) => (i ? '' : table.title)), 1),
    row(2, table.headers.map((_, i) => (i ? '' : table.subtitle)), 2),
    row(3, table.headers, 3),
    ...table.rows.map((values, i) => row(i + 4, values, table.marked[i] ? 5 : 4)),
  ].join('')}</sheetData>${merged}<pageSetup paperSize="9" orientation="landscape" fitToWidth="1" fitToHeight="0"/></worksheet>`;
  const font = (size: number, color: string, bold = false) => `<font>${bold ? '<b/>' : ''}<sz val="${size}"/><color rgb="FF${color}"/><name val="Vazirmatn"/></font>`;
  const fill = (rgb: string) => `<fill><patternFill patternType="solid"><fgColor rgb="FF${rgb}"/></patternFill></fill>`;
  const format = (fontId: number, fillId: number, border: number) =>
    `<xf numFmtId="49" fontId="${fontId}" fillId="${fillId}" borderId="${border}" xfId="0" applyFont="1" applyFill="1" applyBorder="1" applyAlignment="1"><alignment horizontal="center" vertical="center" readingOrder="2"/></xf>`;
  const edge = (side: string) => `<${side} style="thin"><color rgb="FFC5D1DC"/></${side}>`;
  const styles = `${head}<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="4">${font(11, '22384B')}${font(15, '142F47', true)}${font(10, '5D7183')}${font(11, 'FFFFFF', true)}</fonts><fills count="4"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill>${fill('142F47')}${fill('FBEDEC')}</fills><borders count="2"><border/><border>${edge('left')}${edge('right')}${edge('top')}${edge('bottom')}</border></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="6"><xf/>${format(1, 0, 0)}${format(2, 0, 0)}${format(3, 2, 1)}${format(0, 0, 1)}${format(0, 3, 1)}</cellXfs></styleSheet>`;
  return [
    ['[Content_Types].xml', contentTypes([['/xl/workbook.xml', 'spreadsheetml.sheet.main'], ['/xl/worksheets/sheet1.xml', 'spreadsheetml.worksheet'], ['/xl/styles.xml', 'spreadsheetml.styles']])],
    ['_rels/.rels', rels([['officeDocument', 'xl/workbook.xml']])],
    ['xl/workbook.xml', `${head}<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="${relationships}"><sheets><sheet name="گزارش" sheetId="1" r:id="rId1"/></sheets></workbook>`],
    ['xl/_rels/workbook.xml.rels', rels([['worksheet', 'worksheets/sheet1.xml'], ['styles', 'styles.xml']])],
    ['xl/styles.xml', styles],
    ['xl/worksheets/sheet1.xml', sheet],
  ];
}

export function docxFiles(table: OutTable): [string, string][] {
  const total = table.widths.reduce((a, b) => a + b, 0) || 1;
  const twips = table.widths.map((w) => Math.round((15000 * w) / total));
  const paragraph = (text: string, size: number, color: string, bold = false) =>
    `<w:p><w:pPr><w:bidi/><w:spacing w:after="60"/><w:jc w:val="center"/></w:pPr><w:r><w:rPr><w:rFonts w:ascii="Vazirmatn" w:hAnsi="Vazirmatn" w:cs="Vazirmatn"/>${bold ? '<w:b/><w:bCs/>' : ''}<w:color w:val="${color}"/><w:sz w:val="${size}"/><w:szCs w:val="${size}"/><w:rtl/></w:rPr><w:t xml:space="preserve">${xml(text)}</w:t></w:r></w:p>`;
  const cell = (i: number, text: string, fill: string, color: string, bold = false) =>
    `<w:tc><w:tcPr><w:tcW w:w="${twips[i]}" w:type="dxa"/><w:shd w:val="clear" w:color="auto" w:fill="${fill}"/><w:vAlign w:val="center"/></w:tcPr>${paragraph(text, 19, color, bold)}</w:tc>`;
  const edge = (side: string) => `<w:${side} w:val="single" w:sz="4" w:color="C5D1DC"/>`;
  const body = `<w:tbl><w:tblPr><w:bidiVisual/><w:tblW w:w="5000" w:type="pct"/><w:tblBorders>${['top', 'left', 'bottom', 'right', 'insideH', 'insideV'].map(edge).join('')}</w:tblBorders></w:tblPr><w:tblGrid>${twips
    .map((w) => `<w:gridCol w:w="${w}"/>`)
    .join('')}</w:tblGrid><w:tr><w:trPr><w:tblHeader/></w:trPr>${table.headers.map((h, i) => cell(i, h, '142F47', 'FFFFFF', true)).join('')}</w:tr>${table.rows
    .map((values, r) => `<w:tr>${values.map((v, i) => cell(i, v, table.marked[r] ? 'FBEDEC' : 'FFFFFF', '22384B')).join('')}</w:tr>`)
    .join('')}</w:tbl>`;
  const signs = table.signatures.length ? paragraph(table.signatures.join('                    '), 22, '22384B') : '';
  const document = `${head}<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>${paragraph(table.title, 32, '142F47', true)}${paragraph(table.subtitle, 18, '5D7183')}${body}<w:p/>${signs}<w:sectPr><w:pgSz w:w="16838" w:h="11906" w:orient="landscape"/><w:pgMar w:top="720" w:right="720" w:bottom="720" w:left="720" w:header="300" w:footer="300" w:gutter="0"/><w:bidi/></w:sectPr></w:body></w:document>`;
  return [
    ['[Content_Types].xml', contentTypes([['/word/document.xml', 'wordprocessingml.document.main']])],
    ['_rels/.rels', rels([['officeDocument', 'word/document.xml']])],
    ['word/document.xml', document],
  ];
}

/** A value that a spreadsheet would read as a formula is kept as text. */
export function csvText(table: OutTable): string {
  const quote = (value: string) => {
    // Importers trim leading whitespace and control characters before reading a formula, so the first
    // significant character decides (OWASP lists tab, LF and CR among the triggers too); the apostrophe
    // keeps the whole value, including that whitespace, intact as text.
    const significant = value.replace(/^[\s\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f\u200b-\u200f\u2060]+/, '');
    const kept = /^[=+\-@\t\r\n]/.test(significant) ? `'${value}` : value;
    return `"${kept.replace(/"/g, '""')}"`;
  };
  return `\ufeff${[table.headers, ...table.rows].map((line) => line.map(quote).join(',')).join('\r\n')}`;
}

export function htmlText(table: OutTable): string {
  const css =
    'body{font-family:Vazirmatn,Tahoma,sans-serif;color:#22384b}h1{text-align:center;font-size:20px;margin:0}p{text-align:center;color:#5d7183;font-size:12px}table{width:100%;border-collapse:collapse;font-size:12px}th{background:#142f47;color:#fff}th,td{border:1px solid #c5d1dc;padding:5px 8px;text-align:center}tr.marked{background:#fbedec}thead{display:table-header-group}.signs{display:flex;justify-content:space-around;margin-top:48px}*{-webkit-print-color-adjust:exact;print-color-adjust:exact}';
  return `<!doctype html><html lang="fa" dir="rtl"><head><meta charset="utf-8"><title>${xml(table.title)}</title><style>${css}</style></head><body><h1>${xml(table.title)}</h1><p>${xml(table.subtitle)}</p><table><thead><tr>${table.headers
    .map((h) => `<th>${xml(h)}</th>`)
    .join('')}</tr></thead><tbody>${table.rows
    .map((values, i) => `<tr${table.marked[i] ? ' class="marked"' : ''}>${values.map((v) => `<td>${xml(v)}</td>`).join('')}</tr>`)
    .join('')}</tbody></table><div class="signs">${table.signatures.map((s) => `<span>${xml(s)}</span>`).join('')}</div></body></html>`;
}

export type PageImage = { jpeg: Uint8Array; width: number; height: number };

/** A PDF of one picture per A4 landscape page. */
export function pdfParts(pages: readonly PageImage[]): Uint8Array[] {
  const encoder = new TextEncoder();
  const parts: Uint8Array[] = [];
  const offsets: number[] = [];
  let length = 0;
  const push = (part: string | Uint8Array) => {
    const bytes = typeof part === 'string' ? encoder.encode(part) : part;
    parts.push(bytes);
    length += bytes.length;
  };
  const object = (id: number, body: string, stream?: string | Uint8Array) => {
    offsets[id] = length;
    push(`${id} 0 obj\n${body}\n`);
    if (stream !== undefined) {
      push('stream\n');
      push(stream);
      push('\nendstream\n');
    }
    push('endobj\n');
  };
  push('%PDF-1.4\n');
  object(1, '<< /Type /Catalog /Pages 2 0 R >>');
  object(2, `<< /Type /Pages /Count ${pages.length} /Kids [${pages.map((_, i) => `${3 + i * 3} 0 R`).join(' ')}] >>`);
  pages.forEach((page, i) => {
    const id = 3 + i * 3;
    const draw = 'q 842 0 0 595 0 0 cm /I Do Q';
    object(id, `<< /Type /Page /Parent 2 0 R /MediaBox [0 0 842 595] /Resources << /XObject << /I ${id + 2} 0 R >> >> /Contents ${id + 1} 0 R >>`);
    object(id + 1, `<< /Length ${draw.length} >>`, draw);
    object(id + 2, `<< /Type /XObject /Subtype /Image /Width ${page.width} /Height ${page.height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length ${page.jpeg.length} >>`, page.jpeg);
  });
  const start = length;
  push(`xref\n0 ${offsets.length}\n0000000000 65535 f \n${offsets.slice(1).map((o) => `${String(o).padStart(10, '0')} 00000 n \n`).join('')}`);
  push(`trailer\n<< /Size ${offsets.length} /Root 1 0 R >>\nstartxref\n${start}\n%%EOF`);
  return parts;
}

/** The browser draws each page, so Persian letters join as they do on screen. */
async function drawPages(table: OutTable): Promise<PageImage[]> {
  await Promise.all([document.fonts?.load('20px Vazirmatn', 'فارسی'), document.fonts?.load('bold 20px Vazirmatn', 'فارسی')]);
  const width = 1754;
  const height = 1240;
  const margin = 70;
  const rowHeight = 46;
  const top = 180;
  const perPage = Math.floor((height - top - 200) / rowHeight);
  const count = Math.max(1, Math.ceil(table.rows.length / perPage));
  const total = table.widths.reduce((a, b) => a + b, 0) || 1;
  return Array.from({ length: count }, (_, page) => {
    const canvas = document.createElement('canvas');
    canvas.width = width;
    canvas.height = height;
    const g = canvas.getContext('2d');
    if (!g) throw new Error('canvas');
    g.direction = 'rtl';
    g.textAlign = 'center';
    g.textBaseline = 'middle';
    const box = (x: number, y: number, w: number, h: number, fill: string) => {
      g.fillStyle = fill;
      g.fillRect(x, y, w, h);
    };
    const text = (value: string, x: number, y: number, color: string, font: string, max: number) => {
      g.fillStyle = color;
      g.font = `${font} Vazirmatn, Tahoma`;
      g.fillText(value, x, y, Math.max(1, max));
    };
    const line = (values: readonly string[], y: number, fill: string, color: string, font: string) => {
      box(margin, y, width - 2 * margin, rowHeight, fill);
      let right = width - margin;
      values.forEach((value, i) => {
        const w = ((width - 2 * margin) * table.widths[i]!) / total;
        text(value, right - w / 2, y + rowHeight / 2, color, font, w - 14);
        g.strokeStyle = '#c5d1dc';
        g.strokeRect(right - w, y, w, rowHeight);
        right -= w;
      });
    };
    box(0, 0, width, height, '#ffffff');
    box(margin, 50, width - 2 * margin, 100, '#142f47');
    box(margin, 150, width - 2 * margin, 6, '#d9a24b');
    text(table.title, width / 2, 85, '#ffffff', 'bold 32px', width - 200);
    text(table.subtitle, width / 2, 125, '#cfe3f5', '20px', width - 200);
    line(table.headers, top, '#1d6a70', '#ffffff', 'bold 21px');
    table.rows.slice(page * perPage, (page + 1) * perPage).forEach((values, i) => {
      line(values, top + rowHeight * (i + 1), table.marked[page * perPage + i] ? '#fbedec' : i % 2 ? '#f4f7f9' : '#ffffff', '#22384b', '20px');
    });
    if (page === count - 1) {
      table.signatures.forEach((label, i) => {
        const x = width - ((i + 0.5) * width) / table.signatures.length;
        text(label, x, height - 110, '#22384b', '20px', 500);
      });
    }
    text(`صفحهٔ ${fa(page + 1)} از ${fa(count)}`, width / 2, height - 40, '#5d7183', '18px', 400);
    const data = atob(canvas.toDataURL('image/jpeg', 0.92).split(',')[1] ?? '');
    return { jpeg: Uint8Array.from(data, (c) => c.charCodeAt(0)), width, height };
  });
}

export const outFileName = (title: string, format: OutFormat) =>
  `${title.replace(/\u200c/g, ' ').replace(/[^\p{L}\p{M}\p{N} ._-]/gu, '').trim() || 'گزارش'}.${format}`;

const mime: Record<OutFormat, string> = {
  pdf: 'application/pdf',
  xlsx: 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet',
  docx: 'application/vnd.openxmlformats-officedocument.wordprocessingml.document',
  csv: 'text/csv;charset=utf-8',
  html: 'text/html;charset=utf-8',
};

export async function buildFile(format: OutFormat, table: OutTable): Promise<Blob> {
  const parts =
    format === 'pdf' ? pdfParts(await drawPages(table))
    : format === 'xlsx' ? zip(xlsxFiles(table))
    : format === 'docx' ? zip(docxFiles(table))
    : [format === 'csv' ? csvText(table) : htmlText(table)];
  return new Blob(parts as BlobPart[], { type: mime[format] });
}

export function download(name: string, blob: Blob): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  document.body.append(link);
  link.click();
  link.remove();
  window.setTimeout(() => URL.revokeObjectURL(url), 1000);
}
