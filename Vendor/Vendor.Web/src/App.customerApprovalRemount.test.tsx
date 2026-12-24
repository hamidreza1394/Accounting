import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import App from './App';

/**
 * The real shell, not a harness: `App` renders `BusinessLists` only while a business section is
 * active, so leaving the business pages **unmounts** the page and destroys the approvals it kept in
 * memory. A test that only swaps the `section` prop of a mounted page cannot prove that. These tests
 * navigate the actual application and check that the server — not a retained prop — is what makes the
 * Pending approval recoverable, and that no second request is ever created.
 */

function response(body: unknown, status = 200) {
  return {
    ok: status >= 200 && status < 300,
    status,
    json: async () => body,
    text: async () => JSON.stringify(body),
  };
}

function page(items: Record<string, unknown>[]) {
  return {
    items,
    page: 1,
    pageSize: 25,
    totalCount: items.length,
    totalPages: items.length ? 1 : 0,
    hasPreviousPage: false,
    hasNextPage: false,
  };
}

const PERMISSIONS = [
  'vendor.customers.read',
  'vendor.customers.manage',
  'vendor.installations.read', 'vendor.installations.manage',
  'vendor.licenses.read',
  'vendor.licenses.manage',
  'vendor.licenses.issue',
  'vendor.approvals.request',
  'vendor.approvals.read',
];

const CUSTOMER = {
  id: 'customer-1',
  rowVersion: 'AQIDBAUG',
  customerNumber: 'C-001',
  legalName: 'شرکت نمونه',
  displayName: 'نمونه',
  status: 'Active',
  createdAtUtc: '2026-12-01T08:00:00Z',
};

/**
 * The customers list, the status-change workflow and the pending-approval lookup of one customer.
 * The lookup answers `None` until the status-change request has committed, and `Pending` afterwards —
 * the server timeline the recovery contract is built on.
 */
function installApi(options: { lookupFails?: boolean } = {}) {
  const calls = { statusChange: 0, decisions: [] as string[], lookups: 0, customerList: 0 };
  let requested = false;
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/me') {
      return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: PERMISSIONS }));
    }
    if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
    if (url.startsWith('/api/vendor/customers/')) {
      calls.customerList += 1;
      return Promise.resolve(response(page([CUSTOMER])));
    }
    if (url.startsWith('/api/vendor/approvals/pending/customer/')) {
      calls.lookups += 1;
      if (options.lookupFails) return Promise.resolve(response({ error: 'unavailable' }, 503));
      return Promise.resolve(requested
        ? response({ id: 'approval-1', status: 'Pending', rowVersion: 'AQIDBAUG' })
        : response({ status: 'None' }));
    }
    if (url === '/api/vendor/approvals/status-change' && init?.method === 'POST') {
      calls.statusChange += 1;
      requested = true;
      return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
    }
    if (url.endsWith('/decision') && init?.method === 'POST') {
      calls.decisions.push(url);
      // The first decision does not commit, so the approval stays Pending across the navigation.
      return calls.decisions.length === 1
        ? Promise.resolve(response({ error: 'decision_unavailable' }, 503))
        : Promise.resolve(response({ id: 'approval-1', status: 'Approved' }));
    }
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return { fetchMock, calls };
}

function navItem(name: string): HTMLElement {
  const nav = screen.getByRole('navigation', { name: 'منوی اصلی' });
  return within(nav).getByRole('button', { name });
}

async function openCustomerStatusDialog(name = 'نمونه', action = 'غیرفعال‌کردن مشتری') {
  fireEvent.click(await screen.findByRole('button', { name: `عملیات مشتری ${name}` }));
  const menu = await screen.findByRole('menu', { name: `عملیات مشتری ${name}` });
  fireEvent.click(within(menu).getByRole('menuitem', { name: action }));
  return screen.findByRole('dialog', { name: action });
}

