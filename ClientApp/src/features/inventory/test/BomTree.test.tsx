import { describe, expect, it } from 'vitest';
import type { Formula, Goods } from '../goods/api';
import { componentTree } from '../goods/bom';

const formula = (goodsId: string, quantity: string): Formula => ({ code: '1', title: 'ف', base: '1', note: '', items: [{ goodsId, quantity, unitId: '', waste: '' }] });
const item = (id: string, formulas: Formula[]) => ({ id, title: id, unitId: 'u', stock: { formulas, units: [] } }) as unknown as Goods;

describe('component tree', () => {
  it('multiplies the need down the levels and stops at a loop', () => {
    const items = [item('b', [formula('c', '3')]), item('c', [formula('b', '1')])];
    const [b] = componentTree(formula('b', '2'), 5, items, []);
    expect(b!.amount).toBe('۱۰');
    expect(b!.children[0]!.amount).toBe('۳۰');
    expect(b!.children[0]!.children[0]!.children).toEqual([]);
  });
});
