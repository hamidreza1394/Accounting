import { afterEach, beforeAll, describe, expect, it, vi } from 'vitest';
import userEvent from '@testing-library/user-event';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { CustomerSetupGroupNav, groupTargetStep } from './CustomerSetupGroupNav';
import { CustomerSetupWizard } from './CustomerSetupWizard';
import { SETUP_STEPS, type SetupResponse } from '@/lib/customerSetup';
import { deriveSetupGroups, SETUP_STEP_GROUPS } from '@/lib/customerSetupGroups';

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

const state = (verifiedSteps: number[], contractSkipped = false) => ({ verifiedSteps, contractSkipped });

function renderNav(setup: { verifiedSteps: number[]; contractSkipped: boolean } | null, viewStep: number, over: { disabled?: boolean; reachable?: (step: number) => boolean; onSelectStep?: (step: number) => void } = {}) {
  const onSelectStep = over.onSelectStep ?? vi.fn();
  render(<CustomerSetupGroupNav snapshot={deriveSetupGroups(setup, viewStep)} currentStep={viewStep} disabled={over.disabled ?? false}
    isReachable={over.reachable ?? (() => true)} onSelectStep={onSelectStep} />);
  return onSelectStep;
}

const groupButtons = () => within(screen.getByRole('navigation', { name: 'گروه‌های راه‌اندازی مشتری' })).getAllByRole('button');

describe('CustomerSetupGroupNav', () => {
  it('renders the five groups as an ordered list of real buttons, in step order', () => {
    renderNav(state([]), 1);
    const nav = screen.getByRole('navigation', { name: 'گروه‌های راه‌اندازی مشتری' });
    expect(within(nav).getByRole('list').tagName).toBe('OL');
    expect(within(nav).getAllByRole('listitem')).toHaveLength(5);
    expect(groupButtons()).toHaveLength(5);
    expect(groupButtons().map(button => button.textContent)).toEqual(SETUP_STEP_GROUPS.map((group, index) =>
      expect.stringContaining(`${(index + 1).toLocaleString('fa-IR')}. ${group.title}`)));
  });

  it('marks exactly the group of the current step with aria-current and says "current group" in words', () => {
    renderNav(state([1, 2, 3]), 4);
    const current = groupButtons().filter(button => button.getAttribute('aria-current') === 'step');
    expect(current).toHaveLength(1);
    expect(current[0]).toHaveAccessibleName(/۲\. مجوز و نصب — گروه ۲ از ۵ — در حال انجام — گروه جاری — ۱ از ۲ مرحله تأییدشده در سرور/);
  });

  it('writes the status as text for every state (not colour alone): done, partial, pending', () => {
    renderNav(state([1, 2, 3]), 4);
    const [customer, license, issuance] = groupButtons() as [HTMLElement, HTMLElement, HTMLElement];
    expect(customer).toHaveAccessibleName(/تکمیل‌شده — ۲ از ۲ مرحله تأییدشده/);
    expect(license).toHaveAccessibleName(/در حال انجام/);
    expect(issuance).toHaveAccessibleName(/انجام نشده — ۰ از ۱ مرحله تأییدشده/);
    expect(customer.dataset.state).toBe('done');
    expect(license.dataset.state).toBe('partial');
    expect(issuance.dataset.state).toBe('pending');
  });

  it('reports a skipped optional contract without counting it as verified', () => {
    renderNav(state([1, 2], true), 3);
    const customer = groupButtons()[0]!;
    expect(customer).toHaveAccessibleName(/۱ از ۲ مرحله تأییدشده در سرور — ۱ مرحلهٔ اختیاری ردشده/);
    expect(customer).toHaveTextContent('ردشده');
  });

  it('opens the first step still pending in the group, otherwise its first step', () => {
    const snapshot = deriveSetupGroups(state([1, 2, 3]), 3);
    expect(groupTargetStep(snapshot.groups[1]!)).toBe(4);
    // a pending step that is not reachable is skipped: fall back to a reachable member, else null
    const provisioning = deriveSetupGroups(state([1, 2, 3, 4, 5, 6]), 4).groups[3]!;
    expect(groupTargetStep(provisioning, step => step <= 6)).toBe(6);
    expect(groupTargetStep(provisioning, () => false)).toBeNull();
    expect(groupTargetStep(deriveSetupGroups(state([1, 2, 3, 4]), 3).groups[1]!)).toBe(3);
    expect(groupTargetStep(deriveSetupGroups(state([]), 1).groups[3]!)).toBe(6);
  });

  it('is operable with the real keyboard: Tab reaches the buttons in order and Enter selects', async () => {
    const user = userEvent.setup();
    const onSelectStep = renderNav(state([1, 2, 3]), 3);
    await user.tab();
    expect(groupButtons()[0]).toHaveFocus();
    await user.tab();
    expect(groupButtons()[1]).toHaveFocus();
    await user.tab();
    expect(groupButtons()[2]).toHaveFocus();
    await user.keyboard('{Enter}');
    expect(onSelectStep).toHaveBeenCalledExactlyOnceWith(5);
  });

  it('opening the active group stays on the current step and does not navigate', () => {
    const onSelectStep = renderNav(state([1, 2]), 4);
    // group 2 holds steps 3 (pending) and 4 (current): the click must not jump back to 3
    fireEvent.click(groupButtons()[1]!);
    expect(onSelectStep).not.toHaveBeenCalled();
  });

  it('starts the accessible name with the visible text (Label in Name)', () => {
    renderNav(state([]), 1);
    groupButtons().forEach((button, index) => {
      const visible = button.querySelector('b')!.textContent!;
      expect(button.getAttribute('aria-label')!.startsWith(visible)).toBe(true);
      expect(visible).toContain(['۱', '۲', '۳', '۴', '۵'][index]!);
    });
  });

  it('disables a group whose target step is not reachable yet, and everything while busy', () => {
    renderNav(state([1]), 2, { reachable: step => step <= 2 });
    expect(groupButtons().map(button => (button as HTMLButtonElement).disabled)).toEqual([false, true, true, true, true]);
    cleanup();
    renderNav(state([1]), 2, { disabled: true });
    for (const button of groupButtons()) expect(button).toBeDisabled();
  });
});