/** Clicks the dialog action once the opening lookup has settled (the button starts disabled). */
async function clickDialogAction(container: HTMLElement, name: string) {
  const button = await within(container).findByRole('button', { name });
  await vi.waitFor(() => expect(button).toBeEnabled());
  fireEvent.click(button);
}

beforeEach(() => {
  window.history.replaceState(null, '', '/');
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
  window.history.replaceState(null, '', '/');
});

describe('customer status approval across a real unmount', () => {
  // The lazy pages are loaded up front: compiling them on a busy CI runner can outlast any query timeout.
  beforeAll(async () => {
    await Promise.all([import('./QuickInstall'), import('./BusinessLists')]);
  }, 120_000);

  it('recovers the Pending approval of the server after leaving and re-entering the business pages', async () => {
    const api = installApi();
    render(<App />);

    // 1–3. The operator opens customer A, requests the suspension and the approval stays Pending:
    // the decision call fails, so the server keeps the request undecided.
    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    const dialog = await openCustomerStatusDialog();
    await clickDialogAction(dialog, 'غیرفعال‌کردن مشتری');
    expect(await within(dialog).findByText(/تصمیم‌گیری انجام نشد/)).toBeInTheDocument();
    expect(api.calls.statusChange).toBe(1);
    expect(api.calls.decisions).toEqual(['/api/vendor/approvals/approval-1/decision']);

    // 4. The dialog closes.
    fireEvent.click(within(dialog).getByRole('button', { name: 'انصراف' }));
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument());

    // 5–6. The operator leaves the business sections: `App` stops rendering `BusinessLists`, so the
    // page (and the approval it retained in memory) is really unmounted.
    fireEvent.click(navItem('نصب سریع'));
    expect(await screen.findByRole('form', { name: 'نصب سریع' })).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'مشتریان تجاری' })).not.toBeInTheDocument();
    expect(screen.queryByText('C-001')).not.toBeInTheDocument();

    // 7–9. Back on the customers page — a fresh mount, with no retained approval in memory — the same
    // customer is opened again.
    fireEvent.click(navItem('مشتریان تجاری'));
    expect(await screen.findByRole('heading', { name: 'مشتریان تجاری' })).toBeInTheDocument();
    const reopened = await openCustomerStatusDialog();

    // 10. The opening lookup finds the Pending approval of the server and the dialog continues it.
    expect(await within(reopened).findByText(/همان درخواست ادامه داده می‌شود/)).toBeInTheDocument();
    expect(await within(reopened).findByRole('button', { name: 'تصمیم دوباره همین درخواست' })).toBeInTheDocument();

    // 11. No second request was created by remounting or by opening the dialog.
    expect(api.calls.statusChange).toBe(1);

    // 12. The decision of the recovered approval is the one that is decided.
    await clickDialogAction(reopened, 'تصمیم دوباره همین درخواست');
    await waitFor(() => expect(api.calls.decisions).toHaveLength(2));
    expect(api.calls.decisions).toEqual([
      '/api/vendor/approvals/approval-1/decision',
      '/api/vendor/approvals/approval-1/decision',
    ]);
    expect(api.calls.statusChange).toBe(1);
    expect(await screen.findByText(/تغییر کرد و در ممیزی ثبت شد/)).toBeInTheDocument();
  });

  it('never creates a request while the lookup of an opened dialog is unproven', async () => {
    const api = installApi({ lookupFails: true });
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    const dialog = await openCustomerStatusDialog();

    // The lookup failed: the dialog offers only a re-check, never the creation of a request.
    expect(await within(dialog).findByText(/وضعیت درخواست نامشخص است/)).toBeInTheDocument();
    const recheck = await within(dialog).findByRole('button', { name: 'بررسی وضعیت درخواست' });
    await vi.waitFor(() => expect(recheck).toBeEnabled());
    fireEvent.click(recheck);
    await waitFor(() => expect(api.calls.lookups).toBeGreaterThanOrEqual(2));

    expect(api.calls.statusChange).toBe(0);
    expect(api.calls.decisions).toEqual([]);
    expect(within(dialog).queryByRole('button', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
  });
});
