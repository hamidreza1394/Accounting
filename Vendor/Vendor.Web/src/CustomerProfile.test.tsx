import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import { CustomerProfile } from './CustomerProfile';
import { CustomerSummary } from './CustomerSummary';
import { BusinessLists } from './BusinessLists';

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}
const page = (items: unknown[]) => ({ items, page: 1, pageSize: 100, totalCount: items.length, totalPages: 1, hasPreviousPage: false, hasNextPage: false });

const summary = {
  customerId: 'customer-1', softwareStatus: 'AwaitingActivation', profileCompleteness: 'Incomplete',
  missingProfileFields: ['nationalId', 'phoneOrMobile', 'postalCode'], contractCount: 0, licenseCount: 1,
  installationCount: 1, provisioningRequestCount: 0, nearestLicenseExpiryUtc: '2027-03-20T00:00:00Z',
  supportStatus: 'None', warnings: ['no_contract', 'profile_incomplete'], activeSetupId: 'setup-1',
};

describe('Customer summary', () => {
  it('shows software status and profile completeness as two independent badges', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response(summary)));
    const onContinue = vi.fn();
    const { container } = render(<CustomerSummary customerId="customer-1" canManage onContinueSetup={onContinue} onStartSetup={vi.fn()} />);

    const software = await screen.findByText('در انتظار فعال‌سازی');
    const completeness = screen.getByText('اطلاعات تکمیلی ناقص');
    const badges = container.querySelectorAll('[data-badge]');
    expect(badges).toHaveLength(2);
    expect(software.closest('[data-badge]')).toHaveAttribute('data-badge', 'وضعیت راه‌اندازی نرم‌افزار');
    expect(completeness.closest('[data-badge]')).toHaveAttribute('data-badge', 'وضعیت تکمیل پرونده');
    expect(software.closest('[data-badge]')).not.toBe(completeness.closest('[data-badge]'));

    const missing = screen.getByRole('list', { name: 'فیلدهای تکمیل‌نشدهٔ پرونده' });
    expect(within(missing).getByText('شناسهٔ ملی')).toBeInTheDocument();
    expect(within(missing).getByText('تلفن یا موبایل')).toBeInTheDocument();
    expect(screen.getByText(/بدون قرارداد/)).toBeInTheDocument();
    expect(screen.getByText('بدون اطلاعات پشتیبانی')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'ادامه راه‌اندازی' }));
    expect(onContinue).toHaveBeenCalledWith('setup-1');
  });

  it('keeps an Active software status separate from a Basic profile', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({ ...summary, softwareStatus: 'Active', profileCompleteness: 'Basic', activeSetupId: null, warnings: [] })));
    const onStart = vi.fn();
    render(<CustomerSummary customerId="customer-1" canManage onContinueSetup={vi.fn()} onStartSetup={onStart} />);
    expect(await screen.findByText('فعال')).toBeInTheDocument();
    expect(screen.getByText('اطلاعات پایه ثبت شده')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ادامه راه‌اندازی' })).not.toBeInTheDocument();
    // A completed customer offers neither continuing nor starting the setup.
    expect(screen.queryByRole('button', { name: 'شروع راه‌اندازی' })).not.toBeInTheDocument();
    expect(onStart).not.toHaveBeenCalled();
  });
});

