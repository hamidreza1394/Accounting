import { describe, expect, it } from 'vitest';
import type { Goods } from '../goods/api';
import { blankGoods } from '../goods/GoodsForm';
import { taxRole, unitRole, warehouseRole } from '../goods/RelatedGoods';

describe('related goods', () => {
  it('finds the link of an item from the other side', () => {
    const blank = blankGoods();
    const item = { ...blank, unitId: 'u', taxId: 't', stock: { ...blank.stock, warehouses: [{ warehouseId: 'w', status: 1 }] } } as unknown as Goods;
    expect(unitRole('u')(item)).toBe('واحد اصلی');
    expect(unitRole('x')(item)).toBeNull();
    expect(taxRole('t')(item)).toBe('کل کالا');
    expect(warehouseRole('w')(item)).toBe('معلق');
  });
});
