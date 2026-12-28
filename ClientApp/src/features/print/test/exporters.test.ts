import { describe, expect, it } from 'vitest';
import { centersPrint } from '../../inventory/storage/centersPrint';
import { csvText, docxFiles, htmlText, outFileName, outTable, pdfParts, xlsxFiles, zip } from '../exporters';
import { placed, printLines, printPages, standardDoc, type PrintCells } from '../printModel';

const row = (n: number, statusId: PrintCells['statusId'] = 'active'): PrintCells => ({ id: `r${n}`, statusId, code: `${n}`, name: `مرکز ${n}`, status: 'فعال', region: '—', phone: '—', address: '—' });
const who = { company: 'شرکت <الف>', period: '۱۴۰۵', date: '۱۴۰۵/۱۰/۰۷' };
const parses = (text: string) => new DOMParser().parseFromString(text, 'application/xml').getElementsByTagName('parsererror').length === 0;

describe('print exports', () => {
  const doc = standardDoc(centersPrint);
  const table = outTable(centersPrint, doc, [row(2, 'suspended'), { ...row(1), name: '=1+1 & "x"\u0001' }], null, who);

  it('follows the layout: its columns, order and row numbers', () => {
    expect(table.headers).toEqual(['ردیف', 'کد', 'نام مرکز', 'بخش', 'وضعیت']);
    expect(table.rows.map((r) => r[1])).toEqual(['1', '2']);
    expect(table.marked).toEqual([false, true]);
  });

  it('writes well-formed Word and Excel parts whatever the data holds', () => {
    for (const [name, text] of [...xlsxFiles(table), ...docxFiles(table)]) expect(parses(text), name).toBe(true);
  });

  it('keeps a formula as text in CSV and escapes HTML', () => {
    expect(csvText(table)).toContain(`"'=1+1 & ""x""`);
    expect(htmlText(table)).toContain('شرکت &lt;الف&gt;');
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
  it('adds no sheet when the rows already end above the signatures', () => {
    const doc = { ...standardDoc(centersPrint), rowH: 31, total: false, summary: false };
    const pages = printPages(printLines(Array.from({ length: 16 }, (_, i) => row(i + 1)), doc).lines, doc);
    expect(pages.map((p) => p.length)).toEqual([16]);
  });

  it('stays on a landscape A5 sheet and no row runs under it', () => {
    const doc = { ...standardDoc(centersPrint), size: 'A5' as const, orient: 'l' as const };
    const at = placed(doc.extras[0]!, doc);
    expect(at.x + at.w).toBeLessThanOrEqual(595);
    expect(at.y + 64).toBeLessThanOrEqual(420);
    const pages = printPages(printLines(Array.from({ length: 9 }, (_, i) => row(i + 1)), doc).lines, doc);
    expect(pages.flat()).toHaveLength(9);
    for (const sheet of pages) {
      expect(Math.round(doc.margin * 2.83) + 80 + (sheet.length + 1) * doc.rowH).toBeLessThanOrEqual(at.y);
    }
  });
});
