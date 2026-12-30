import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { Groupings } from '../goods/talk';

afterEach(cleanup);

const item = (id: string, title: string, isActive: boolean) => ({ id, title, isActive, kind: 'grouping' as const, rowVersion: '', pattern: null });

describe('goods groupings', () => {
  it('ticks only the active ones and inverts', async () => {
    const change = vi.fn();
    render(<Groupings items={[item('a', 'فصلی', true), item('b', 'وارداتی', true), item('c', 'قدیمی', false)]} value={['a']} onChange={change} readOnly={false} />);
    const user = userEvent.setup();
    expect(screen.queryByText(/قدیمی/)).toBeNull();
    await user.click(screen.getByRole('button', { name: 'انتخاب همه' }));
    expect(change).toHaveBeenLastCalledWith(['a', 'b']);
    await user.click(screen.getByRole('button', { name: 'معکوس کردن' }));
    expect(change).toHaveBeenLastCalledWith(['b']);
  });
});
