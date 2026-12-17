import { afterEach, describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { BusinessLists, type BusinessSection } from './BusinessLists';

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) };
}

function customerPage(items: unknown[]) {
  return {
    items, page: 1, pageSize: 25, totalCount: items.length, totalPages: 1,
    hasPreviousPage: false, hasNextPage: false,
  };
}

const rows = [
  {
    id: 'customer-1', rowVersion: 'AQIDBAUG', customerNumber: 'CUS-0001',
    legalName: 'شرکت الف', displayName: 'الف', status: 'Active',
  },
  {
    id: 'customer-2', rowVersion: 'AQIDBAUH', customerNumber: 'CUS-0002',
    legalName: 'شرکت ب', displayName: 'ب', status: 'Suspended',
  },
];

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

function installListApi(items: unknown[] = rows) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url.startsWith('/api/vendor/customers/')) return Promise.resolve(response(customerPage(items)));
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

async function openRowMenu(customerName: string) {
  fireEvent.click(await screen.findByRole('button', { name: `عملیات مشتری ${customerName}` }));
  return screen.findByRole('menu', { name: `عملیات مشتری ${customerName}` });
}

describe('customer list management', () => {
  it('offers the status change only when the session may request approvals', async () => {
    installListApi();
    const { unmount } = render(<BusinessLists
      section="customers"
      permissions={['vendor.customers.read', 'vendor.customers.manage']}
    />);

    const withoutApproval = await openRowMenu('الف');
    expect(within(withoutApproval).queryByRole('menuitem', { name: 'تعلیق مشتری' })).not.toBeInTheDocument();
    unmount();

    render(<BusinessLists
      section="customers"
      permissions={['vendor.customers.read', 'vendor.customers.manage', 'vendor.approvals.request']}
    />);

    const active = await openRowMenu('الف');
    expect(within(active).getByRole('menuitem', { name: 'تعلیق مشتری' })).toBeInTheDocument();

    // A suspended customer offers reactivation, never a second suspension.
    const suspended = await openRowMenu('ب');
    expect(within(suspended).getByRole('menuitem', { name: 'فعال‌سازی مجدد مشتری' })).toBeInTheDocument();
    expect(within(suspended).queryByRole('menuitem', { name: 'تعلیق مشتری' })).not.toBeInTheDocument();
  });

  it('opens the one-operator status dialog from the row menu', async () => {
    installListApi();
    render(<BusinessLists
      section="customers"
      permissions={['vendor.customers.read', 'vendor.customers.manage', 'vendor.approvals.request']}
    />);

    fireEvent.click(within(await openRowMenu('الف')).getByRole('menuitem', { name: 'تعلیق مشتری' }));

    const dialog = await screen.findByRole('dialog', { name: 'تعلیق مشتری' });
    expect(within(dialog).getByText(/CUS-0001/)).toBeInTheDocument();
    expect(within(dialog).getByText(/نیازی به تأیید اپراتور دوم ندارد/)).toBeInTheDocument();
  });

  it('filters the loaded page and says that the search is page-scoped', async () => {
    installListApi();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    expect(await screen.findByText('شرکت الف')).toBeInTheDocument();
    expect(screen.getByText('شرکت ب')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('جست‌وجو در این صفحه'), { target: { value: 'CUS-0002' } });

    expect(screen.queryByText('شرکت الف')).not.toBeInTheDocument();
    expect(screen.getByText('شرکت ب')).toBeInTheDocument();
    expect(screen.getByRole('status')).toHaveTextContent('۱ نتیجه از ۲ رکورد این صفحه');

    fireEvent.change(screen.getByLabelText('جست‌وجو در این صفحه'), { target: { value: 'ناموجود' } });
    expect(screen.getByText('نتیجه‌ای برای این جست‌وجو نیست')).toBeInTheDocument();
  });

  it('hides every row write from a read-only session', async () => {
    installListApi();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    expect(await screen.findByText('شرکت الف')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'عملیات مشتری الف' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ثبت مشتری' })).not.toBeInTheDocument();
  });
});

/**
 * A status change spans two awaited calls (request + decision). The dialog may disappear in the
 * middle of that flow (navigation closes it, and the operator can reopen the same customer), so the
 * page must be able to tell which *cycle* an answer belongs to. These tests hold the first request
 * open, close the dialog by navigating, reopen the same customer and then let the old answer arrive.
 */
function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(res => {
    resolve = res;
  });
  return { promise, resolve };
}

function emptyPage() {
  return { items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false };
}

const STATUS_PERMISSIONS = [
  'vendor.customers.read',
  'vendor.customers.manage',
  'vendor.approvals.request',
  'vendor.installations.read',
  'vendor.installations.manage',
];

