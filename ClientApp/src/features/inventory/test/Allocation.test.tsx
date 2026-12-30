import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { WarehouseAllocationDialog } from '../goods/allocation';

afterEach(cleanup);

const warehouses = [
  { id: 'a', title: '1 - مرکزی', isActive: true, center: '' },
  { id: 'b', title: '2 - فرعی', isActive: true, center: '' },
  { id: 'c', title: '3 - بسته', isActive: false, center: '' },
];

describe('warehouse allocation', () => {
  it('ticks only active warehouses the item does not have', async () => {
    const confirm = vi.fn();
    render(<WarehouseAllocationDialog warehouses={warehouses} have={['a']} onConfirm={confirm} onClose={() => {}} />);
    const user = userEvent.setup();
    await user.click(screen.getByRole('button', { name: 'غیرفعال‌ها' }));
    await user.click(screen.getByRole('button', { name: 'انتخاب همه' }));
    await user.click(screen.getByRole('button', { name: 'تخصیص ۱ انبار' }));
    expect(confirm).toHaveBeenCalledWith(['b']);
  });
});
