import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import App from './App';

// The provisioning form is the one create form that lives inside the customer section instead of a
// page of its own. It is rendered for real here, so the unsaved-changes registration is the real one.
vi.mock('./CustomerSetupWizard', async () => {
  const React = await import('react');
  return { default: () => React.createElement('h1', null, 'راه‌اندازی مشتری جدید') };
});

vi.mock('./CustomerProfile', async () => {
  const React = await import('react');
  return { default: ({ customerId }: { customerId: string }) => React.createElement('h1', null, `پروندهٔ مشتری ${customerId}`) };
});

const PERMISSIONS = [
  'vendor.customers.read',
  'vendor.customers.manage',
  'vendor.installations.read',
  'vendor.installations.manage',
  'vendor.licenses.read',
  'vendor.approvals.read',
  'vendor.approvals.request',
];

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) };
}

function page(items: Record<string, unknown>[]) {
  return { items, page: 1, pageSize: 25, totalCount: items.length, totalPages: items.length ? 1 : 0, hasPreviousPage: false, hasNextPage: false };
}

const CUSTOMER = {
  id: 'customer-1', rowVersion: 'AQIDBAUGBwg=', customerNumber: 'C-001', legalName: 'شرکت نمونه',
  displayName: 'نمونه', status: 'Active', createdAtUtc: '2026-10-27T08:00:00Z',
};

const INSTALLATION = {
  id: 'installation-1', customerId: 'customer-1', installationCode: 'INS-001', name: 'نصب عملیاتی',
  environment: 'Production', status: 'Active', rowVersion: 'AQIDBAUGBwg=',
  createdAtUtc: '2026-10-27T08:00:00Z', lastSeenAtUtc: null,
};

function installApi() {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url === '/api/auth/me') return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: PERMISSIONS }));
    if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
    if (url.startsWith('/api/vendor/customers/')) return Promise.resolve(response(page([CUSTOMER])));
    if (url.startsWith('/api/vendor/installations/')) {
      // The shell list and the form list ask for the same resource with different page sizes.
      return Promise.resolve(response(page([INSTALLATION])));
    }
    if (url.startsWith('/api/vendor/provisioning-requests/eligible-')) return Promise.resolve(response({ items: [] }));
    if (url.startsWith('/api/vendor/provisioning-requests')) return Promise.resolve(response(page([])));
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function navItem(name: string): HTMLElement {
  const nav = screen.getByRole('navigation', { name: 'منوی اصلی' });
  return within(nav).getByRole('button', { name });
}

/** Customer row writes are reached through the row's overflow menu. */
async function chooseCustomerAction(customerName: string, action: string) {
  fireEvent.click(await screen.findByRole('button', { name: `عملیات مشتری ${customerName}` }));
  const menu = await screen.findByRole('menu', { name: `عملیات مشتری ${customerName}` });
  fireEvent.click(within(menu).getByRole('menuitem', { name: action }));
}

beforeEach(() => { window.history.replaceState(null, '', '/'); });
afterEach(() => { cleanup(); window.history.replaceState(null, '', '/'); });

describe('Provisioning draft guard', () => {
  it('warns before a section change would drop a typed provisioning draft', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    await chooseCustomerAction('نمونه', 'تنظیم راه‌اندازی نصب');
    // The provisioning form is a lazily loaded chunk; on a cold shared CI worker its first
    // transform can exceed the 5s Testing Library default.
    const companyName = await screen.findByLabelText(/نام شرکت حسابداری/, {}, { timeout: 15_000 });
    // Typing alone is a draft: the field is only marked "touched" on blur, so the guard must look
    // at the values themselves.
    fireEvent.change(companyName, { target: { value: 'شرکت در حال راه‌اندازی' } });

    fireEvent.click(navItem('نصب‌ها'));
    const dialog = await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'ماندن و بررسی' }));

    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'تغییرات ذخیره‌نشده' })).not.toBeInTheDocument());
    expect(window.location.hash).toBe('#/customers');
    expect(screen.getByLabelText(/نام شرکت حسابداری/)).toHaveValue('شرکت در حال راه‌اندازی');

    // Confirming is the only way out, and then the draft page really goes away.
    fireEvent.click(navItem('نصب‌ها'));
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' }))
      .getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    expect(window.location.hash).toBe('#/installations');
    expect(screen.queryByLabelText(/نام شرکت حسابداری/)).not.toBeInTheDocument();
  });

  it('lets a clean provisioning form be left without a dialog', async () => {
    installApi();
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    await chooseCustomerAction('نمونه', 'تنظیم راه‌اندازی نصب');
    await screen.findByLabelText(/نام شرکت حسابداری/, {}, { timeout: 15_000 });

    fireEvent.click(navItem('نصب‌ها'));
    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'تغییرات ذخیره‌نشده' })).not.toBeInTheDocument();
  });
});
