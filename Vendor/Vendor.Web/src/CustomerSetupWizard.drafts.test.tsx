import { beforeAll, describe, expect, it, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { CustomerSetupWizard } from './CustomerSetupWizard';
import type { SetupResponse } from '@/lib/customerSetup';

// The wizard lazy-loads each step form; loading them once keeps cold transform time out of the tests.
beforeAll(async () => {
  await Promise.all([
    import('./CustomerForm'), import('./ContractForm'), import('./LicenseForm'),
    import('./InstallationForm'), import('./ProvisioningForm'),
  ]);
}, 30_000);

// These flows cover the full forms (contract step included): Advanced mode. Quick mode has its own tests.
beforeEach(() => { window.localStorage.setItem('vendor.setup.mode', 'advanced'); });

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
    id: 'setup-1', customerId: 'customer-1', status: 'InProgress', currentStep: 2, contractSkipped: false,
    verifiedSteps: [1], contractId: null, licenseId: null, installationId: null, provisioningRequestId: null,
    softwareStatus: 'InProgress', createdAtUtc: '2026-12-01T08:00:00Z', updatedAtUtc: '2026-12-01T08:00:00Z',
    completedAtUtc: null, rowVersion: 'AQ==', ...over,
  };
}

type Handler = (url: string, init?: RequestInit) => ReturnType<typeof response> | undefined;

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

function unsavedDialog() {
  return screen.getByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
}

describe('setup wizard draft retention and unsaved-changes guard (PR-C)', () => {
  it('warns before every step change with unsaved edits and restores the typed values on return', async () => {
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
        return response(setup({ currentStep: 3 }));
      }
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 2 }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();

    fireEvent.change(await screen.findByLabelText('شماره قرارداد'), { target: { value: 'CTR-DRAFT' } });

    // «ذخیره و ادامه» moves to the next step, so it must warn while the form is unsaved.
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));
    const first = unsavedDialog();
    expect(within(first).getByText(/مقادیر فرم هنگام جابه‌جایی میان مراحل حفظ می‌شود/)).toBeInTheDocument();

    // Staying keeps the step and the typed value untouched.
    fireEvent.click(within(first).getByRole('button', { name: 'ماندن و بررسی' }));
    expect(screen.getByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(screen.getByLabelText('شماره قرارداد')).toHaveValue('CTR-DRAFT');

    // Confirming performs the step save and moves on.
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));
    fireEvent.click(within(unsavedDialog()).getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();

    // Coming back is still a guarded step change (the draft is unsaved) and the values survive.
    fireEvent.click(screen.getByRole('button', { name: /بازگشت$/ }));
    fireEvent.click(within(unsavedDialog()).getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(await screen.findByLabelText('شماره قرارداد')).toHaveValue('CTR-DRAFT');
  });

  it('moves between clean steps without any confirmation dialog', async () => {
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
        return response(setup({ currentStep: 3 }));
      }
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 3, verifiedSteps: [1, 2] }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /بازگشت$/ }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(screen.queryByRole('dialog', { name: 'تغییرات ذخیره‌نشده' })).not.toBeInTheDocument();
  });

  it('warns before saving for later when the retained drafts are unsaved, and never exits without confirmation', async () => {
    const onExit = vi.fn();
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
        return response(setup({ currentStep: 2 }));
      }
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 2 }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={onExit} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();

    fireEvent.change(await screen.findByLabelText('شماره قرارداد'), { target: { value: 'CTR-DRAFT' } });
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه بعداً/ }));

    const dialog = unsavedDialog();
    expect(within(dialog).getByText(/با ترک این بخش/)).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'ماندن و بررسی' }));
    expect(onExit).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه بعداً/ }));
    fireEvent.click(within(unsavedDialog()).getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));
    await waitFor(() => expect(onExit).toHaveBeenCalledOnce());
    expect(screen.getByLabelText('شماره قرارداد')).toHaveValue('CTR-DRAFT');
  });
});
