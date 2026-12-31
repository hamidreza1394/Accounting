import { describe, expect, it } from 'vitest';
import { centersPrint } from '../../inventory/storage/centersPrint';
import { csvText, docxFiles, htmlText, outFileName, outTable, pdfParts, xlsxFiles, zip } from '../exporters';
import { clampPosition, placed, placementProblems, printLines, printPages, standardDoc, type PrintCells, type PrintDoc, type PrintElement } from '../printModel';

const row = (n: number, statusId: PrintCells['statusId'] = 'active'): PrintCells => ({ id: `r${n}`, statusId, code: `${n}`, name: `مرکز ${n}`, status: 'فعال', region: '—', phone: '—', address: '—' });
const who = { company: 'شرکت <الف>', period: '۱۴۰۵', date: '۱۴۰۵/۱۰/۰۷' };
const parses = (text: string) => new DOMParser().parseFromString(text, 'application/xml').getElementsByTagName('parsererror').length === 0;
const named = (cell: string) => outTable(centersPrint, standardDoc(centersPrint), [{ ...row(1), name: cell }], null, who);
const rows = (n: number) => Array.from({ length: n }, (_, i) => row(i + 1));
/** The standard layout with its first signature moved to the given top edge. */
const signAt = (doc: PrintDoc, y: number): PrintDoc => ({ ...doc, extras: [{ ...doc.extras[0]!, y }, ...doc.extras.slice(1)] });

describe('print exports', () => {
  const doc = standardDoc(centersPrint);
  const table = outTable(centersPrint, doc, [row(2, 'suspended'), { ...row(1), name: '=1+1 & "x"\u0001' }], null, who);

  it('follows the layout: its columns, order and row numbers', () => {
    expect(table.headers).toEqual(['ردیف', 'کد', 'نام مرکز', 'بخش', 'وضعیت']);
    expect(table.rows.map((r) => r[1])).toEqual(['1', '2']);
    expect(table.marked).toEqual([false, true]);
  });

  it('carries the group headings of a grouped layout, in their printed place', () => {
    const doc = { ...standardDoc(centersPrint), groupBy: 'region' };
    const table = outTable(centersPrint, doc, [row(1), { ...row(2), region: 'تهران' }, { ...row(3), region: 'تهران' }], null, who);
    // Two groups (— and تهران): each heading takes the row the paper gives it (after the row number)
    // and its numbered records follow.
    expect(table.rows).toHaveLength(5);
    expect(table.rows[0]![0]).toBe('');
    expect(table.rows[0]!.some((cell) => cell.includes('۱ مورد'))).toBe(true);
    expect(table.rows[1]![0]).toBe('۱');
    expect(table.rows[2]!.some((cell) => cell.includes('۲ مورد'))).toBe(true);
    expect(table.rows[3]![0]).toBe('۲');
    expect(table.rows[4]![0]).toBe('۳');
    expect(table.marked[0]).toBe(false);
    expect(table.marked[2]).toBe(false);
  });

  it('writes well-formed Word and Excel parts whatever the data holds', () => {
    for (const [name, text] of [...xlsxFiles(table), ...docxFiles(table)]) expect(parses(text), name).toBe(true);
  });

  it('keeps a formula as text in CSV and escapes HTML', () => {
    expect(csvText(table)).toContain(`"'=1+1 & ""x""`);
    expect(htmlText(table)).toContain('شرکت &lt;الف&gt;');
  });

  it('keeps a formula as text however whitespace or control characters hide it', () => {
    // A spreadsheet importer that trims leading blanks must not read what it trims off as a formula either.
    for (const hidden of [' =1+1', '\n=1+1', '\t=1', '\r@SUM(A1)', '\u000b+3', '\u200b=cmd', ' \u0001-3']) {
      expect(csvText(named(hidden)), JSON.stringify(hidden)).toContain(`"'${hidden}"`);
    }
  });

  it('leaves ordinary CSV values alone', () => {
    for (const plain of ['3-2', 'سلام', 'a=b', '']) expect(csvText(named(plain)), JSON.stringify(plain)).toContain(`"${plain}"`);
  });

  it('builds a zip and a PDF with their markers', () => {
    const bytes = zip([['a.xml', '<a/>']]);
    expect([...bytes[0]!.slice(0, 4)]).toEqual([0x50, 0x4b, 3, 4]);
    const pdf = new TextDecoder().decode(Uint8Array.from(pdfParts([{ jpeg: new Uint8Array([1]), width: 1, height: 1 }]).flatMap((p) => [...p])));
    expect(pdf.startsWith('%PDF-1.4')).toBe(true);
    expect(pdf.trimEnd().endsWith('%%EOF')).toBe(true);
  });

  it('names the file from the title', () => {
    expect(outFileName('فهرست / مراکز:', 'pdf')).toBe('فهرست  مراکز.pdf');
    expect(outFileName('///', 'csv')).toBe('گزارش.csv');
  });
});

