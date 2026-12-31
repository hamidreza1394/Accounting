import { render } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { centersPrint } from '../../inventory/storage/centersPrint';
import { PrintPaper, type PaperContext } from '../PrintPaper';
import { standardDoc, type PrintDoc } from '../printModel';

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
