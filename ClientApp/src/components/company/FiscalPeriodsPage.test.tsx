import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { RouteView, RouterProvider, type Route } from '../../lib/router';
import { json, stubApi, type ApiCall } from '../../test/adminUsers';
import { formatPersianDate } from '../../lib/date';
import { FiscalPeriodsPage } from './FiscalPeriodsPage';

const onUnauthenticated = vi.fn((): boolean => false);
const listPath = '/api/v1/admin/companies/a/fiscal-periods';
const periods = [
  { id: 'p2', title: 'سال ۱۴۰۵', startDate: '2026-03-21', endDate: '2027-03-20', status: 'open' },
  { id: 'p1', title: 'سال ۱۴۰۴', startDate: '2025-03-21', endDate: '2026-03-20', status: 'closed' },
];

function api(flags: { canCreate: boolean; canClose: boolean }, closeStatus = 200, list = periods) {
  const calls: ApiCall[] = [];
  stubApi((call) => {
    calls.push(call);
    if (call.path === '/api/v1/antiforgery/token') return json({ headerName: 'X-XSRF-TOKEN', requestToken: 't' });
    if (call.path === listPath && call.method === 'GET') return json({ periods: list, ...flags });
    if (call.path === `${listPath}/p2/close`) return closeStatus === 200 ? json({ ...periods[0], status: 'closed' }) : new Response(null, { status: closeStatus });
    return new Response(null, { status: 404 });
  });
  return calls;
}

const onContextRefresh = vi.fn(async (): Promise<boolean> => true);

/** The page as the route renders it: the selected year and the context refresh come from the shell. */
function setup(context: { selectedPeriodId?: string } = {}) {
  const routes: Route[] = [
    {
      path: '/company/fiscal-periods',
      element: () => (
        <FiscalPeriodsPage
          onUnauthenticated={onUnauthenticated}
          companyId="a"
          companyName="شرکت الف"
          onContextRefresh={onContextRefresh}
          {...context}
        />
      ),
      title: 'سال‌ها',
    },
  ];
  window.history.pushState(null, '', '/app/company/fiscal-periods');
  return render(
    <RouterProvider routes={routes}>
      <RouteView />
    </RouterProvider>,
  );
}

describe('FiscalPeriodsPage', () => {
  beforeEach(() => {
    onUnauthenticated.mockReset();
    onUnauthenticated.mockReturnValue(false);
    onContextRefresh.mockReset();
    onContextRefresh.mockResolvedValue(true);
  });

  it('shows the years and offers no change the server did not allow', async () => {
    api({ canCreate: false, canClose: false });
    setup();
    expect(await screen.findByText('سال ۱۴۰۵')).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'ایجاد سال مالی' })).toBeNull();
    expect(screen.queryByRole('button', { name: /بستن سال/ })).toBeNull();
  });

  it('closes a year only after the confirmation, and only the open one can be closed', async () => {
    const calls = api({ canCreate: true, canClose: true });
    const user = userEvent.setup();
    setup();
    const open = await screen.findByRole('button', { name: 'بستن سال مالی سال ۱۴۰۵' });
    expect(screen.queryByRole('button', { name: 'بستن سال مالی سال ۱۴۰۴' })).toBeNull();
    await user.click(open);
    expect(calls.some((call) => call.method === 'POST')).toBe(false);
    const dialog = screen.getByRole('alertdialog');
    await user.click(within(dialog).getByRole('button', { name: 'بستن سال' }));
    expect(await screen.findByText('سال مالی «سال ۱۴۰۵» بسته شد.')).toBeInTheDocument();
    await waitFor(() => expect(calls.filter((call) => call.path === listPath)).toHaveLength(2));
    expect(calls.filter((call) => call.method === 'POST').map((call) => call.path)).toEqual([`${listPath}/p2/close`]);
  });

  it('reloads the list when a close is refused', async () => {
    const calls = api({ canCreate: false, canClose: true }, 409);
    const user = userEvent.setup();
    setup();
    await user.click(await screen.findByRole('button', { name: 'بستن سال مالی سال ۱۴۰۵' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'بستن سال' }));
    await waitFor(() => expect(calls.filter((call) => call.path === listPath)).toHaveLength(2));
    expect(screen.queryByText('سال مالی «سال ۱۴۰۵» بسته شد.')).toBeNull();
    expect(screen.getByRole('alert')).toBeInTheDocument();
  });

  it('says which day a new year has to start on, because the calendar may not have a hole', async () => {
    api({ canCreate: true, canClose: false });
    setup();
    const hint = await screen.findByText(/فاصلهٔ خالی بعداً پر نمی‌شود/);
    // The last stored year ends on 2027-03-20, so the next one starts on 2027-03-21.
    expect(hint.textContent).toContain(formatPersianDate('2027-03-21'));
  });

  it('refreshes the work context only when the closed year is the selected one', async () => {
    api({ canCreate: false, canClose: true });
    const user = userEvent.setup();
    setup({ selectedPeriodId: 'p2' });
    await user.click(await screen.findByRole('button', { name: 'بستن سال مالی سال ۱۴۰۵' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'بستن سال' }));
    await screen.findByText('سال مالی «سال ۱۴۰۵» بسته شد.');
    expect(onContextRefresh).toHaveBeenCalledTimes(1);
  });

  it('leaves the work context alone when another year is closed', async () => {
    api({ canCreate: false, canClose: true });
    const user = userEvent.setup();
    setup({ selectedPeriodId: 'p1' });
    await user.click(await screen.findByRole('button', { name: 'بستن سال مالی سال ۱۴۰۵' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'بستن سال' }));
    await screen.findByText('سال مالی «سال ۱۴۰۵» بسته شد.');
    expect(onContextRefresh).not.toHaveBeenCalled();
  });

  it('says so when the opened year was closed but the access view could not be refreshed', async () => {
    api({ canCreate: false, canClose: true });
    const user = userEvent.setup();
    onContextRefresh.mockResolvedValue(false);
    setup({ selectedPeriodId: 'p2' });
    await user.click(await screen.findByRole('button', { name: 'بستن سال مالی سال ۱۴۰۵' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'بستن سال' }));
    expect(await screen.findByText(/وضعیت دسترسی تازه نشد/)).toBeInTheDocument();
    // The close itself succeeded: the list is still there and says so.
    expect(screen.getByText('سال مالی «سال ۱۴۰۵» بسته شد.')).toBeInTheDocument();
  });

  it('shows the years even when the calendar reached its last date, and stops offering a new one', async () => {
    api({ canCreate: true, canClose: true }, 200, [
      { id: 'p2', title: 'سال ۱۴۰۵', startDate: '2026-03-21', endDate: '2027-03-20', status: 'closed' },
      { id: 'p9', title: 'سال پایانی', startDate: '9999-01-01', endDate: '9999-12-31', status: 'closed' },
    ]);
    setup();
    // The page used to throw while formatting a year 10000 as the next start, so nothing was readable.
    expect(await screen.findByText('سال پایانی')).toBeInTheDocument();
    expect(screen.getByText(/سال تازه‌ای پس از آن ممکن نیست/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'ایجاد سال مالی' })).toBeDisabled();
  });

  it('does not send an incomplete year', async () => {
    const calls = api({ canCreate: true, canClose: false });
    const user = userEvent.setup();
    setup();
    await user.click(await screen.findByRole('button', { name: 'ایجاد سال مالی' }));
    expect(screen.getByText('عنوان، تاریخ شروع و تاریخ پایان را وارد کنید.')).toBeInTheDocument();
    expect(calls.some((call) => call.method === 'POST')).toBe(false);
  });
});
