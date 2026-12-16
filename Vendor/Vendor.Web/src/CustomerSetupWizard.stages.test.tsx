import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { CustomerSetupWizard } from './CustomerSetupWizard';

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const allPermissions = [
  'vendor.customers.read', 'vendor.customers.manage',
  'vendor.contracts.read', 'vendor.contracts.manage',
  'vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue',
  'vendor.installations.read', 'vendor.installations.manage',
  'vendor.approvals.request', 'vendor.approvals.review',
];

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const emptyPage = { items: [], page: 1, pageSize: 100, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false };

function baseSetup(overrides: Record<string, unknown> = {}) {
  return {
    id: 'setup-1', customerId: 'customer-1', status: 'InProgress', currentStep: 1, contractSkipped: false,
    verifiedSteps: [1], contractId: null, licenseId: null, installationId: null, provisioningRequestId: null,
    softwareStatus: 'InProgress', createdAtUtc: '2026-12-01T10:00:00Z', updatedAtUtc: '2026-12-01T10:00:00Z',
    completedAtUtc: null, rowVersion: 'AQ==', ...overrides,
  };
}

describe('CustomerSetupWizard 5-stage framing, regression alert, and safe auto-bind', () => {
  it('renders the 5 executive stages over the 8 server-verified D-127 steps and flags regressed steps', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/customer-setups/setup-1') {
        return Promise.resolve(response(baseSetup({ currentStep: 6, verifiedSteps: [1, 2, 3, 4], contractSkipped: true })));
      }
      if (url.startsWith('/api/vendor/customers/customer-1')) {
        return Promise.resolve(response({ id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'نمونه', displayName: 'نمونه', status: 'Active' }));
      }
      return Promise.resolve(response(emptyPage));
    }));

    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);

    const stageList = await screen.findByRole('list', { name: 'مراحل کلی راه‌اندازی (۵ مرحلهٔ اجرایی)' });
    expect(within(stageList).getAllByRole('listitem')).toHaveLength(5);
    expect(within(stageList).getByText('بازبینی و صدور').closest('li')).toHaveAttribute('data-state', 'needs-fix');
    expect(screen.getByRole('button', { name: 'رفتن به مرحلهٔ ۵' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'رفتن به مرحلهٔ ۵' }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۵: بازبینی و صدور مجوز' })).toBeInTheDocument();
  });

  it('offers one-click auto-bind ONLY for an unassigned Draft v1/v2 license and preserves existing payload fields', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/customer-setups/setup-1') {
        return Promise.resolve(response(baseSetup({
          currentStep: 4, verifiedSteps: [1, 3, 4], licenseId: 'lic-1', installationId: 'inst-1',
        })));
      }
      if (url === '/api/vendor/licenses/lic-1' && !init?.method) {
        return Promise.resolve(response({
          id: 'lic-1', customerId: 'customer-1', contractId: null, installationId: null,
          licenseNumber: 'LIC-0001', productCode: 'faranou-accounting', licenseKind: 'term',
          maxCompanies: 2, subsystems: ['finance', 'sales'], graceDays: 15,
          validFromUtc: '2026-12-01T00:00:00Z', validUntilUtc: '2027-12-01T00:00:00Z',
          status: 'Draft', rowVersion: 'BQ==',
        }));
      }
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-bind' }));
      if (url === '/api/vendor/licenses/lic-1' && init?.method === 'PUT') {
        return Promise.resolve(response({ id: 'lic-1', rowVersion: 'Bg==' }));
      }
      if (url.startsWith('/api/vendor/customers/customer-1')) {
        return Promise.resolve(response({ id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'نمونه', displayName: 'نمونه', status: 'Active' }));
      }
      return Promise.resolve(response(emptyPage));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);

    const bindBtn = await screen.findByRole('button', { name: 'اتصال خودکار به این نصب' });
    fireEvent.click(bindBtn);

    await waitFor(() => expect(fetchMock).toHaveBeenCalledWith(
      '/api/vendor/licenses/lic-1',
      expect.objectContaining({
        method: 'PUT',
        body: expect.stringContaining('"installationId":"inst-1"'),
      }),
    ));
    const putCall = fetchMock.mock.calls.find(([url, init]) => url === '/api/vendor/licenses/lic-1' && init?.method === 'PUT');
    const parsed = JSON.parse(String(putCall?.[1]?.body));
    expect(parsed.subsystems).toEqual(['finance', 'sales']);
    expect(parsed.maxCompanies).toBe(2);
    expect(parsed.graceDays).toBe(15);
    expect(parsed.rowVersion).toBe('BQ==');
  });
});