describe('Customer profile', () => {
  it('renders the six tabs and loads related lists filtered by customer', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/customers/customer-1/summary') return Promise.resolve(response(summary));
      if (url === '/api/vendor/customers/customer-1') return Promise.resolve(response({ id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'شرکت نمونه', displayName: 'نمونه', customerType: 'Legal' }));
      if (url.startsWith('/api/vendor/contracts/?customerId=customer-1')) return Promise.resolve(response(page([])));
      if (url.startsWith('/api/vendor/installations/?customerId=customer-1')) return Promise.resolve(response(page([
        { id: 'i1', customerId: 'customer-1', installationCode: 'INS-0001', name: 'سرور', deploymentType: 'Cloud', environment: 'Production', status: 'Active' },
      ])));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<CustomerProfile customerId="customer-1" permissions={['vendor.customers.read', 'vendor.contracts.read', 'vendor.installations.read']}
      onBack={vi.fn()} onOpenSetup={vi.fn()} />);

    const tabs = screen.getAllByRole('tab').map(tab => tab.textContent);
    expect(tabs).toEqual(['خلاصه', 'اطلاعات مشتری', 'قراردادها', 'لایسنس‌ها', 'نصب‌ها', 'راه‌اندازی']);
    expect(await screen.findByRole('heading', { name: 'نمونه' })).toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'قراردادها' }));
    expect(await screen.findByText('بدون قرارداد')).toBeInTheDocument();

    // RTL keyboard: ArrowLeft moves to the next tab.
    fireEvent.keyDown(screen.getByRole('tab', { name: 'قراردادها' }), { key: 'ArrowLeft' });
    expect(screen.getByRole('tab', { name: 'لایسنس‌ها' })).toHaveAttribute('aria-selected', 'true');
    expect(screen.getByText('مجوز مشاهدهٔ این فهرست برای حساب شما فعال نیست.')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('tab', { name: 'نصب‌ها' }));
    expect(await screen.findByText('INS-0001')).toBeInTheDocument();
    expect(screen.getByText('ابری')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100', expect.anything());
  });
});

describe('Customer profile contract amounts', () => {
  it('shows exact string amounts and legacy numeric amounts without Number conversion', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/customers/customer-1/summary') return Promise.resolve(response(summary));
      if (url === '/api/vendor/customers/customer-1') return Promise.resolve(response({ id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'شرکت نمونه', displayName: 'نمونه', customerType: 'Legal' }));
      if (url.startsWith('/api/vendor/contracts/?customerId=customer-1')) return Promise.resolve(response(page([
        { id: 'c1', customerId: 'customer-1', contractNumber: 'CTR-1', status: 'Draft', currencyCode: 'IRR', amount: '9007199254740993.01' },
        { id: 'c2', customerId: 'customer-1', contractNumber: 'CTR-2', status: 'Draft', currencyCode: 'IRR', amount: 1250000 },
        { id: 'c3', customerId: 'customer-1', contractNumber: 'CTR-3', status: 'Draft', currencyCode: 'IRR', amount: null },
      ])));
      return Promise.resolve(response({}, 404));
    }));
    render(<CustomerProfile customerId="customer-1" permissions={['vendor.customers.read', 'vendor.contracts.read']}
      onBack={vi.fn()} onOpenSetup={vi.fn()} />);
    fireEvent.click(await screen.findByRole('tab', { name: 'قراردادها' }));
    expect(await screen.findByText('۹٬۰۰۷٬۱۹۹٬۲۵۴٬۷۴۰٬۹۹۳٫۰۱ IRR')).toBeInTheDocument();
    expect(screen.getByText('۱٬۲۵۰٬۰۰۰ IRR')).toBeInTheDocument();
  });
});

describe('Customer list entry points', () => {
  it('offers profile and step-by-step setup actions plus a new-customer setup entry', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({
      items: [{ id: 'customer-1', rowVersion: 'AQ==', customerNumber: 'CUS-0001', legalName: 'شرکت نمونه', displayName: 'نمونه', status: 'Active' }],
      page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
    })));
    const onOpenCustomer = vi.fn();
    const onStartSetup = vi.fn();
    render(<BusinessLists section="customers" permissions={['vendor.customers.read', 'vendor.customers.manage']}
      onOpenCustomer={onOpenCustomer} onStartSetup={onStartSetup} />);

    fireEvent.click(await screen.findByRole('button', { name: 'عملیات مشتری نمونه' }));
    fireEvent.click(within(await screen.findByRole('menu', { name: 'عملیات مشتری نمونه' }))
      .getByRole('menuitem', { name: 'پروندهٔ مشتری' }));
    expect(onOpenCustomer).toHaveBeenCalledWith('customer-1');

    fireEvent.click(screen.getByRole('button', { name: 'عملیات مشتری نمونه' }));
    fireEvent.click(within(await screen.findByRole('menu', { name: 'عملیات مشتری نمونه' }))
      .getByRole('menuitem', { name: 'راه‌اندازی گام‌به‌گام' }));
    expect(onStartSetup).toHaveBeenCalledWith('customer-1');
    fireEvent.click(screen.getByRole('button', { name: 'راه‌اندازی مشتری جدید' }));
    expect(onStartSetup).toHaveBeenLastCalledWith();
  });
});

