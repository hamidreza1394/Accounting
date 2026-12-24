import { beforeAll, describe, expect, it, vi, beforeEach } from 'vitest';
import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { CustomerSetupWizard } from './CustomerSetupWizard';
import type { SetupResponse } from '@/lib/customerSetup';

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

// The wizard lazy-loads each step form. Loading them once here keeps cold module transform time on slow CI
// runners out of the first test that reaches a given step; every assertion and timeout stays unchanged.
beforeAll(async () => {
  await Promise.all([
    import('./CustomerForm'), import('./ContractForm'), import('./LicenseForm'),
    import('./InstallationForm'), import('./ProvisioningForm'),
  ]);
}, 30_000);

// These flows cover the full forms (contract step included): Advanced mode. Quick mode has its own tests.
beforeEach(() => { window.localStorage.setItem('vendor.setup.mode', 'advanced'); });

type Handler = (url: string, init?: RequestInit) => ReturnType<typeof response> | undefined;

/** Routes fetch calls; unmatched list/detail calls get safe empty answers so each test states only what matters. */
function mockFetch(handler: Handler) {
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const handled = handler(url, init);
    if (handled) return Promise.resolve(handled);
    if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
    if (url.startsWith('/api/vendor/license-defaults')) {
      return Promise.resolve(response({
        products: [{ code: 'FARANOU-BASE', name: 'فرانو — نسخه پایه' }, { code: 'FARANOU-PRO', name: 'فرانو — نسخه حرفه‌ای' }],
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

function mutationBodies(fetchMock: ReturnType<typeof mockFetch>, method: string, urlPart: string) {
  return fetchMock.mock.calls
    .filter(([url, init]) => String(url).includes(urlPart) && init?.method === method)
    .map(([, init]) => JSON.parse(String(init?.body)));
}

function stepButton(step: string) {
  return screen.getByRole('button', { name: new RegExp(`^مرحلهٔ ${step}:`) });
}

describe('Customer setup wizard', () => {
  it('resumes an InProgress setup by id at the server current step and shows server-verified states', async () => {
    mockFetch(url => url === '/api/vendor/customer-setups/setup-1'
      ? response(setup({ currentStep: 3, verifiedSteps: [1, 2], contractSkipped: true })) : undefined);
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);

    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();
    expect(stepButton('۱')).toHaveAccessibleName(/تأییدشده در سرور/);
    // contractSkipped=true: the server also lists step 2 as verified, but an explicit skip is shown as skipped, never verified
    expect(stepButton('۲')).toHaveAccessibleName(/بدون قرارداد/);
    expect(stepButton('۲')).not.toHaveAccessibleName(/تأییدشده در سرور/);
    expect(stepButton('۳')).toHaveAttribute('aria-current', 'step');
    expect(stepButton('۴')).toBeDisabled();
    expect(screen.getByRole('progressbar', { name: 'پیشرفت راه‌اندازی مشتری' })).toHaveAttribute('aria-valuenow', '14');
    expect(await screen.findByText('راه‌اندازی CUS-0001 — نمونه')).toBeInTheDocument();
  });

  it('keeps the header, stepper and action footer in persistent sticky regions and keeps the footer buttons usable', async () => {
    mockFetch(url => url === '/api/vendor/customer-setups/setup-1'
      ? response(setup({ currentStep: 1, verifiedSteps: [1] })) : undefined);
    const { container } = render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۱: مشتری' });

    const chrome = container.querySelector('.vw-setup-chrome');
    expect(chrome).not.toBeNull();
    expect(within(chrome as HTMLElement).getByRole('heading', { level: 1 })).toBeInTheDocument();
    expect(within(chrome as HTMLElement).getByRole('navigation', { name: 'مراحل راه‌اندازی مشتری' })).toBeInTheDocument();
    expect(within(chrome as HTMLElement).getByRole('progressbar', { name: 'پیشرفت راه‌اندازی مشتری' })).toBeInTheDocument();

    const footer = container.querySelector('.vw-setup-footer.fn-form-actions') as HTMLElement;
    expect(footer).not.toBeNull();
    // First step: nothing to go back to; the save buttons stay reachable.
    expect(within(footer).getByRole('button', { name: /بازگشت/ })).toBeDisabled();
    expect(within(footer).getByRole('button', { name: /ذخیره و ادامه$/ })).toBeEnabled();
    expect(container.querySelector('.vw-setup')).toHaveClass('vw-setup-has-footer');
    // The step card must not clip sticky descendants.
    expect(container.querySelector('.vw-setup-body')).toHaveClass('overflow-visible');
  });

  it('hides the forward button on the last step but keeps back and save-for-later in the footer', async () => {
    mockFetch(url => url === '/api/vendor/customer-setups/setup-1'
      ? response(setup({ currentStep: 8, verifiedSteps: [1, 2, 3, 4, 5, 6, 7] })) : undefined);
    const { container } = render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: /^مرحلهٔ ۸:/ });
    const footer = container.querySelector('.vw-setup-footer') as HTMLElement;
    expect(within(footer).queryByRole('button', { name: /ذخیره و ادامه$/ })).toBeNull();
    expect(within(footer).getByRole('button', { name: /بازگشت/ })).toBeEnabled();
    expect(within(footer).getByRole('button', { name: /ذخیره و ادامه بعداً/ })).toBeEnabled();
  });

  it('resumes the open setup of a customer from the list endpoint instead of creating another one', async () => {
    const fetchMock = mockFetch(url => url === '/api/vendor/customer-setups?customerId=customer-1&status=InProgress'
      ? response({ ...emptyPage, items: [setup({ currentStep: 2 })], totalCount: 1 }) : undefined);
    render(<CustomerSetupWizard permissions={allPermissions} customerId="customer-1" onExit={vi.fn()} />);

    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(screen.getByText('راه‌اندازی باز این مشتری ادامه داده شد.')).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'POST', '/api/vendor/customer-setups')).toHaveLength(0);
  });

  it('follows setup_in_progress to the existing setup when starting for a customer', async () => {
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups?customerId=customer-1&status=InProgress') return response(emptyPage);
      if (url === '/api/vendor/customer-setups' && init?.method === 'POST') return response({ error: 'setup_in_progress', setupId: 'setup-9' }, 409);
      if (url === '/api/vendor/customer-setups/setup-9') return response(setup({ id: 'setup-9', currentStep: 4, verifiedSteps: [1, 3] }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} customerId="customer-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۴: نصب' })).toBeInTheDocument();
    expect(screen.getByText('برای این مشتری یک راه‌اندازی باز وجود داشت؛ همان ادامه داده می‌شود.')).toBeInTheDocument();
  });

  it('saves and continues with the current RowVersion and navigates back locally without saving', async () => {
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return response(setup({ currentStep: 2, rowVersion: 'Aw==' }));
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup());
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۱: مشتری' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')).toEqual([{
      currentStep: 2, contractSkipped: false, contractId: null, licenseId: null, installationId: null,
      provisioningRequestId: null, rowVersion: 'AQ==',
    }]);

    fireEvent.click(screen.getByRole('button', { name: /بازگشت$/ }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۱: مشتری' })).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')).toHaveLength(1);
  });

  it('skips the optional contract step explicitly', async () => {
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
        return response(setup({ currentStep: 3, contractSkipped: true, verifiedSteps: [1, 2] }));
      }
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 2 }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'ادامه بدون قرارداد' }));

    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')[0]).toMatchObject({ contractSkipped: true, contractId: null, currentStep: 3 });
  });

  it('carries a re-linked setup contract into the retained license draft instead of the stale one (#12)', async () => {
    const contractRows = [
      { id: 'contract-a', customerId: 'customer-1', contractNumber: 'CTR-A', status: 'Draft' },
      { id: 'contract-b', customerId: 'customer-1', contractNumber: 'CTR-B', status: 'Draft' },
    ];
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as { contractId?: string | null };
        if (body.contractId === 'contract-a') {
          return response(setup({ currentStep: 3, contractId: 'contract-a', verifiedSteps: [1, 2] }));
        }
        if (body.contractId === 'contract-b') {
          return response(setup({ currentStep: 3, contractId: 'contract-b', verifiedSteps: [1, 2] }));
        }
        return response(setup({ currentStep: 2 }));
      }
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 2 }));
      if (url.startsWith('/api/vendor/contracts/?')) return response({ ...emptyPage, items: contractRows });
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();

    // Link the first contract through the existing-records mode.
    fireEvent.click(screen.getByRole('radio', { name: 'انتخاب از موارد موجود' }));
    const linkSelect = await screen.findByRole('combobox', { name: 'قرارداد موجود این مشتری' });
    await waitFor(() => expect(screen.getByRole('option', { name: 'CTR-A (پیش‌نویس)' })).toBeInTheDocument());
    fireEvent.change(linkSelect, { target: { value: 'contract-a' } });
    fireEvent.click(screen.getByRole('button', { name: 'اتصال به راه‌اندازی' }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();

    // Visit step 3 so the license form publishes its create draft (contractId = contract-a).
    const firstContractSelect = await screen.findByRole('combobox', { name: 'قرارداد مرتبط (اختیاری)' });
    await waitFor(() => expect(firstContractSelect).toHaveValue('contract-a'));

    // Go back and re-link a different contract; the retained draft must follow the setup.
    fireEvent.click(screen.getByRole('button', { name: /بازگشت$/ }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    const relinkSelect = await screen.findByRole('combobox', { name: 'قرارداد موجود این مشتری' });
    await waitFor(() => expect(relinkSelect).toHaveValue('contract-a'));
    fireEvent.change(relinkSelect, { target: { value: 'contract-b' } });
    fireEvent.click(screen.getByRole('button', { name: 'اتصال به راه‌اندازی' }));

    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();
    const restoredSelect = await screen.findByRole('combobox', { name: 'قرارداد مرتبط (اختیاری)' });
    await waitFor(() => expect(restoredSelect).toHaveValue('contract-b'));
  });

  it('never marks steps 5–8 complete or enables completion without server verification', async () => {
    mockFetch(url => {
      if (url === '/api/vendor/customer-setups/setup-1') {
        return response(setup({ currentStep: 8, verifiedSteps: [1, 2, 3, 4], contractSkipped: true,
          licenseId: 'license-1', installationId: 'installation-1', provisioningRequestId: 'prov-1' }));
      }
      // Even a client-visible "Confirmed" provisioning row must not mark the step as verified.
      if (url.startsWith('/api/vendor/provisioning-requests?customerId=customer-1')) {
        return response({ ...emptyPage, totalCount: 1, items: [{ id: 'prov-1', customerId: 'customer-1', installationId: 'installation-1',
          requestId: 'REQ-1', status: 'Confirmed', createdAtUtc: '2026-12-01T08:00:00Z' }] });
      }
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);

    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۸: نصب مجوز و اتمام' })).toBeInTheDocument();
    for (const step of ['۵', '۶', '۷', '۸']) expect(stepButton(step)).not.toHaveAccessibleName(/تأییدشده در سرور/);
    expect(screen.getByRole('button', { name: /تکمیل راه‌اندازی/ })).toBeDisabled();
    expect(screen.getByText('مرحلهٔ ۸ هنوز در سرور تأیید نشده است؛ دکمهٔ تکمیل غیرفعال است.')).toBeInTheDocument();
    const states = screen.getByRole('list', { name: 'وضعیت مراحل ۶ تا ۸ از سرور' });
    expect(within(states).getAllByText(/تأیید نشده/)).toHaveLength(3);
    expect(await screen.findByText('متصل به این راه‌اندازی')).toBeInTheDocument();
  });

  it('shows setup_step_not_satisfied in Persian when completion is rejected', async () => {
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1/complete' && init?.method === 'POST') return response({ error: 'setup_step_not_satisfied' }, 409);
      if (url === '/api/vendor/customer-setups/setup-1') {
        return response(setup({ currentStep: 8, verifiedSteps: [1, 2, 3, 4, 5, 6, 7, 8], installationId: 'installation-1' }));
      }
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    const complete = await screen.findByRole('button', { name: /تکمیل راه‌اندازی/ });
    expect(complete).toBeEnabled();
    fireEvent.click(complete);
    expect(await screen.findByText(/مرحلهٔ حیاتی قبلی هنوز در سرور تأیید نشده است/)).toBeInTheDocument();
  });

  it('shows the same message when moving past an unverified critical step', async () => {
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return response({ error: 'setup_step_not_satisfied' }, 409);
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 3 }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' });
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));
    expect(await screen.findByText(/مرحلهٔ حیاتی قبلی هنوز در سرور تأیید نشده است/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();
  });

  it('reloads the setup and explains a stale RowVersion conflict', async () => {
    let gets = 0;
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return response({ error: 'stale_row_version' }, 409);
      if (url === '/api/vendor/customer-setups/setup-1') { gets++; return response(setup({ rowVersion: gets > 1 ? 'Bw==' : 'AQ==' })); }
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۱: مشتری' });
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));

    expect(await screen.findByText(/راه‌اندازی هم‌زمان در جای دیگری تغییر کرده است/)).toBeInTheDocument();
    await waitFor(() => expect(gets).toBe(2));
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')).toHaveLength(2));
    expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')[1].rowVersion).toBe('Bw==');
  });

  it('requests and approves license issuance as the same operator, then reconciles the server-issued state', async () => {
    let approvalRequested = false;
    let approvalDecided = false;
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 5, verifiedSteps: [1, 3, 4], licenseId: 'license-1', installationId: 'installation-1' }));
      if (url === '/api/vendor/licenses/license-1') return response({ id: 'license-1', customerId: 'customer-1', licenseNumber: 'LIC-0001', productCode: 'P', status: approvalDecided ? 'Issued' : 'Draft',
        lastIssuedSequence: approvalDecided ? 1 : 0, rowVersion: 'Cg==', validFromUtc: '2026-12-01T00:00:00Z', validUntilUtc: null, contractId: null, installationId: 'installation-1' });
      if (url === '/api/vendor/approvals/pending/license/license-1') {
        return approvalRequested && !approvalDecided
          ? response({ id: 'approval-1', status: 'Pending', rowVersion: 'Dw==' })
          : response(null, 404);
      }
      if (url === '/api/vendor/licenses/license-1/approval-request' && init?.method === 'POST') {
        approvalRequested = true;
        return response({ id: 'approval-1', status: 'Pending', rowVersion: 'Dw==' }, 202);
      }
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST') {
        approvalDecided = true;
        return response({ id: 'approval-1', status: 'Approved' });
      }
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText('لایسنس هنوز صادر نشده است')).toBeInTheDocument();
    expect(await screen.findByText(/درخواست صدور توسط همین کاربر مجاز تأیید شد/)).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'POST', '/licenses/license-1/approval-request')).toEqual([{ action: 'issue', rowVersion: 'Cg==', setupId: 'setup-1' }]);
    expect(mutationBodies(fetchMock, 'POST', '/approvals/approval-1/decision')).toEqual([{
      decision: 'Approved', rowVersion: 'Dw==',
      comment: 'تأیید صدور در جریان راه‌اندازی مشتری توسط همان اپراتور مجاز', setupId: 'setup-1',
    }]);
    expect(stepButton('۵')).not.toHaveAccessibleName(/تأییدشده در سرور/);
  });

  it('resumes its own pending license approval after a transient decision failure without creating a duplicate', async () => {
    let approvalRequested = false;
    let approvalDecided = false;
    let decisionAttempts = 0;
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 5, verifiedSteps: [1, 3, 4], licenseId: 'license-1', installationId: 'installation-1' }));
      if (url === '/api/vendor/licenses/license-1') return response({ id: 'license-1', customerId: 'customer-1', licenseNumber: 'LIC-0001', productCode: 'P', status: approvalDecided ? 'Issued' : 'Draft',
        lastIssuedSequence: approvalDecided ? 1 : 0, rowVersion: 'Cg==', validFromUtc: '2026-12-01T00:00:00Z', validUntilUtc: null, contractId: null, installationId: 'installation-1' });
      if (url === '/api/vendor/approvals/pending/license/license-1') {
        return approvalRequested && !approvalDecided
          ? response({ id: 'approval-1', status: 'Pending', rowVersion: 'Dw==' })
          : response(null, 404);
      }
      if (url === '/api/vendor/licenses/license-1/approval-request' && init?.method === 'POST') {
        approvalRequested = true;
        return response({ id: 'approval-1', status: 'Pending', rowVersion: 'Dw==' }, 202);
      }
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST') {
        decisionAttempts++;
        if (decisionAttempts === 1) return response({ error: 'service_unavailable' }, 503);
        approvalDecided = true;
        return response({ id: 'approval-1', status: 'Approved' });
      }
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    // Issuance starts by itself; the only click is the retry after the transient failure.
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    const resume = await screen.findByRole('button', { name: 'ادامه تأیید صدور لایسنس' });
    fireEvent.click(resume);
    expect(await screen.findByText(/درخواست صدور توسط همین کاربر مجاز تأیید شد|صدور لایسنس در سرور تکمیل شده است/)).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'POST', '/licenses/license-1/approval-request')).toHaveLength(1);
    expect(mutationBodies(fetchMock, 'POST', '/approvals/approval-1/decision')).toHaveLength(2);
  });

  it('does not report recovery success for a revoked license with a prior issuance sequence after pending approval disappears', async () => {
    let licenseReads = 0;
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 5, verifiedSteps: [1, 3, 4], licenseId: 'license-1', installationId: 'installation-1' }));
      if (url === '/api/vendor/licenses/license-1') {
        licenseReads++;
        return response({ id: 'license-1', customerId: 'customer-1', licenseNumber: 'LIC-0001', productCode: 'P', status: licenseReads <= 2 ? 'Draft' : 'Revoked',
          lastIssuedSequence: licenseReads <= 2 ? 0 : 1, rowVersion: 'Cg==', validFromUtc: '2026-12-01T00:00:00Z', validUntilUtc: null, contractId: null, installationId: 'installation-1' });
      }
      if (url === '/api/vendor/approvals/pending/license/license-1') return response(null, 404);
      if (url === '/api/vendor/licenses/license-1/approval-request' && init?.method === 'POST') return response({ id: 'approval-1', status: 'Pending', rowVersion: 'Dw==' }, 202);
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'درخواست و تأیید صدور لایسنس' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('درخواست تأیید بازیابی نشد');
    expect(screen.queryByText('صدور لایسنس قبلاً در سرور تکمیل شده است.')).not.toBeInTheDocument();
    expect(screen.queryByText('صدور لایسنس در سرور تکمیل شده است؛ وضعیت با موفقیت بازیابی شد.')).not.toBeInTheDocument();
  });

  it('does not report catch-path recovery success for a revoked license with a prior issuance sequence', async () => {
    let licenseReads = 0;
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 5, verifiedSteps: [1, 3, 4], licenseId: 'license-1', installationId: 'installation-1' }));
      if (url === '/api/vendor/licenses/license-1') {
        licenseReads++;
        return response({ id: 'license-1', customerId: 'customer-1', licenseNumber: 'LIC-0001', productCode: 'P', status: licenseReads <= 2 ? 'Draft' : 'Revoked',
          lastIssuedSequence: licenseReads <= 2 ? 0 : 2, rowVersion: 'Cg==', validFromUtc: '2026-12-01T00:00:00Z', validUntilUtc: null, contractId: null, installationId: 'installation-1' });
      }
      if (url === '/api/vendor/approvals/pending/license/license-1') return response(null, 404);
      if (url === '/api/vendor/licenses/license-1/approval-request' && init?.method === 'POST') return response({ error: 'service_unavailable' }, 503);
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'درخواست و تأیید صدور لایسنس' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.queryByText('صدور لایسنس در سرور تکمیل شده است؛ وضعیت با موفقیت بازیابی شد.')).not.toBeInTheDocument();
  });

  it('blocks license issuance when the draft is bound to another installation and keeps the correction action available', async () => {
    const fetchMock = mockFetch(url => {
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 5, verifiedSteps: [1, 3, 4], licenseId: 'license-1', installationId: 'installation-1' }));
      if (url === '/api/vendor/licenses/license-1') return response({ id: 'license-1', customerId: 'customer-1', licenseNumber: 'LIC-0001', productCode: 'P', status: 'Draft',
        lastIssuedSequence: 0, rowVersion: 'Cg==', validFromUtc: '2026-12-01T00:00:00Z', validUntilUtc: null, contractId: null, installationId: 'installation-2' });
      if (url === '/api/vendor/approvals/pending/license/license-1') return response(null, 404);
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText(/اتصال نصب این لایسنس با نصب راه‌اندازی یکسان نیست/)).toBeInTheDocument();
    expect(await screen.findByRole('button', { name: 'اتصال لایسنس پیش‌نویس به این نصب' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'درخواست و تأیید صدور لایسنس' })).not.toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'POST', '/licenses/license-1/approval-request')).toHaveLength(0);
  });

  const unboundDraft = {
    id: 'license-1', customerId: 'customer-1', licenseNumber: 'LIC-0001', productCode: 'P', status: 'Draft', lastIssuedSequence: 0,
    licenseKind: 'term', maxCompanies: 2, subsystems: ['finance'], companies: null, formatVersion: 1, graceDays: 15, rowVersion: 'Cg==',
    validFromUtc: '2026-12-01T00:00:00Z', validUntilUtc: '2027-12-01T00:00:00Z', contractId: 'contract-1', installationId: null as string | null,
  };

  function mockUnbound(put: () => ReturnType<typeof response>, license = { ...unboundDraft }) {
    return mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') {
        return response(setup({ currentStep: 4, verifiedSteps: [1, 3], licenseId: 'license-1', installationId: 'installation-1' }));
      }
      if (url === '/api/vendor/licenses/license-1' && init?.method === 'PUT') {
        const answer = put();
        if (answer.ok) license.installationId = 'installation-1';
        return answer;
      }
      if (url === '/api/vendor/licenses/license-1') return response({ ...license });
      return undefined;
    });
  }

  it('binds an unbound draft license to the installation by itself and keeps every other field', async () => {
    const fetchMock = mockUnbound(() => response({}));
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(1));
    await waitFor(() => expect(screen.queryByText('در حال اتصال لایسنس به این نصب…')).not.toBeInTheDocument());
    expect(screen.queryByText('لایسنس هنوز به این نصب متصل نیست')).not.toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toEqual([{
      contractId: 'contract-1', installationId: 'installation-1', licenseNumber: 'LIC-0001', productCode: 'P', licenseKind: 'term',
      maxCompanies: 2, subsystems: ['finance'], graceDays: 15, validFromUtc: '2026-12-01T00:00:00Z',
      validUntilUtc: '2027-12-01T00:00:00Z', rowVersion: 'Cg==', setupId: 'setup-1',
    }]);
  });

  it('tries the automatic binding once and offers an explicit retry after a failure', async () => {
    let fail = true;
    const fetchMock = mockUnbound(() => fail ? response({ error: 'installation_license_exists' }, 409) : response({}));
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText('برای این نصب لایسنس دیگری ثبت شده است.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'اتصال لایسنس پیش‌نویس به این نصب' })).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(1);
    fail = false;
    fireEvent.click(screen.getByRole('button', { name: 'تلاش دوباره' }));
    await waitFor(() => expect(screen.queryByText('برای این نصب لایسنس دیگری ثبت شده است.')).not.toBeInTheDocument());
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(2));
  });

  it('binds again when a newer version of the license is unbound after a successful binding', async () => {
    const license = { ...unboundDraft };
    const fetchMock = mockUnbound(() => { license.installationId = 'installation-1'; return response({}); }, license);
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(1));
    await waitFor(() => expect(screen.queryByText('در حال اتصال لایسنس به این نصب…')).not.toBeInTheDocument());
    // Another tab clears the installation; the operator leaves step 4 and comes back.
    Object.assign(license, { installationId: null, rowVersion: 'Cw==' });
    fireEvent.click(screen.getByRole('button', { name: /بازگشت$/ }));
    await screen.findByRole('heading', { name: /^مرحلهٔ ۳:/ });
    fireEvent.click(stepButton('۴'));
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(2));
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')[1]).toMatchObject({ rowVersion: 'Cw==' });
  });

  it('retries with one click when the license read fails after a stale binding', async () => {
    let stale = true;
    let reads = 0;
    const license = { ...unboundDraft };
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') {
        return response(setup({ currentStep: 4, verifiedSteps: [1, 3], licenseId: 'license-1', installationId: 'installation-1' }));
      }
      if (url === '/api/vendor/licenses/license-1' && init?.method === 'PUT') {
        if (stale) return response({ error: 'stale_row_version' }, 409);
        license.installationId = 'installation-1';
        return response({});
      }
      // The read that follows the stale refusal fails.
      if (url === '/api/vendor/licenses/license-1') return ++reads === 2 ? response({}, 500) : response({ ...license });
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText('وضعیت لایسنس خوانده نشد')).toBeInTheDocument();
    stale = false;
    fireEvent.click(screen.getByRole('button', { name: 'تلاش دوباره' }));
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(2));
  });

  it.each([
    ['bound to another installation', { installationId: 'installation-2' }],
    ['already issued', { status: 'Issued', lastIssuedSequence: 1 }],
  ])('never re-binds a license that is %s', async (_, over) => {
    const fetchMock = mockUnbound(() => response({}), { ...unboundDraft, ...over });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText(/لایسنس هنوز به این نصب متصل نیست|لایسنس متصل به نصب دیگری صادر شده است/)).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(0);
  });

  it('reports a selection changed elsewhere and binds only what the refreshed setup selects', async () => {
    let selected = 'installation-1';
    const license = { ...unboundDraft };
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') {
        return response(setup({ currentStep: 4, verifiedSteps: [1, 3], licenseId: 'license-1', installationId: selected }));
      }
      if (url === '/api/vendor/licenses/license-1' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body)) as { installationId: string };
        if (selected === 'installation-1') { selected = 'installation-2'; return response({ error: 'setup_selection_changed' }, 409); }
        license.installationId = body.installationId;
        return response({});
      }
      if (url === '/api/vendor/licenses/license-1') return response({ ...license });
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText(/انتخاب این راه‌اندازی در جای دیگری تغییر کرده است/)).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(1);
    fireEvent.click(screen.getByRole('button', { name: 'تلاش دوباره' }));
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(2));
    // The retry reads the setup again first, so the old installation is never sent a second time.
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')[1]).toMatchObject({ installationId: 'installation-2', setupId: 'setup-1' });
    await waitFor(() => expect(screen.queryByText(/انتخاب این راه‌اندازی در جای دیگری/)).not.toBeInTheDocument());
  });

  it.each([
    ['installation_inactive', /این نصب غیرفعال است/],
    ['installation_customer_mismatch', /این نصب دیگر برای این مشتری وجود ندارد/],
  ])('keeps an unbound license and explains a %s refusal', async (error, message) => {
    const fetchMock = mockUnbound(() => response({ error }, 409));
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تلاش دوباره' })).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(1);
  });

  it('treats a duplicate binding as done once the server shows the license on this installation', async () => {
    const license = { ...unboundDraft };
    const fetchMock = mockUnbound(() => {
      // The identical request from another tab committed first.
      license.installationId = 'installation-1';
      return response({ error: 'stale_row_version' }, 409);
    }, license);
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    await waitFor(() => expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(1));
    await waitFor(() => expect(screen.queryByText('لایسنس هم‌زمان تغییر کرده است.')).not.toBeInTheDocument());
    await waitFor(() => expect(screen.queryByText('در حال اتصال لایسنس به این نصب…')).not.toBeInTheDocument());
    expect(screen.queryByText('اتصال خودکار لایسنس به این نصب ناموفق بود')).not.toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/licenses/license-1')).toHaveLength(1);
  });

  it('keeps reporting a stale binding when the server does not show the license on this installation', async () => {
    mockUnbound(() => response({ error: 'stale_row_version' }, 409));
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText('لایسنس هم‌زمان تغییر کرده است.')).toBeInTheDocument();
  });

  it('sends the setup with the issuance decision and reports a selection changed before signing', async () => {
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 5, verifiedSteps: [1, 3, 4], licenseId: 'license-1', installationId: 'installation-1' }));
      if (url === '/api/vendor/licenses/license-1') return response({ ...unboundDraft, installationId: 'installation-1' });
      if (url === '/api/vendor/approvals/pending/license/license-1') return response({ status: 'Pending', id: 'approval-1', rowVersion: 'Cw==' });
      if (url === '/api/vendor/approvals/approval-1/decision' && init?.method === 'POST') return response({ error: 'setup_selection_changed' }, 409);
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText(/انتخاب این راه‌اندازی در جای دیگری تغییر کرده است/)).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'POST', '/approvals/approval-1/decision')[0]).toMatchObject({ decision: 'Approved', setupId: 'setup-1' });
    expect(screen.queryByText(/امضای لایسنس در سرور انجام شد/)).not.toBeInTheDocument();
  });

  it('cancels only after confirmation that explains linked records are kept', async () => {
    const onExit = vi.fn();
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1/cancel' && init?.method === 'POST') return response(setup({ status: 'Cancelled' }));
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup());
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={onExit} />);
    fireEvent.click(await screen.findByRole('button', { name: /لغو راه‌اندازی/ }));
    const dialog = screen.getByRole('dialog', { name: 'لغو راه‌اندازی مشتری' });
    expect(dialog).toHaveTextContent('حذف یا غیرفعال نمی‌شوند');
    fireEvent.click(within(dialog).getByRole('button', { name: 'بله، راه‌اندازی لغو شود' }));
    await waitFor(() => expect(onExit).toHaveBeenCalledWith(expect.stringContaining('حذف یا غیرفعال نشدند')));
    expect(mutationBodies(fetchMock, 'POST', '/customer-setups/setup-1/cancel')).toEqual([{ rowVersion: 'AQ==' }]);
  });

  it('is read-only for a completed setup', async () => {
    mockFetch(url => url === '/api/vendor/customer-setups/setup-1'
      ? response(setup({ status: 'Completed', currentStep: 8, verifiedSteps: [1, 2, 3, 4, 5, 6, 7, 8], installationId: 'installation-1', completedAtUtc: '2026-12-01T10:00:00Z' })) : undefined);
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText('وضعیت راه‌اندازی: تکمیل‌شده')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /لغو راه‌اندازی/ })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: /تکمیل راه‌اندازی/ })).toBeDisabled();
  });

  it('starts with a new customer and creates the setup from the saved customer id', async () => {
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customers/' && init?.method === 'POST') return response({ id: 'customer-1', rowVersion: 'AQ==' }, 201);
      if (url === '/api/vendor/customer-setups' && init?.method === 'POST') return response(setup(), 201);
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return response(setup({ currentStep: 2, rowVersion: 'Ag==' }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} onExit={vi.fn()} />);
    fireEvent.click(await screen.findByLabelText('حقوقی'));
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری و ادامه' }));

    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'POST', '/api/vendor/customer-setups')).toEqual([{ customerId: 'customer-1' }]);
  });

  it('keeps the created customer when starting the setup fails and retries only the setup, never a second customer', async () => {
    let setupPosts = 0;
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customers/' && init?.method === 'POST') return response({ id: 'customer-1', rowVersion: 'AQ==' }, 201);
      if (url === '/api/vendor/customer-setups' && init?.method === 'POST') {
        setupPosts++;
        return setupPosts === 1 ? response({ error: 'internal' }, 500) : response(setup(), 201);
      }
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return response(setup({ currentStep: 2, rowVersion: 'Ag==' }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} onExit={vi.fn()} />);
    fireEvent.click(await screen.findByLabelText('حقوقی'));
    fireEvent.change(screen.getByLabelText('نام حقوقی'), { target: { value: 'شرکت نمونه' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت مشتری و ادامه' }));

    expect(await screen.findByText('مشتری ثبت شد اما راه‌اندازی شروع نشد')).toBeInTheDocument();
    // The create form is gone, so a second customer cannot be submitted from here.
    expect(screen.queryByRole('button', { name: 'ثبت مشتری و ادامه' })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'تلاش دوباره برای شروع راه‌اندازی' }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'POST', '/api/vendor/customers/')).toHaveLength(1);
    expect(mutationBodies(fetchMock, 'POST', '/api/vendor/customer-setups')).toEqual([{ customerId: 'customer-1' }, { customerId: 'customer-1' }]);
  });

  it('clears the provisioning link when the installation changes and maps the mismatch code (F1)', async () => {
    const installations = { ...emptyPage, totalCount: 2, items: [
      { id: 'installation-1', customerId: 'customer-1', installationCode: 'INS-0001', name: 'قدیمی', status: 'Active' },
      { id: 'installation-2', customerId: 'customer-1', installationCode: 'INS-0002', name: 'جدید', status: 'Active' },
    ] };
    let puts = 0;
    const fetchMock = mockFetch((url, init) => {
      if (url.startsWith('/api/vendor/installations/?customerId=customer-1')) return response(installations);
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
        puts++;
        return puts === 1
          ? response({ error: 'setup_provisioning_installation_mismatch' }, 400)
          : response(setup({ currentStep: 4, installationId: 'installation-2', provisioningRequestId: null, rowVersion: 'Bg==' }));
      }
      if (url === '/api/vendor/customer-setups/setup-1') {
        return response(setup({ currentStep: 4, verifiedSteps: [1, 3, 4], licenseId: null, installationId: 'installation-1', provisioningRequestId: 'prov-1' }));
      }
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    const select = await screen.findByRole('combobox', { name: 'نصب موجود این مشتری' });
    fireEvent.change(select, { target: { value: 'installation-2' } });
    fireEvent.click(screen.getByRole('button', { name: 'اتصال به راه‌اندازی' }));

    expect(await screen.findByText('درخواست راه‌اندازی متصل به نصب دیگری است؛ ابتدا نصب را اصلاح کنید.')).toBeInTheDocument();
    expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1')[0]).toMatchObject({ installationId: 'installation-2', provisioningRequestId: null });
  });

  it('never moves the persisted step backwards when saving from an earlier step (F2)', async () => {
    const onExit = vi.fn();
    const fetchMock = mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
        const body = JSON.parse(String(init.body));
        return response(setup({ currentStep: body.currentStep, verifiedSteps: [1, 3, 4, 5], rowVersion: 'Bg==' }));
      }
      if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: 5, verifiedSteps: [1, 3, 4, 5] }));
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={onExit} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۵: بازبینی و صدور مجوز' });
    fireEvent.click(stepButton('۲'));
    expect(screen.getByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه$/ }));
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /ذخیره و ادامه بعداً/ }));
    await waitFor(() => expect(onExit).toHaveBeenCalled());
    expect(mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1').map(body => body.currentStep)).toEqual([5, 5]);
  });

  it('does not query provisioning requests without a linked installation (F4)', async () => {
    const fetchMock = mockFetch(url => url === '/api/vendor/customer-setups/setup-1'
      ? response(setup({ currentStep: 6, verifiedSteps: [1, 3] })) : undefined);
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByText('ابتدا در مرحلهٔ ۴ نصب را ثبت یا متصل کنید.')).toBeInTheDocument();
    expect(fetchMock.mock.calls.some(([url]) => String(url).includes('/provisioning-requests'))).toBe(false);
  });

  it('names the steps that lost server verification when completion is rejected (F5)', async () => {
    let gets = 0;
    mockFetch((url, init) => {
      if (url === '/api/vendor/customer-setups/setup-1/complete' && init?.method === 'POST') return response({ error: 'setup_step_not_satisfied' }, 409);
      if (url === '/api/vendor/customer-setups/setup-1') {
        gets++;
        return response(setup({ currentStep: 8, installationId: 'installation-1',
          verifiedSteps: gets === 1 ? [1, 2, 3, 4, 5, 6, 7, 8] : [1, 2, 3, 4, 6, 7, 8] }));
      }
      return undefined;
    });
    render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: /تکمیل راه‌اندازی/ }));
    expect(await screen.findByText(/این مراحل اکنون در سرور تأیید نشده‌اند.*۵\. بازبینی و صدور مجوز/)).toBeInTheDocument();
    expect(stepButton('۵')).not.toHaveAccessibleName(/تأییدشده در سرور/);
  });

  /**
   * Finding 5: the record is created, then the link PUT fails. The wizard must keep the new id, offer Retry (not a
   * second create), refresh the existing-records list, and advance exactly once when the retry succeeds.
   */
  describe('keeps a created record when linking fails and retries without duplicates', () => {
    const cases = [
      {
        kind: 'contract', startStep: 2, nextHeading: 'مرحلهٔ ۳: محصول و مجوز', createdTitle: 'قرارداد ثبت شد اما به راه‌اندازی متصل نشد',
        createButton: 'ثبت قرارداد و ادامه', postUrl: '/api/vendor/contracts/', listPart: '/api/vendor/contracts/?customerId=customer-1',
        row: { id: 'contract-9', customerId: 'customer-1', contractNumber: 'CTR-9', title: null, status: 'Draft' },
        linkedField: 'contractId', afterLink: { currentStep: 3, contractId: 'contract-9', verifiedSteps: [1, 2] },
        fill: async () => {
          fireEvent.change(await screen.findByLabelText('شماره قرارداد'), { target: { value: 'CTR-9' } });
          fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1405/08/05' } });
          await waitFor(() => expect(screen.getByRole('combobox', { name: 'ارز قرارداد' })).toHaveValue('IRR'));
        },
      },
      {
        kind: 'license', startStep: 3, nextHeading: 'مرحلهٔ ۴: نصب', createdTitle: 'لایسنس ثبت شد اما به راه‌اندازی متصل نشد',
        createButton: 'ثبت لایسنس پیش‌نویس و ادامه', postUrl: '/api/vendor/licenses/', listPart: '/api/vendor/licenses/?customerId=customer-1',
        row: { id: 'license-9', customerId: 'customer-1', licenseNumber: 'LIC-9', productCode: 'FARANOU-BASE', status: 'Draft' },
        linkedField: 'licenseId', afterLink: { currentStep: 4, licenseId: 'license-9', verifiedSteps: [1, 2, 3] },
        fill: async () => {
          // شماره لایسنس خودکار است و کد محصول از کاتالوگ (license-defaults) می‌آید؛ فقط مقادیر
          // قابل ویرایش پر می‌شوند.
          await screen.findByLabelText('شماره لایسنس');
          await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toHaveValue('FARANOU-BASE'));
          fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '5' } });
          fireEvent.click(screen.getByLabelText('حسابداری (Accounting)'));
          fireEvent.change(screen.getByLabelText('تاریخ شروع اعتبار'), { target: { value: '۱۴۰۵/۰۸/۰۵' } });
          fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '۱۴۰۶/۰۸/۰۴' } });
        },
      },
      {
        kind: 'installation', startStep: 4, nextHeading: 'مرحلهٔ ۴: نصب', createdTitle: 'نصب ثبت شد اما به راه‌اندازی متصل نشد',
        createButton: 'ثبت نصب', postUrl: '/api/vendor/installations/', listPart: '/api/vendor/installations/?customerId=customer-1',
        row: { id: 'installation-9', customerId: 'customer-1', installationCode: 'INS-9', name: 'نصب ۹' },
        linkedField: 'installationId', afterLink: { currentStep: 4, installationId: 'installation-9', verifiedSteps: [1, 4] },
        fill: async () => {
          fireEvent.change(await screen.findByLabelText('نام نصب'), { target: { value: 'نصب ۹' } });
          fireEvent.click(screen.getByRole('radio', { name: /اختصاصی/ }));
        },
      },
    ] as const;

    it('does not keep a false warning when the failed link had actually been saved (409 on retry, reload shows it linked)', async () => {
      let puts = 0;
      let linked = false;
      mockFetch((url, init) => {
        if (url === '/api/vendor/contracts/' && init?.method === 'POST') return response({ id: 'contract-9', rowVersion: 'AQ==' }, 201);
        if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
          puts++;
          if (puts === 1) { linked = true; return response({ error: 'server_error' }, 500); } // saved server-side, response lost
          return response({ error: 'stale_row_version' }, 409);
        }
        if (url === '/api/vendor/customer-setups/setup-1') {
          return response(linked ? setup({ currentStep: 2, contractId: 'contract-9', rowVersion: 'Ag==' }) : setup({ currentStep: 2 }));
        }
        return undefined;
      });
      render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
      fireEvent.change(await screen.findByLabelText('شماره قرارداد'), { target: { value: 'CTR-9' } });
      fireEvent.change(screen.getByLabelText('تاریخ شروع'), { target: { value: '1405/08/05' } });
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'ارز قرارداد' })).toHaveValue('IRR'));
      fireEvent.click(await screen.findByRole('button', { name: 'ثبت قرارداد و ادامه' }));
      fireEvent.click(await screen.findByRole('button', { name: 'تلاش دوباره برای اتصال' }));

      expect(await screen.findByText('قرارداد متصل به این راه‌اندازی')).toBeInTheDocument();
      expect(screen.queryByText('قرارداد ثبت شد اما به راه‌اندازی متصل نشد')).not.toBeInTheDocument();
    }, 30_000);

    it.each(cases)('$kind: retry links the already-created record once', async testCase => {
      let created = false;
      let puts = 0;
      const fetchMock = mockFetch((url, init) => {
        if (url === testCase.postUrl && init?.method === 'POST') { created = true; return response({ id: testCase.row.id, rowVersion: 'AQ==' }, 201); }
        if (url.startsWith(testCase.listPart)) return response({ ...emptyPage, items: created ? [testCase.row] : [], totalCount: created ? 1 : 0 });
        if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') {
          puts++;
          return puts === 1 ? response({ error: 'server_error' }, 500) : response(setup({ ...testCase.afterLink, verifiedSteps: [...testCase.afterLink.verifiedSteps], rowVersion: 'Ag==' }));
        }
        if (url === '/api/vendor/customer-setups/setup-1') return response(setup({ currentStep: testCase.startStep }));
        return undefined;
      });
      render(<CustomerSetupWizard permissions={allPermissions} setupId="setup-1" onExit={vi.fn()} />);
      await testCase.fill();
      fireEvent.click(await screen.findByRole('button', { name: testCase.createButton }));

      // The link failed: the created record is kept and Retry is offered; the create form is gone (no duplicate create).
      expect(await screen.findByText(testCase.createdTitle)).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: testCase.createButton })).not.toBeInTheDocument();
      expect(mutationBodies(fetchMock, 'POST', testCase.postUrl)).toHaveLength(1);
      // The existing-records list was reloaded and now contains the new row.
      await waitFor(() => expect(fetchMock.mock.calls.filter(([url]) => String(url).startsWith(testCase.listPart)).length).toBeGreaterThanOrEqual(2));

      fireEvent.click(screen.getByRole('button', { name: 'تلاش دوباره برای اتصال' }));
      await waitFor(() => expect(screen.queryByText(testCase.createdTitle)).not.toBeInTheDocument());

      const bodies = mutationBodies(fetchMock, 'PUT', '/customer-setups/setup-1');
      expect(bodies).toHaveLength(2);
      expect(bodies[0][testCase.linkedField]).toBe(testCase.row.id);
      expect(bodies[1][testCase.linkedField]).toBe(testCase.row.id);
      expect(mutationBodies(fetchMock, 'POST', testCase.postUrl)).toHaveLength(1);
    }, 30_000);
  });
});
