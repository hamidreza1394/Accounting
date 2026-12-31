import { render } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { centersPrint } from '../../inventory/storage/centersPrint';
import { PrintPaper, type PaperContext } from '../PrintPaper';
import { standardDoc, type PrintCells, type PrintDoc } from '../printModel';

const context: PaperContext = { company: 'شرکت آزمون', period: '۱۴۰۵', user: 'کاربر', date: '۱۴۰۵/۱۰/۰۹', logo: '' };

describe('print paper elements', () => {
  it('fits a picture into the space left under it instead of cutting it off', () => {
    const image = { id: 1, type: 'image' as const, text: '', x: 100, y: 600, w: 120, fs: 11, align: 'right' as const, color: '#142f47', lock: false, src: 'data:image/png;base64,AAAA' };
    const doc: PrintDoc = { ...standardDoc(centersPrint), extras: [image] };
    render(<PrintPaper profile={centersPrint} doc={doc} context={context} lines={[]} records={[]} page={1} pages={1} card={null} />);
    const img = document.querySelector('.element img') as HTMLImageElement | null;
    expect(img).toBeTruthy();
    // The paper is 842 high, the picture sits at 600 and the foot keeps the last 24: it scales, never clips.
    expect(img!.style.maxHeight).toBe('210px');
    expect(img!.style.objectFit).toBe('contain');
  });
});

describe('goods records on the paper', () => {
  it('prints a record whose cells have a «group» column as a record, not a heading', () => {
    // The goods list keeps its group path in a «group» cell of every record; only the lines that carry
    // no row number are headings.
    const record: PrintCells = { id: 'r1', statusId: 'active', code: '01-0001', name: 'کیف اداری', status: 'فعال', group: 'لوازم اداری‹کتاب' };
    const doc: PrintDoc = standardDoc(centersPrint);
    render(
      <PrintPaper
        profile={centersPrint}
        doc={doc}
        context={context}
        lines={[{ group: 'لوازم اداری‹کتاب  (۱ مورد)' }, { ...record, row: '۱' }]}
        records={[record]}
        page={1}
        pages={1}
        card={null}
      />,
    );
    expect(document.querySelectorAll('.paper-group')).toHaveLength(1);
    // The signature and stamp rows share the paper-row class; the record is the row that names the item.
    const recordRow = [...document.querySelectorAll('.paper-row')].find((x) => x.textContent!.includes('کیف اداری'));
    expect(recordRow).toBeTruthy();
    expect(recordRow!.className).not.toContain('paper-group');
  });
});
