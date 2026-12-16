import { beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { CustomerSetupWizard } from './CustomerSetupWizard';
import type { SetupResponse } from '@/lib/customerSetup';

/**
 * Bootstrap lifetime of the setup wizard. The shell writes the ids of a freshly created setup into
 * the URL; that changes this component's props without the operator changing anything. These tests
 * pin the rule: URL bookkeeping must never re-read and re-apply older server state, while a genuine
 * change of target must load the new setup (and ignore a late answer for the abandoned one).
 */
const allPermissions = [
  'vendor.customers.read', 'vendor.customers.manage', 'vendor.contracts.read', 'vendor.contracts.manage',
  'vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue', 'vendor.installations.read',
  'vendor.installations.manage', 'vendor.approvals.read', 'vendor.approvals.request',
];

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const emptyPage = { items: [], page: 1, pageSize: 100, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false };

function setup(over: Partial<SetupResponse> = {}): SetupResponse {
  return {
    id: 'setup-1', customerId: 'customer-1', status: 'InProgress', currentStep: 1, contractSkipped: false,
    verifiedSteps: [1], contractId: null, licenseId: null, installationId: null, provisioningRequestId: null,
    softwareStatus: 'InProgress', createdAtUtc: '2026-12-01T08:00:00Z', updatedAtUtc: '2026-12-01T08:00:00Z',
    completedAtUtc: null, rowVersion: 'AQ==', ...over,
  };
}

beforeAll(async () => {
  await Promise.all([
    import('./CustomerForm'), import('./ContractForm'), import('./LicenseForm'),
    import('./InstallationForm'), import('./ProvisioningForm'),
  ]);
}, 30_000);

beforeEach(() => { window.localStorage.setItem('vendor.setup.mode', 'advanced'); });

type Handler = (url: string, init?: RequestInit) => ReturnType<typeof response> | Promise<ReturnType<typeof response>> | undefined;

function mockFetch(handler: Handler) {
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const handled = handler(url, init);
    if (handled) return Promise.resolve(handled);
    if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
    if (url.startsWith('/api/vendor/license-defaults')) {
      return Promise.resolve(response({
        products: [{ code: 'FARANOU-BASE', name: 'فرانو — نسخه پایه' }],
        resolvedProductCode: 'FARANOU-BASE', resolutionSource: 'catalog-default',
        plan: { code: 'standard', label: 'پایه', defaultMaxCompanies: 1, maxCompaniesCeiling: 100, defaultMaxUsers: 10, maxUsersCeiling: 1_000_000 },
        plans: [{ code: 'standard', label: 'پایه', defaultMaxCompanies: 1, maxCompaniesCeiling: 100, defaultMaxUsers: 10, maxUsersCeiling: 1_000_000 }],
      }));
    }
    if (url === '/api/vendor/customers/customer-1') {
      return Promise.resolve(response({ id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'شرکت نمونه', displayName: 'نمونه', rowVersion: 'Ag==' }));
    }
    if (url.includes('?customerId=')) return Promise.resolve(response(emptyPage));
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function callsTo(fetchMock: ReturnType<typeof mockFetch>, urlPart: string, method?: string) {
  // fetch() omits `method` entirely for GET.
  return fetchMock.mock.calls.filter(([url, init]) =>
    String(url).includes(urlPart) && (!method || (init?.method ?? 'GET') === method));
}

function mutationBodies(fetchMock: ReturnType<typeof mockFetch>, method: string, urlPart: string) {
  return callsTo(fetchMock, urlPart, method).map(([, init]) => JSON.parse(String(init?.body)));
}

function deferred<T>() {
  let resolve!: (value: T) => void;
  const promise = new Promise<T>(done => { resolve = done; });
  return { promise, resolve };
}

describe('Customer setup wizard bootstrap', () => {
  it('keeps the newest progress when the shell publishes the ids of the setup it just created', async () => {
    const saveResponse = deferred<ReturnType<typeof response>>();
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups' && init?.method === 'POST') {
        return response(setup({ currentStep: 1, rowVersion: 'AQ==' }));
      }
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return saveResponse.promise;
      // A bootstrap GET for the same setup would replay step 1 / rowVersion AQ== and undo the save.
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 1, rowVersion: 'AQ==' }));
      return undefined;
    });

    const { rerender } = render(
      <CustomerSetupWizard permissions={allPermissions} customerId="customer-1" onExit={vi.fn()} />,
    );
    // The wizard created the setup for the customer; the operator starts persisting step 2.
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۱: مشتری' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));
    await waitFor(() => expect(callsTo(fetchMock, '/api/vendor/customer-setups', 'PUT')).toHaveLength(1));

    // The shell now writes the created ids into the URL, so the props change mid-save.
    rerender(
      <CustomerSetupWizard permissions={allPermissions} customerId="customer-1" setupId="setup-1" onExit={vi.fn()} />,
    );

    // 4 + 5 + 6: no second bootstrap, and the successful save is applied as the newest state.
    saveResponse.resolve(response(setup({ currentStep: 2, rowVersion: 'Aw==' })));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(callsTo(fetchMock, '/api/vendor/customer-setups/setup-1', 'GET')).toHaveLength(0);

    // 6: the next save carries the RowVersion of the successful save, not the pre-save one.
    fireEvent.click(screen.getByRole('button', { name: /ادامه بدون قرارداد/ }));
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')).toHaveLength(2));
    expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')[1]).toMatchObject({ rowVersion: 'Aw==' });
  });

  it('loads the new setup when the target really changes and keeps its own state', async () => {
    const fetchMock = mockFetch(url => {
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ id: 'setup-1', currentStep: 3, verifiedSteps: [1, 2], contractSkipped: true }));
      if (url === '/api/vendor/customer-setups/setup-2') return response(setup({ id: 'setup-2', customerId: 'customer-2', currentStep: 5, verifiedSteps: [1, 2, 3, 4] }));
      return undefined;
    });

    const { rerender } = render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();

    rerender(<CustomerSetupWizard permissions={allPermissions} setupId="setup-2" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۵: بازبینی و صدور مجوز' })).toBeInTheDocument();
    expect(callsTo(fetchMock, '/api/vendor/customer-setups/setup-2', 'GET')).toHaveLength(1);
  });

  it('ignores the late answer of an abandoned target', async () => {
    const abandoned = deferred<ReturnType<typeof response>>();
    mockFetch(url => {
      if (url === '/api/vendor/customer-setups/setup-slow') return abandoned.promise;
      if (url === '/api/vendor/customer-setups/setup-fast') return response(setup({ id: 'setup-fast', customerId: 'customer-fast', currentStep: 5, verifiedSteps: [1, 2, 3, 4] }));
      return undefined;
    });

    const { rerender } = render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-slow" onExit={vi.fn()} />);
    rerender(<CustomerSetupWizard permissions={allPermissions} setupId="setup-fast" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۵: بازبینی و صدور مجوز' })).toBeInTheDocument();

    // The first, slow request finally answers with step 8: it must not replace the visible target.
    abandoned.resolve(response(setup({ id: 'setup-slow', customerId: 'customer-slow', currentStep: 8, verifiedSteps: [1, 2, 3, 4, 5, 6, 7] })));
    await waitFor(() => expect(screen.getByRole('heading', { name: 'مرحلهٔ ۵: بازبینی و صدور مجوز' })).toBeInTheDocument());
    expect(screen.queryByRole('heading', { name: 'مرحلهٔ ۸: نصب مجوز و اتمام' })).not.toBeInTheDocument();
  });
});
