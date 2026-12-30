import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { CombinationTaxIds, TaxSummary } from '../goods/tax';

afterEach(cleanup);

const taxIds = [{ id: 't', title: '1234567890123 - پیچ', isActive: true }];
const details = [{ id: 't', vatRate: 10, kind: 0, effectiveOn: '', expiresOn: '' }];

describe('goods tax', () => {
  it('shows the VAT of the identifier', () => {
    render(<TaxSummary taxId="t" taxIds={taxIds} details={details} />);
    expect(screen.getByText('۱۰٪')).toBeTruthy();
    expect(screen.getByText('اختصاصی داخل')).toBeTruthy();
  });

  it('turns separate identifiers on', async () => {
    const change = vi.fn();
    const attributes = [{ id: 'a', title: 'رنگ', values: [{ id: 'v', parentId: null, code: '1', title: 'قرمز', isActive: true, isGroup: false }] }];
    render(
      <CombinationTaxIds value={null} onChange={change} readOnly={false} taxId="t" taxIds={taxIds} details={details}
        attributes={attributes} variants={{ attributes: [{ attributeId: 'a', values: ['v'] }], combinations: [] }} onReload={() => undefined} />,
    );
    await userEvent.setup().click(screen.getByRole('switch'));
    expect(change).toHaveBeenCalledWith({ enabled: true, rows: [] });
  });
});