describe('signature position', () => {
  /** Where the rows begin: the paper margin plus the head the rows sit under. */
  const startOf = (doc: PrintDoc) => Math.round(doc.margin * 2.83) + 84;

  it('adds no sheet when the rows already end above the signatures', () => {
    const doc = { ...standardDoc(centersPrint), rowH: 31, total: false, summary: false };
    const pages = printPages(printLines(rows(16), doc).lines, doc);
    expect(pages.map((p) => p.length)).toEqual([16]);
  });

  it('stays on a landscape A5 sheet and no row runs under it', () => {
    const doc = { ...standardDoc(centersPrint), size: 'A5' as const, orient: 'l' as const };
    const at = placed(doc.extras[0]!, doc);
    expect(at.x + at.w).toBeLessThanOrEqual(595);
    expect(at.y + at.h).toBeLessThanOrEqual(420);
    const pages = printPages(printLines(rows(9), doc).lines, doc);
    expect(pages.flat()).toHaveLength(9);
    for (const sheet of pages) {
      expect(startOf(doc) + (sheet.length + 1) * (doc.rowH + 1)).toBeLessThanOrEqual(at.y);
    }
  });

  it('ends the rows above a signature in the upper half of the page too', () => {
    // Every sheet draws all the extras — the header row first — so the data rows end one row earlier
    // than the naive division suggests, and never under the mark.
    const doc = signAt({ ...standardDoc(centersPrint), total: false, summary: false }, 300);
    const at = placed(doc.extras[0]!, doc);
    const pages = printPages(printLines(rows(40), doc).lines, doc);
    expect(pages.map((p) => p.length)).toEqual([5, 5, 5, 5, 5, 5, 5, 5]);
    for (const sheet of pages) {
      expect(startOf(doc) + (sheet.length + 1) * (doc.rowH + 1)).toBeLessThanOrEqual(at.y);
    }
  });

  it('ends the rows above a stamp that sits inside the rows band', () => {
    // A stamp the designer drops at y=500 used to let the last data row cross it (the header row was
    // not subtracted from the budget).
    const doc = { ...standardDoc(centersPrint), total: false, summary: false, extras: [{ ...standardDoc(centersPrint).extras[0]!, type: 'stamp' as const, y: 500 }] };
    const at = placed(doc.extras[0]!, doc);
    const pages = printPages(printLines(rows(40), doc).lines, doc);
    for (const sheet of pages) {
      expect(startOf(doc) + (sheet.length + 1) * (doc.rowH + 1)).toBeLessThanOrEqual(at.y);
    }
  });

  it('warns no row-overlap for a card, which draws no table rows', () => {
    const card = { ...standardDoc(centersPrint), kind: 'card' as const, sec: { basic: false, place: false, docks: false, links: false, notes: false } };
    const doc = signAt({ ...card }, 125);
    expect(doc.kind).toBe('card');
    expect(placementProblems(doc)).toEqual([]);
  });

  it('keeps a QR square at its width inside the sheet', () => {
    const doc = { ...standardDoc(centersPrint), size: 'A5' as const, orient: 'l' as const };
    const element: PrintElement = { id: 1, type: 'qr', text: 'فارنا', x: 60, y: 660, w: 160, fs: 11, align: 'right', color: '#142f47', lock: false };
    const at = placed(element, doc);
    expect(at.h).toBe(at.w);
    expect(at.y + at.h).toBeLessThanOrEqual(420 - 24);
  });

  it('moves a capped QR by the size it is drawn at, not its stored width', () => {
    // A 500-wide QR on A5 landscape draws 396 wide: its right bound is 199, not the 95 the stored
    // width would give, and the other types keep their old bounds.
    const doc = { ...standardDoc(centersPrint), size: 'A5' as const, orient: 'l' as const };
    const qr: PrintElement = { id: 2, type: 'qr', text: 'فارنا', x: 150, y: 10, w: 500, fs: 11, align: 'right', color: '#142f47', lock: false };
    // The y bound matches `placed` too: the capped square (396 high) only fits at the top of the 420 sheet.
    expect(clampPosition(qr, doc, 400, 300)).toEqual({ x: 199, y: 0 });
    const sign: PrintElement = { id: 3, type: 'sign', text: 'امضا', x: 0, y: 10, w: 150, fs: 11, align: 'right', color: '#142f47', lock: false };
    expect(clampPosition(sign, doc, 500, 10)).toEqual({ x: 445, y: 10 });
  });

  it('grows a tall text with its font and wrapping and keeps it off the foot', () => {
    const doc = standardDoc(centersPrint);
    const base: PrintElement = { id: 4, type: 'text', text: 'متن', x: 10, y: 700, w: 160, fs: 12, align: 'right', color: '#142f47', lock: false };
    const tall = { ...base, text: 'متن آزمون '.repeat(12), fs: 24 };
    expect(placed(tall, doc).h).toBeGreaterThan(placed(base, doc).h);
    // The paper is 842 high: even a 12-line estimate ends above the foot.
    const at = placed(tall, doc);
    expect(at.y).toBeGreaterThanOrEqual(0);
    expect(at.y + at.h).toBeLessThanOrEqual(842 - 24);
  });

  it('counts explicit line breaks and keeps a line rule font-independent', () => {
    const doc = standardDoc(centersPrint);
    const base: PrintElement = { id: 5, type: 'text', text: 'متن آزمون '.repeat(6), fs: 24, x: 10, y: 700, w: 160, align: 'right', color: '#142f47', lock: false };
    const broken = { ...base, text: 'سطر\n'.repeat(12) };
    // The same amount of text on twelve explicit lines draws taller than one wrapped line.
    expect(placed(broken, doc).h).toBeGreaterThan(placed(base, doc).h);
    // A rule draws the same height whatever its font: changing the font moves no line.
    const rule: PrintElement = { id: 6, type: 'line', text: '', x: 10, y: 700, w: 160, fs: 12, align: 'right', color: '#142f47', lock: false };
    expect(placed(rule, doc).h).toBe(placed({ ...rule, fs: 36 }, doc).h);
    expect(placed(rule, doc).h).toBe(22);
  });

  it('caps a QR wider than the sheet is high, so its square stays inside', () => {
    // A5 landscape holds 595 wide but only 396 under its foot: a 500-wide QR shrinks to fit.
    const doc = { ...standardDoc(centersPrint), size: 'A5' as const, orient: 'l' as const };
    const element: PrintElement = { id: 2, type: 'qr', text: 'فارنا', x: 20, y: 10, w: 500, fs: 11, align: 'right', color: '#142f47', lock: false };
    const at = placed(element, doc);
    expect(at.w).toBe(420 - 24);
    expect(at.h).toBe(at.w);
    expect(at.y + at.h).toBeLessThanOrEqual(420 - 24);
  });

  it('lets a mark that ends inside the head hold no rows back', () => {
    // A stamp ending above the first data row is crossed by nothing: the page keeps its full capacity.
    const doc = { ...standardDoc(centersPrint), total: false, summary: false, extras: [{ ...standardDoc(centersPrint).extras[0]!, type: 'stamp' as const, y: 50 }] };
    const pages = printPages(printLines(rows(30), doc).lines, doc);
    expect(pages[0]!.length).toBeGreaterThan(5);
    // and it warns, since the header row of every sheet is drawn over it.
    expect(placementProblems(doc)).toHaveLength(1);
  });

  it('names a signature that no row can clear, and keeps the one-row floor', () => {
    // A5 landscape with a wide margin: the mark sits where the first row of every sheet would be.
    const doc = signAt({ ...standardDoc(centersPrint), margin: 30, rowH: 44, size: 'A5' as const, orient: 'l' as const, total: false, summary: false }, 212);
    expect(placementProblems(doc)).toHaveLength(1);
    expect(placementProblems(standardDoc(centersPrint))).toEqual([]);
    const pages = printPages(printLines(rows(5), doc).lines, doc);
    expect(pages.map((p) => p.length)).toEqual([1, 1, 1, 1, 1]);
  });
});

describe('goods records in the exports', () => {
  it('keeps a record whose cells carry a «group» column out of the headings', () => {
    const doc = { ...standardDoc(centersPrint), groupBy: 'region' };
    const goodsRow = { ...row(1), region: 'تهران', group: 'لوازم اداری‹کتاب' };
    const table = outTable(centersPrint, doc, [goodsRow], null, who);
    expect(table.rows).toHaveLength(2);
    expect(table.rows[0]!.some((cell) => cell.includes('۱ مورد'))).toBe(true);
    expect(table.rows[1]![0]).toBe('۱');
    expect(table.rows[1]!.some((cell) => cell.includes('مرکز 1'))).toBe(true);
  });
});
