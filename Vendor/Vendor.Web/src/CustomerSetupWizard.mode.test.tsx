import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { CustomerSetupWizard } from './CustomerSetupWizard';
import { CustomerForm } from './CustomerForm';
import { SETUP_MODE_STORAGE_KEY } from '@/lib/setupMode';
import type { SetupResponse } from '@/lib/customerSetup';

beforeAll(async () => {
  await Promise.all([
    import('./CustomerForm'), import('./ContractForm'), import('./LicenseForm'),
    import('./InstallationForm'), import('./ProvisioningForm'),
  ]);
}, 30_000);

afterEach(() => {
  cleanup();
  window.localStorage.clear();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

const permissions = [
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

function mockFetch(current: SetupResponse) {
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
    if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
      const body = JSON.parse(String(init.body)) as Partial<SetupResponse>;
      return Promise.resolve(response({ ...current, ...body, rowVersion: 'Ag==' }));
    }
    if (url === '/api/vendor/customer-setups/setup-1') return Promise.resolve(response(current));
    if (url === '/api/vendor/customers/customer-1') {
      return Promise.resolve(response({ id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'شرکت نمونه', displayName: 'نمونه', rowVersion: 'Ag==' }));
    }
    if (url.includes('?customerId=')) return Promise.resolve(response(emptyPage));
    return Promise.resolve(response({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

const modeGroup = () => screen.getByRole('group', { name: 'حالت راه‌اندازی' });

describe('Quick / Advanced setup mode (PR-D)', () => {
  it('defaults to Quick, shows a compact optional contract card and does not call any new endpoint', async () => {
    const fetchMock = mockFetch(setup());
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();

    expect(within(modeGroup()).getByRole('button', { name: 'سریع' })).toHaveAttribute('aria-pressed', 'true');
    expect(within(modeGroup()).getByRole('button', { name: 'پیشرفته' })).toHaveAttribute('aria-pressed', 'false');
    expect(screen.getByTestId('quick-contract-card')).toBeInTheDocument();
    expect(screen.queryByLabelText('شماره قرارداد')).toBeNull();

    // No request was made because of the mode itself; nothing was persisted server-side.
    const writes = fetchMock.mock.calls.filter(([, init]) => init?.method && init.method !== 'GET');
    expect(writes).toHaveLength(0);
  });

  it('Advanced shows the full contract step, and the choice is a literal, non-personal browser value', async () => {
    mockFetch(setup());
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByTestId('quick-contract-card');

    fireEvent.click(within(modeGroup()).getByRole('button', { name: 'پیشرفته' }));
    expect(await screen.findByLabelText('شماره قرارداد')).toBeInTheDocument();
    expect(screen.queryByTestId('quick-contract-card')).toBeNull();
    expect(window.localStorage.getItem(SETUP_MODE_STORAGE_KEY)).toBe('advanced');
    expect(window.localStorage.length).toBe(1);
  });

  it('Quick can still reveal the contract form with one explicit click', async () => {
    mockFetch(setup());
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'افزودن یا اتصال قرارداد' }));
    expect(await screen.findByLabelText('شماره قرارداد')).toBeInTheDocument();
  });

  it('skipping the contract in Quick uses the existing guarded save (only an explicit click)', async () => {
    const fetchMock = mockFetch(setup());
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'ادامه بدون قرارداد' }));

    await waitFor(() => {
      const put = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT');
      expect(put).toBeDefined();
      expect(JSON.parse(String(put![1]!.body))).toMatchObject({ contractSkipped: true, contractId: null, currentStep: 3 });
    });
  });

  it('keeps issuance and provisioning steps mandatory and reachable in both modes', async () => {
    for (const mode of ['quick', 'advanced'] as const) {
      window.localStorage.setItem(SETUP_MODE_STORAGE_KEY, mode);
      mockFetch(setup({ currentStep: 5, verifiedSteps: [1, 2, 3, 4] }));
      render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
      expect(await screen.findByRole('heading', { name: /^مرحلهٔ ۵:/ })).toBeInTheDocument();
      const stepper = screen.getByRole('navigation', { name: /مراحل/ });
      expect(within(stepper).getAllByRole('button')).toHaveLength(8);
      expect(screen.getByRole('button', { name: /ذخیره و ادامه$/ })).toBeInTheDocument();
      cleanup();
    }
  });

  it('outside the wizard the PR-C disclosure behaviour is unchanged', () => {
    // Outside the wizard (no mode) the PR-C behaviour is unchanged: collapsed with a toggle.
    render(<CustomerForm onCancel={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByRole('button', { name: /اطلاعات تکمیلی/ })).toHaveAttribute('aria-expanded', 'false');
  });

  it('mode switch never discards typed optional values (customer step)', async () => {
    mockFetch(setup({ currentStep: 1, verifiedSteps: [] }));
    render(<CustomerSetupWizard permissions={permissions} onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۱: مشتری' })).toBeInTheDocument();

    // Quick: the optional block is not displayed.
    expect(screen.queryByRole('button', { name: /اطلاعات تکمیلی/ })).toBeNull();
    fireEvent.click(within(modeGroup()).getByRole('button', { name: 'پیشرفته' }));
    const toggle = await screen.findByRole('button', { name: /اطلاعات تکمیلی/ });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');

    const email = screen.getByLabelText(/^ایمیل( \(اختیاری\))?$/);
    fireEvent.change(email, { target: { value: 'a@example.com' } });
    fireEvent.click(within(modeGroup()).getByRole('button', { name: 'سریع' }));
    expect(screen.queryByRole('button', { name: /اطلاعات تکمیلی/ })).toBeNull();
    fireEvent.click(within(modeGroup()).getByRole('button', { name: 'پیشرفته' }));
    expect(await screen.findByLabelText(/^ایمیل( \(اختیاری\))?$/)).toHaveValue('a@example.com');
  });

  it('keeps the pending contract-link retry visible after switching to Quick', async () => {
    const base = mockFetch(setup());
    const inner = base.getMockImplementation()!;
    base.mockImplementation((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/vendor/contracts/' && init?.method === 'POST') return Promise.resolve(response({ id: 'contract-9', rowVersion: 'AQ==' }, 201));
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return Promise.resolve(response({ error: 'server_error' }, 500));
      return inner(input, init);
    });
    window.localStorage.setItem(SETUP_MODE_STORAGE_KEY, 'advanced');
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    fireEvent.change(await screen.findByLabelText('شماره قرارداد'), { target: { value: 'CTR-9' } });
    fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1405/08/05' } });
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'ارز قرارداد' })).toHaveValue('IRR'));
    fireEvent.click(await screen.findByRole('button', { name: 'ثبت قرارداد و ادامه' }));
    expect(await screen.findByText('قرارداد ثبت شد اما به راه‌اندازی متصل نشد')).toBeInTheDocument();

    fireEvent.click(within(modeGroup()).getByRole('button', { name: 'سریع' }));
    // The created record awaits link recovery: its retry action must stay reachable, not the compact card.
    expect(screen.getByRole('button', { name: 'تلاش دوباره برای اتصال' })).toBeInTheDocument();
    expect(screen.queryByTestId('quick-contract-card')).toBeNull();
  }, 30_000);
});
