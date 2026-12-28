import { cleanup, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { StaleChanges } from '../storage/StaleChanges';

afterEach(cleanup);

type Draft = { name: string; phone: string; rows: { key?: string; title: string }[] };

describe('StaleChanges', () => {
  it('lists only what differs, ignoring the keys that the client gave to rows', async () => {
    const mine: Draft = { name: 'مرکز من', phone: '۰۲۱', rows: [{ key: 'a', title: 'یک' }] };
    const theirs: Draft = { name: 'مرکز ذخیره‌شده', phone: '۰۲۱', rows: [{ key: 'b', title: 'یک' }] };
    render(<StaleChanges mine={mine} load={async () => theirs} fields={[['name', 'نام'], ['phone', 'تلفن'], ['rows', 'ردیف‌ها']]} />);

    await userEvent.click(screen.getByRole('button', { name: 'دیدن تفاوت‌ها' }));

    const table = await screen.findByRole('table', { name: 'تفاوت با نسخهٔ ذخیره‌شده' });
    expect(table.textContent).toContain('مرکز من');
    expect(table.textContent).toContain('مرکز ذخیره‌شده');
    expect(table.textContent).not.toContain('تلفن');
    expect(table.textContent).not.toContain('ردیف‌ها');
  });

  it('says when the stored record could not be read', async () => {
    render(<StaleChanges mine={{ name: 'الف' }} load={() => Promise.reject(new Error('offline'))} fields={[['name', 'نام']]} />);
    await userEvent.click(screen.getByRole('button', { name: 'دیدن تفاوت‌ها' }));
    expect((await screen.findByRole('alert')).textContent).toContain('دریافت نشد');
  });
});