/** Hosts the real page and lets the test move between two business sections, like the sidebar. */
function SectionHarness() {
  const [section, setSection] = useState<BusinessSection>('customers');
  return (
    <div>
      <button type="button" onClick={() => setSection('installations')}>رفتن به نصب‌ها</button>
      <button type="button" onClick={() => setSection('customers')}>بازگشت به مشتریان</button>
      <BusinessLists section={section} permissions={STATUS_PERMISSIONS} />
    </div>
  );
}

function installDeferredApi() {
  const firstRequest = deferred<ReturnType<typeof response>>();
  const secondRequest = deferred<ReturnType<typeof response>>();
  const calls = { statusChange: 0, decisions: [] as string[] };
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url.startsWith('/api/vendor/customers/')) return Promise.resolve(response(customerPage(rows)));
    if (url.startsWith('/api/vendor/installations/')) return Promise.resolve(response(emptyPage()));
    if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-status' }));
    if (url === '/api/vendor/approvals/status-change') {
      calls.statusChange += 1;
      return calls.statusChange === 1 ? firstRequest.promise : secondRequest.promise;
    }
    if (url.endsWith('/decision')) {
      calls.decisions.push(url);
      return Promise.resolve(response({ status: 'Approved' }));
    }
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return { firstRequest, secondRequest, calls };
}

async function openStatusDialog(customerName: string) {
  fireEvent.click(within(await openRowMenu(customerName)).getByRole('menuitem', { name: 'تعلیق مشتری' }));
  return screen.findByRole('dialog', { name: 'تعلیق مشتری' });
}

describe('customer status operation generation', () => {
  it('ignores a late answer of a closed cycle when the same customer is reopened', async () => {
    const api = installDeferredApi();
    render(<SectionHarness />);

    const first = await openStatusDialog('الف');
    fireEvent.click(within(first).getByRole('button', { name: 'تعلیق مشتری' }));
    expect(await within(first).findByText('در حال ثبت…')).toBeInTheDocument();

    // Navigation closes the dialog while the request is still in flight.
    fireEvent.click(screen.getByRole('button', { name: 'رفتن به نصب‌ها' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'تعلیق مشتری' })).not.toBeInTheDocument());

    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به مشتریان' }));
    const second = await openStatusDialog('الف');

    // The reopened dialog is a fresh cycle, not the busy state of the previous one.
    expect(within(second).queryByText('در حال ثبت…')).not.toBeInTheDocument();

    // The answer of the OLD cycle arrives now.
    api.firstRequest.resolve(response({ id: 'approval-old', rowVersion: 'AQIDBAUG' }, 202));
    await new Promise(resolve => setTimeout(resolve, 30));

    // It must not close the new dialog, must not decide the old approval and must not post a notice.
    expect(screen.getByRole('dialog', { name: 'تعلیق مشتری' })).toBeInTheDocument();
    expect(api.calls.decisions.some(url => url.includes('approval-old'))).toBe(false);
    expect(screen.queryByText(/تغییر کرد و در ممیزی ثبت شد/)).not.toBeInTheDocument();

    // The current cycle still completes on its own answer.
    fireEvent.click(within(second).getByRole('button', { name: 'تعلیق مشتری' }));
    await waitFor(() => expect(api.calls.statusChange).toBe(2));
    api.secondRequest.resolve(response({ id: 'approval-new', rowVersion: 'AQIDBAUG' }, 202));

    expect(await screen.findByText(/تغییر کرد و در ممیزی ثبت شد/)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'تعلیق مشتری' })).not.toBeInTheDocument());
    expect(api.calls.decisions).toEqual(['/api/vendor/approvals/approval-new/decision']);
  });

  it('never lets a late answer for one customer touch the dialog of another', async () => {
    const api = installDeferredApi();
    render(<SectionHarness />);

    const first = await openStatusDialog('الف');
    fireEvent.click(within(first).getByRole('button', { name: 'تعلیق مشتری' }));
    expect(await within(first).findByText('در حال ثبت…')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'رفتن به نصب‌ها' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'تعلیق مشتری' })).not.toBeInTheDocument());
    fireEvent.click(screen.getByRole('button', { name: 'بازگشت به مشتریان' }));

    // A different customer: the menu offers reactivation for the suspended row.
    fireEvent.click(within(await openRowMenu('ب')).getByRole('menuitem', { name: 'فعال‌سازی مجدد مشتری' }));
    const other = await screen.findByRole('dialog', { name: 'فعال‌سازی مجدد مشتری' });

    api.firstRequest.resolve(response({ id: 'approval-old', rowVersion: 'AQIDBAUG' }, 202));
    await new Promise(resolve => setTimeout(resolve, 30));

    expect(screen.getByRole('dialog', { name: 'فعال‌سازی مجدد مشتری' })).toBe(other);
    expect(api.calls.decisions).toEqual([]);
    expect(screen.queryByText(/تغییر کرد و در ممیزی ثبت شد/)).not.toBeInTheDocument();
  });
});
