import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { SubsidiaryCard } from '../goods/subsidiary';

afterEach(cleanup);

describe('goods subsidiary account', () => {
  it('keeps the code as Latin digits', () => {
    const change = vi.fn();
    render(<SubsidiaryCard value={null} onChange={change} readOnly={false} />);
    fireEvent.change(screen.getByLabelText('کد تفصیلی'), { target: { value: '۱۲a۴' } });
    expect(change).toHaveBeenCalledWith({ code: '124', title: '' });
  });
});