describe('Customer status in profile', () => {
  const baseCustomer = { id: 'customer-1', customerNumber: 'CUS-0001', legalName: 'نمونه', displayName: 'نمونه', customerType: 'Legal', status: 'Active', rowVersion: 'AQIDBAUG' };
  const fullPermissions = ['vendor.customers.read', 'vendor.customers.manage', 'vendor.approvals.request'];

  it('uses the existing status flow and reloads the server state after success', async () => {
    let status = 'Active';
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/summary')) return Promise.resolve(response(summary));
      if (url === '/api/vendor/customers/customer-1') return Promise.resolve(response({ ...baseCustomer, status }));
      if (url.endsWith('/pending/customer/customer-1')) return Promise.resolve(response({ status: 'None' }));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url.endsWith('/status-change')) return Promise.resolve(response({ id: 'approval-1', rowVersion: 'AQIDBAUG' }, 202));
      if (url.endsWith('/decision') && init?.method === 'POST') { status = 'Suspended'; return Promise.resolve(response({ id: 'approval-1', status: 'Approved' })); }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<CustomerProfile customerId="customer-1" permissions={fullPermissions} onBack={vi.fn()} onOpenSetup={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'غیرفعال‌کردن مشتری' }));
    const dialog = await screen.findByRole('dialog');
    const submit = within(dialog).getByRole('button', { name: 'غیرفعال‌کردن مشتری' });
    await vi.waitFor(() => expect(submit).toBeEnabled());
    fireEvent.click(submit);
    expect(await screen.findByRole('button', { name: 'فعال‌کردن مجدد مشتری' })).toBeInTheDocument();
    expect(screen.getByText(/وضعیت مشتری: غیرفعال/)).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/status-change', expect.objectContaining({ body: expect.stringContaining('AQIDBAUG') }));
  });

  it('requires both management and approval permissions', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => Promise.resolve(response(String(input).endsWith('/summary') ? summary : baseCustomer))));
    const props = { customerId: 'customer-1', onBack: vi.fn(), onOpenSetup: vi.fn() };
    const view = render(<CustomerProfile {...props} permissions={['vendor.customers.read', 'vendor.customers.manage']} />);
    await screen.findByRole('heading', { name: 'نمونه' });
    expect(screen.queryByRole('button', { name: 'غیرفعال‌کردن مشتری' })).not.toBeInTheDocument();
    view.rerender(<CustomerProfile {...props} permissions={fullPermissions} />);
    expect(screen.getByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeEnabled();
  });

  it.each([true, false])('shows the approvals navigation only with permission: %s', async allowed => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/summary')) return Promise.resolve(response(summary));
      if (url.endsWith('/pending/customer/customer-1')) return Promise.resolve(response({ status: 'PendingElsewhere' }));
      return Promise.resolve(response(baseCustomer));
    }));
    const onOpenApprovals = vi.fn();
    render(<CustomerProfile customerId="customer-1" permissions={allowed ? [...fullPermissions, 'vendor.approvals.read'] : fullPermissions}
      onBack={vi.fn()} onOpenSetup={vi.fn()} onOpenApprovals={onOpenApprovals} />);
    fireEvent.click(await screen.findByRole('button', { name: 'غیرفعال‌کردن مشتری' }));
    expect(await screen.findByText(/درخواست تغییر وضعیت دیگری/)).toBeInTheDocument();
    const button = screen.queryByRole('button', { name: 'درخواست‌های تأیید' });
    if (allowed) { expect(button).toBeInTheDocument(); fireEvent.click(button!); expect(onOpenApprovals).toHaveBeenCalledOnce(); }
    else expect(button).not.toBeInTheDocument();
  });

  it('does not submit without a server row version', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => Promise.resolve(response(String(input).endsWith('/summary') ? summary : { ...baseCustomer, rowVersion: undefined }))));
    render(<CustomerProfile customerId="customer-1" permissions={fullPermissions} onBack={vi.fn()} onOpenSetup={vi.fn()} />);
    expect(await screen.findByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeDisabled();
  });

  it('preserves the edit draft across tabs and prevents status changes and refresh while editing', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => Promise.resolve(response(String(input).endsWith('/summary') ? summary : baseCustomer))));
    render(<CustomerProfile customerId="customer-1" permissions={fullPermissions} onBack={vi.fn()} onOpenSetup={vi.fn()} />);
    fireEvent.click(await screen.findByRole('tab', { name: 'اطلاعات مشتری' }));
    fireEvent.click(await screen.findByRole('button', { name: 'ویرایش اطلاعات مشتری' }));
    const field = await screen.findByLabelText(/نام نمایشی/);
    fireEvent.change(field, { target: { value: 'تغییر ذخیره‌نشده' } });
    expect(screen.getByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'تازه‌سازی اطلاعات مشتری' })).toBeDisabled();
    fireEvent.click(screen.getByRole('tab', { name: 'خلاصه' }));
    fireEvent.click(screen.getByRole('tab', { name: 'اطلاعات مشتری' }));
    expect(screen.getByLabelText(/نام نمایشی/)).toHaveValue('تغییر ذخیره‌نشده');
    fireEvent.click(screen.getByRole('button', { name: 'انصراف' }));
    expect(screen.getByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeEnabled();
  });

  it('does not start a new edit while a refresh is pending or has failed', async () => {
    let finishRefresh!: (value: ReturnType<typeof response>) => void;
    let reads = 0;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/summary')) return Promise.resolve(response(summary));
      if (url === '/api/vendor/customers/customer-1') {
        if (++reads === 1) return Promise.resolve(response(baseCustomer));
        return new Promise<ReturnType<typeof response>>(resolve => { finishRefresh = resolve; });
      }
      return Promise.resolve(response({}, 404));
    }));
    render(<CustomerProfile customerId="customer-1" permissions={fullPermissions} onBack={vi.fn()} onOpenSetup={vi.fn()} />);
    fireEvent.click(await screen.findByRole('tab', { name: 'اطلاعات مشتری' }));
    expect(await screen.findByRole('button', { name: 'ویرایش اطلاعات مشتری' })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی اطلاعات مشتری' }));
    expect(screen.queryByRole('button', { name: 'ویرایش اطلاعات مشتری' })).not.toBeInTheDocument();
    await vi.waitFor(() => expect(reads).toBe(2));
    finishRefresh(response({}, 500));
    expect(await screen.findByRole('button', { name: 'تلاش دوباره' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ویرایش اطلاعات مشتری' })).not.toBeInTheDocument();
  });

  it('refreshes the customer version before reopening the status dialog', async () => {
    let reads = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.endsWith('/summary')) return Promise.resolve(response(summary));
      if (url.endsWith('/pending/customer/customer-1')) return Promise.resolve(response({ status: 'None' }));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-1' }));
      if (url.endsWith('/status-change')) return Promise.resolve(response({ id: 'approval-1', rowVersion: 'v' }, 202));
      if (url.endsWith('/decision')) return Promise.resolve(response({ id: 'approval-1', status: 'Approved' }));
      if (url === '/api/vendor/customers/customer-1') return Promise.resolve(response({ ...baseCustomer, rowVersion: ++reads === 1 ? 'old' : 'new' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<CustomerProfile customerId="customer-1" permissions={fullPermissions} onBack={vi.fn()} onOpenSetup={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'تازه‌سازی اطلاعات مشتری' }));
    await vi.waitFor(() => expect(reads).toBe(2));
    await vi.waitFor(() => expect(screen.getByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'غیرفعال‌کردن مشتری' }));
    const dialog = await screen.findByRole('dialog');
    const submit = within(dialog).getByRole('button', { name: 'غیرفعال‌کردن مشتری' });
    await vi.waitFor(() => expect(submit).toBeEnabled());
    fireEvent.click(submit);
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/status-change', expect.objectContaining({ body: expect.stringContaining('new') })));
  });

  it('retries a failed customer read without inventing a status', async () => {
    let attempts = 0;
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).endsWith('/summary')) return Promise.resolve(response(summary));
      return Promise.resolve(++attempts === 1 ? response({}, 500) : response(baseCustomer));
    }));
    render(<CustomerProfile customerId="customer-1" permissions={fullPermissions} onBack={vi.fn()} onOpenSetup={vi.fn()} />);
    fireEvent.click(await screen.findByRole('button', { name: 'تلاش دوباره' }));
    expect(await screen.findByRole('button', { name: 'غیرفعال‌کردن مشتری' })).toBeEnabled();
  });
});
