import { cleanup, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { Goods, GoodsData } from '../goods/api';
import { blankGoods } from '../goods/GoodsForm';
import { Relations } from '../goods/relations';

afterEach(cleanup);

const goods = (id: string, title: string, patch: Partial<Goods['stock']> = {}) =>
  ({ ...blankGoods(), id, title, unitId: 'u', stock: { ...blankGoods().stock, ...patch } }) as unknown as Goods;

describe('goods relations', () => {
  it('shows a link from the other side and opens it', async () => {
    const item = goods('a', 'پیچ');
    const other = goods('b', 'مهره', { substitutes: [{ goodsId: 'a', priority: '1', ratio: '1', reverse: false }] });
    const data = { items: [item, other], units: [{ id: 'u', title: 'عدد', isActive: true }], warehouses: [], centers: [], taxIds: [], attributes: [] } as unknown as GoodsData;
    const open = vi.fn();
    render(<Relations item={item} data={data} lookups={[]} onOpen={open} />);

    const card = screen.getByRole('region', { name: 'این کالا جایگزینِ' });
    await userEvent.setup().click(within(card).getByRole('button', { name: 'مهره' }));
    expect(open).toHaveBeenCalledWith('/inventory/goods/b');
  });
});
