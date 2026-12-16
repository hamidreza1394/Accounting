import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { BusinessLists } from './BusinessLists';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const fullPerms = [
  'vendor.customers.read',
  'vendor.customers.manage',
  'vendor.installations.read',
  'vendor.installations.manage',
  'vendor.approvals.request',
  'vendor.approvals.review',
];

describe('BusinessLists customers redesign', () => {
  it('loads setups in one bounded call (no N+1), shows progress and status-driven CTAs, and supports page-local filtering', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/customers/?page=1&pageSize=25') {
        return Promise.resolve(response({
          items: [
            { id: 'c-1', customerNumber: 'CUS-0001', legalName: 'شرکت الف', displayName: 'الف', customerType: 'Legal', status: 'Active', rowVersion: 'AQ==', createdAtUtc: '2026-12-01T10:00:00Z' },
            { id: 'c-2', customerNumber: 'CUS-0002', legalName: 'شرکت ب', displayName: 'ب', customerType: 'Legal', status: 'Suspended', rowVersion: 'Ag==', createdAtUtc: '2026-12-02T10:00:00Z' },
          ],
          page: 1, pageSize: 25, totalCount: 30, totalPages: 2, hasPreviousPage: false, hasNextPage: true,
        }));
      }
      if (url === '/api/vendor/customer-setups?page=1&pageSize=100') {
        return Promise.resolve(response({
          items: [
            {
              id: 'setup-1', customerId: 'c-1', status: 'InProgress', currentStep: 4,
              contractSkipped: true, verifiedSteps: [1, 2, 3], softwareStatus: 'InProgress',
              createdAtUtc: '2026-12-01T10:00:00Z', updatedAtUtc: '2026-12-02T12:00:00Z', completedAtUtc: null, rowVersion: 'Aw==',
            },
          ],
          page: 1, pageSize: 100, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
        }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    const onResumeSetup = vi.fn();

    render(
      <BusinessLists
        section="customers"
        permissions={fullPerms}
        onOpenCustomer={vi.fn()}
        onStartSetup={vi.fn()}
        onResumeSetup={onResumeSetup}
      />,
    );

    expect(await screen.findByText('الف')).toBeInTheDocument();
    expect(screen.getByText(/API سرور فعلاً جست‌وجو یا فیلتر سراسری ندارد/)).toBeInTheDocument();
    expect(screen.getByRole('progressbar', { name: 'پیشرفت راه‌اندازی الف' })).toHaveAttribute('aria-valuenow', '29');
    expect(screen.getByText(/آخرین تأییدشده: ۳\. محصول و مجوز/)).toBeInTheDocument();

    // Only one customers request and one bulk setups request (no per-row summary fetch).
    const setupCalls = fetchMock.mock.calls.filter(([url]) => String(url).includes('/customer-setups'));
    expect(setupCalls).toHaveLength(1);
    expect(fetchMock.mock.calls.some(([url]) => String(url).includes('/summary'))).toBe(false);

    fireEvent.click(screen.getByRole('button', { name: 'ادامه راه‌اندازی مشتری الف' }));
    expect(onResumeSetup).toHaveBeenCalledWith('setup-1', 'c-1');

    // Filter to Suspended customers only.
    fireEvent.change(screen.getByLabelText('فیلتر وضعیت مشتری'), { target: { value: 'Suspended' } });
    expect(screen.queryByText('الف')).not.toBeInTheDocument();
    expect(screen.getByText('ب')).toBeInTheDocument();

    // Open overflow menu for B and trigger Reactivate dialog (never delete).
    fireEvent.click(screen.getByRole('button', { name: 'سایر عملیات مشتری ب' }));
    const menu = screen.getByRole('menu');
    expect(within(menu).queryByRole('menuitem', { name: /حذف/ })).not.toBeInTheDocument();
    fireEvent.click(within(menu).getByRole('menuitem', { name: 'فعال‌سازی مجدد مشتری' }));
    expect(await screen.findByRole('dialog')).toHaveTextContent('فعال‌سازی مجدد مشتری');
  });

  it('fails soft when the setups endpoint is unavailable', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/customers/?page=1&pageSize=25') {
        return Promise.resolve(response({
          items: [{ id: 'c-1', customerNumber: 'CUS-0001', legalName: 'شرکت الف', displayName: 'الف', status: 'Active', rowVersion: 'AQ==' }],
          page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
        }));
      }
      return Promise.resolve(response({}, 403));
    }));

    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} onOpenCustomer={vi.fn()} />);
    expect(await screen.findByText('الف')).toBeInTheDocument();
    expect(screen.getByText('از پرونده بررسی کنید')).toBeInTheDocument();
  });
});
