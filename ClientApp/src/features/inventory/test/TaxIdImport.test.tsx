import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { antiforgeryRoute, stubApi } from '@/test/api';
import { TaxIdImportPage } from '../taxid/TaxIdImportPage';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

describe('tax ID import', () => {
  it('checks the file, leaves bad rows out and imports the rest', async () => {
    const sent: { preview: boolean; skip?: number[] }[] = [];
    stubApi({
      ...antiforgeryRoute,
      'POST /api/v1/inventory/tax-ids/import': ({ body }) => {
        const request = body as { preview: boolean; skip?: number[] };
        sent.push(request);
        return {
          status: 200,
          body: request.preview
            ? { rows: [{ row: 2, code: '2720000019175', title: 'کیف', kind: 'عمومی داخل', problem: null }, { row: 3, code: '1', title: 'بد', kind: '', problem: 'نادرست' }] }
            : { created: 1 },
        };
      },
    });
    render(<TaxIdImportPage periodId="p1" canCreate onUnauthenticated={() => false} />);
    const user = userEvent.setup();

    await user.upload(screen.getByLabelText('انتخاب فایل Excel'), new File(['x'], 'tax.xlsx'));
    await user.click(await screen.findByRole('button', { name: 'ورود ۱ شناسه' }));

    expect(await screen.findByText('۱ شناسه وارد شد.')).toBeTruthy();
    expect(sent.map((request) => request.preview)).toEqual([true, false]);
    expect(sent[1]!.skip).toEqual([3]);
  });
});
