import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, within } from '@testing-library/react';
import { BusinessLists } from './BusinessLists';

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
