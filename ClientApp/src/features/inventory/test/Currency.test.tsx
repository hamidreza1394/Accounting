import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { afterEach, describe, expect, it } from 'vitest';
import type { Currencies } from '../goods/api';
import { GoodsCurrencies, withDefault } from '../goods/currency';

afterEach(cleanup);

const row = (currencyId: string, isDefault: boolean) => ({ currencyId, isDefault, isActive: true, warehouse: true, sale: true });

describe('goods currencies', () => {
  it('keeps exactly one active default', () => {
    expect(withDefault([row('a', false), row('b', false)]).map((entry) => entry.isDefault)).toEqual([true, false]);
    expect(withDefault([{ ...row('a', true), isActive: false }, row('b', false)]).map((entry) => entry.isDefault)).toEqual([false, true]);
  });

  it('moves the default and removes a currency', async () => {
    let last: Currencies | null = null;
    function Host() {
      const [value, setValue] = useState<Currencies | null>({ enabled: true, perCombination: false, rows: [row('a', true), row('b', false)], combinations: [] });
      return (
        <GoodsCurrencies value={value} onChange={(next) => { last = next; setValue(next); }} readOnly={false}
          items={[{ id: 'a', title: 'دلار', isActive: true }, { id: 'b', title: 'یورو', isActive: true }]} attributes={[]}
          variants={{ attributes: [], combinations: [] }} canSell stockless={false} onReload={() => undefined} />
      );
    }
    render(<Host />);
    const user = userEvent.setup();
    await user.click(screen.getByLabelText('پیش‌فرض ارز ۲ کالا'));
    expect(last!.rows.map((entry) => entry.isDefault)).toEqual([false, true]);
    await user.click(screen.getByRole('button', { name: 'حذف ارز ۲ کالا' }));
    expect(last!.rows).toEqual([row('a', true)]);
  });

  it('keeps the radio groups of two open editors apart', () => {
    const editor = () => (
      <GoodsCurrencies value={{ enabled: true, perCombination: false, rows: [row('a', true)], combinations: [] }} onChange={() => undefined}
        readOnly={false} items={[{ id: 'a', title: 'دلار', isActive: true }]} attributes={[]}
        variants={{ attributes: [], combinations: [] }} canSell stockless={false} onReload={() => undefined} />
    );
    render(<>{editor()}{editor()}</>);
    const radios = screen.getAllByLabelText<HTMLInputElement>('پیش‌فرض ارز ۱ کالا');
    expect(radios[0]!.name).not.toBe(radios[1]!.name);
    expect(radios.map((radio) => radio.checked)).toEqual([true, true]);
  });
});
