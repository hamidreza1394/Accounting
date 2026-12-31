import { describe, expect, it } from 'vitest';
import { currencyReport } from '../goods/currency';

describe('goods reports', () => {
  it('lists the item currencies and those of its combinations', () => {
    const row = { currencyId: 'u', isDefault: true, isActive: true, warehouse: false, sale: true };
    const value = { enabled: true, perCombination: true, rows: [row], combinations: [{ combination: ['a'], isActive: true, rows: [row] }] };
    const lines = currencyReport('g', value, [{ id: 'u', title: 'دلار', isActive: true }], new Map([['a', 'قرمز']]));
    expect(lines.map((line) => line.cells.slice(0, 2))).toEqual([['کل کالا', 'دلار'], ['قرمز', 'دلار']]);
    expect(new Set(lines.map((line) => line.id)).size).toBe(2);
  });
});