function setupOf(over: Partial<SetupResponse> = {}): SetupResponse {
  return {
    id: 'setup-1', customerId: 'customer-1', status: 'InProgress', currentStep: 3, contractSkipped: false,
    verifiedSteps: [1, 2], contractId: null, licenseId: null, installationId: null, provisioningRequestId: null,
    softwareStatus: 'InProgress', createdAtUtc: '2026-12-01T08:00:00Z', updatedAtUtc: '2026-12-01T08:00:00Z',
    completedAtUtc: null, rowVersion: 'AQ==', ...over,
  };
}
const emptyPage = { items: [], page: 1, pageSize: 100, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false };
const permissions = [
  'vendor.customers.read', 'vendor.customers.manage', 'vendor.contracts.read', 'vendor.contracts.manage',
  'vendor.licenses.read', 'vendor.licenses.manage', 'vendor.licenses.issue', 'vendor.installations.read',
  'vendor.installations.manage', 'vendor.approvals.read', 'vendor.approvals.request',
];
function mockFetch(current: SetupResponse) {
  const respond = (body: unknown, status = 200) => ({ ok: status >= 200 && status < 300, status, json: async () => body });
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/antiforgery') return Promise.resolve(respond({ requestToken: 'csrf' }));
    if (url === '/api/vendor/customer-setups/setup-1' && init?.method === 'PUT') return Promise.resolve(respond({ ...current, rowVersion: 'Ag==' }));
    if (url === '/api/vendor/customer-setups/setup-1') return Promise.resolve(respond(current));
    if (url === '/api/vendor/customers/customer-1') return Promise.resolve(respond({ id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'شرکت نمونه', displayName: 'نمونه', rowVersion: 'Ag==' }));
    if (url.includes('?customerId=')) return Promise.resolve(respond(emptyPage));
    return Promise.resolve(respond({}, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

describe('CustomerSetupWizard group navigator integration', () => {
  it('shows the group of the current step, keeps all eight steps, and does not write anything by itself', async () => {
    const fetchMock = mockFetch(setupOf());
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    expect(await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' })).toBeInTheDocument();

    expect(groupButtons()).toHaveLength(5);
    expect(screen.getByText(/مرحلهٔ ۳ از ۸ · گروه ۲ از ۵/)).toBeInTheDocument();
    const steps = within(screen.getByRole('navigation', { name: 'مراحل راه‌اندازی مشتری' })).getAllByRole('button');
    expect(steps).toHaveLength(SETUP_STEPS.length);
    expect(groupButtons().filter(button => button.getAttribute('aria-current') === 'step')).toHaveLength(1);
    expect(groupButtons()[1]).toHaveAttribute('aria-current', 'step');
    expect(fetchMock.mock.calls.filter(([, init]) => init?.method && init.method !== 'GET')).toHaveLength(0);
  });

  it('changes the active group when another group is opened, using only already reachable steps', async () => {
    mockFetch(setupOf());
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' });

    // furthest reachable step is 3, so groups starting beyond it are disabled
    expect(groupButtons().map(button => (button as HTMLButtonElement).disabled)).toEqual([false, false, true, true, true]);
    fireEvent.click(groupButtons()[0]!);
    expect(await screen.findByRole('heading', { name: /^مرحلهٔ ۱: / })).toBeInTheDocument();
    await waitFor(() => expect(groupButtons()[0]).toHaveAttribute('aria-current', 'step'));
    expect(screen.getByText(/مرحلهٔ ۱ از ۸ · گروه ۱ از ۵/)).toBeInTheDocument();
  });

  it('derives the skipped-contract state from the real setup', async () => {
    mockFetch(setupOf({ contractSkipped: true, verifiedSteps: [1, 2] }));
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' });
    expect(groupButtons()[0]).toHaveAccessibleName(/۱ از ۲ مرحله تأییدشده در سرور — ۱ مرحلهٔ اختیاری ردشده/);
  });

  it('goes through the unsaved-changes guard: a group click with unsaved edits asks first and can be cancelled', async () => {
    window.localStorage.setItem('vendor.setup.mode', 'advanced');
    mockFetch(setupOf({ currentStep: 3, verifiedSteps: [1, 2] }));
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' });
    // clean form: opening group 1 moves straight to its first pending-or-first step (1 or 2) without a dialog
    fireEvent.click(groupButtons()[0]!);
    await screen.findByRole('heading', { name: /^مرحلهٔ ۱: / });
    fireEvent.click(screen.getByRole('button', { name: /مرحلهٔ ۲/ }));
    await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' });
    fireEvent.change(await screen.findByLabelText('شماره قرارداد'), { target: { value: 'CTR-DRAFT' } });

    fireEvent.click(groupButtons()[1]!);
    const dialog = screen.getByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
    // still on step 2 while the dialog is open; staying keeps the draft
    expect(screen.getByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole('button', { name: 'ماندن و بررسی' }));
    expect(screen.getByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' })).toBeInTheDocument();
    expect(screen.getByLabelText('شماره قرارداد')).toHaveValue('CTR-DRAFT');
  });

  it('shows the skipped contract identically in the stepper, the body text and the group (server lists step 2 as verified)', async () => {
    window.localStorage.setItem('vendor.setup.mode', 'advanced');
    mockFetch(setupOf({ currentStep: 3, contractSkipped: true, verifiedSteps: [1, 2] }));
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۳: محصول و مجوز' });

    const stepper = within(screen.getByRole('navigation', { name: 'مراحل راه‌اندازی مشتری' }));
    const contractStep = stepper.getByRole('button', { name: /مرحلهٔ ۲: قرارداد/ });
    expect(contractStep).toHaveAccessibleName(/بدون قرارداد/);
    expect(contractStep).not.toHaveAccessibleName(/تأییدشده/);
    expect(contractStep).toHaveAttribute('data-verified', 'false');
    expect(stepper.getByRole('button', { name: /مرحلهٔ ۱: / })).toHaveAttribute('data-verified', 'true');

    // group: one verified, one skipped
    expect(groupButtons()[0]).toHaveAccessibleName(/۱ از ۲ مرحله تأییدشده در سرور — ۱ مرحلهٔ اختیاری ردشده/);

    // body text for the contract step says skipped, never "verified in the server"
    fireEvent.click(contractStep);
    await screen.findByRole('heading', { name: 'مرحلهٔ ۲: قرارداد' });
    expect(screen.getByText(/این مرحلهٔ اختیاری رد شده است/)).toBeInTheDocument();
    expect(screen.queryByText('این مرحله در سرور تأیید شده است.')).not.toBeInTheDocument();
  });

  it('keeps a group reachable through a later reachable member when its pending member is not (provisioning linked, activation request pending)', async () => {
    mockFetch(setupOf({ currentStep: 6, verifiedSteps: [1, 2, 3, 4, 5, 6] }));
    render(<CustomerSetupWizard permissions={permissions} setupId="setup-1" onExit={vi.fn()} />);
    await screen.findByRole('heading', { name: /^مرحلهٔ ۶: / });
    // go to an earlier group, then the provisioning group must still be openable
    fireEvent.click(groupButtons()[0]!);
    await screen.findByRole('heading', { name: /^مرحلهٔ ۱: / });
    expect(groupButtons()[3]).toBeEnabled();
    fireEvent.click(groupButtons()[3]!);
    expect(await screen.findByRole('heading', { name: /^مرحلهٔ [۶۷]: / })).toBeInTheDocument();
  });
});
