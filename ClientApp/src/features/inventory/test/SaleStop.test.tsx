import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import { saleStopped, type SaleStop } from '../goods/api';
import { SaleStopCard } from '../goods/saleStop';

afterEach(cleanup);

describe('sale stop', () => {
  it('ends after its last day', () => {
    const stop = { on: true, reason: 'x', until: '2026-12-30', combinations: [] };
    expect(saleStopped(stop, '2026-12-30')).toBe(true);
    expect(saleStopped(stop, '2026-12-31')).toBe(false);
  });

  it('takes a ready reason and is lifted by the switch', async () => {
    let last: SaleStop | null = null;
    function Host() {
      const [value, setValue] = useState<SaleStop | null>(null);
      return (
        <SaleStopCard value={value} onChange={(next) => { last = next; setValue(next); }} disabled={false}
          attributes={[]} variants={{ attributes: [], combinations: [] }} />
      );
    }
    render(<Host />);
    const user = userEvent.setup();
    await user.click(screen.getByRole('switch'));
    await user.click(screen.getByRole('button', { name: 'قطع تأمین' }));
    expect(last).toMatchObject({ on: true, reason: 'قطع تأمین' });
    await user.click(screen.getByRole('switch'));
    expect(last).toMatchObject({ on: false, reason: '' });
  });
});
