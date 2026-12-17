import { afterEach, describe, expect, it, vi } from 'vitest';
import { useState } from 'react';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import App from './App';
import { BusinessLists } from './BusinessLists';
import type { BusinessSection } from './BusinessLists';

vi.mock('./ProvisioningForm', async () => {
  const React = await import('react');
  return {
    ProvisioningForm: ({ onNavigateSection }: { onNavigateSection?: (section: 'installations' | 'licenses') => void }) => {
      const [companyName, setCompanyName] = React.useState('');
      return (
        <div>
          <label>نام شرکت حسابداری
            <input value={companyName} onChange={event => setCompanyName(event.target.value)} />
          </label>
          <button type="button" onClick={() => onNavigateSection?.('installations')}>رفتن به مدیریت نصب‌ها</button>
        </div>
      );
    },
  };
});

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body, text: async () => JSON.stringify(body) };
}

/**
 * Customer row actions live in an RTL overflow menu: open the row menu, then choose the item. The
 * menu is the only place a row-level write is offered, so the tests drive the same path an
 * operator does instead of reaching for a button that no longer exists.
 */
async function chooseCustomerAction(customerName: string, action: string) {
  fireEvent.click(await screen.findByRole('button', { name: `عملیات مشتری ${customerName}` }));
  const menu = await screen.findByRole('menu', { name: `عملیات مشتری ${customerName}` });
  fireEvent.click(within(menu).getByRole('menuitem', { name: action }));
}

describe('Vendor control plane shell', () => {
  it('shows the Persian sign-in screen when no session exists', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({}, 401)));
    render(<App />);
    expect(await screen.findByRole('heading', { name: 'به پنل مرکزی وارد شوید' })).toBeInTheDocument();
    expect(screen.getByLabelText(/نام کاربری یا ایمیل/)).toBeRequired();
    expect(screen.getByLabelText(/نام کاربری یا ایمیل/)).toHaveAttribute('dir', 'auto');
    expect(screen.getByLabelText(/^رمز عبور/)).toHaveAttribute('dir', 'ltr');
    expect(screen.queryByText(/PowerShell/i)).not.toBeInTheDocument();
  });

  it('replaces manual PowerShell instructions with graphical onboarding when no central admin exists', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(response({}, 401));
      if (url === '/api/bootstrap/status') {
        return Promise.resolve(
          response({
            requiresBootstrap: true,
            canBootstrap: true,
            requiresOperatorSecret: false,
            deploymentPosture: 'development-loopback',
            emailProviderConfigured: false,
          }),
        );
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);
    expect(await screen.findByRole('heading', { name: 'به فرانو خوش آمدید' })).toBeInTheDocument();
    expect(
      screen.getByText('برای شروع مدیریت سامانه، حساب مدیر مرکزی خود را ایجاد کنید.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /راه‌اندازی اولیه فرانو/ })).toBeEnabled();
    expect(screen.queryByText('اولین بار است؟ ساخت مدیر مرکزی')).not.toBeInTheDocument();
    expect(screen.queryByText(/bootstrap-admin/)).not.toBeInTheDocument();
    expect(screen.queryByText(/Read-Host/)).not.toBeInTheDocument();
  });

  it('moves to TOTP only after the real password endpoint requests a second factor', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({}, 401))
      .mockResolvedValueOnce(response({ requiresBootstrap: false, canBootstrap: false }))
      .mockResolvedValueOnce(response({ requestToken: 'test-token' }))
      .mockResolvedValueOnce(response({ requiresSecondFactor: true, method: 'totp' }));
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);
    fireEvent.change(await screen.findByLabelText(/نام کاربری یا ایمیل/), { target: { value: 'vendor-admin' } });
    fireEvent.change(screen.getByLabelText(/^رمز عبور/), { target: { value: 'not-a-real-password' } });
    fireEvent.click(screen.getByRole('button', { name: /ادامه و تأیید هویت/ }));
    expect(await screen.findByLabelText(/کد احراز هویت/)).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/password', expect.objectContaining({ method: 'POST' }));
  });

  it('shows why sign-in waits when the server reports the database schema is behind', async () => {
    const message = 'به‌روزرسانی خودکار دیتابیس در حال انجام است. چند لحظه بعد دوباره تلاش کنید.';
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({}, 401))
      .mockResolvedValueOnce(response({ requiresBootstrap: false, canBootstrap: false }))
      .mockResolvedValueOnce(response({ requestToken: 'test-token' }))
      .mockResolvedValueOnce(response({ error: 'schema_update_required', message }, 503));
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);
    fireEvent.change(await screen.findByLabelText(/نام کاربری یا ایمیل/), { target: { value: 'vendor-admin' } });
    fireEvent.change(screen.getByLabelText(/^رمز عبور/), { target: { value: 'not-a-real-password' } });
    fireEvent.click(screen.getByRole('button', { name: /ادامه و تأیید هویت/ }));
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.queryByText('schema_update_required')).not.toBeInTheDocument();
  });

  it('shows the reviewed-migration warning with its read-only next step on sign-in', async () => {
    const message = 'به‌روزرسانی در انتظار نیازمند بازبینی دستی است. روی سرور فرمان database-status را اجرا کنید.';
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({}, 401))
      .mockResolvedValueOnce(response({ requiresBootstrap: false, canBootstrap: false }))
      .mockResolvedValueOnce(response({ requestToken: 'test-token' }))
      .mockResolvedValueOnce(response({ error: 'schema_review_required', message }, 503));
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);
    fireEvent.change(await screen.findByLabelText(/نام کاربری یا ایمیل/), { target: { value: 'vendor-admin' } });
    fireEvent.change(screen.getByLabelText(/^رمز عبور/), { target: { value: 'not-a-real-password' } });
    fireEvent.click(screen.getByRole('button', { name: /ادامه و تأیید هویت/ }));
    expect(await screen.findByText(message)).toBeInTheDocument();
    expect(screen.getByText('دیتابیس آماده نیست')).toBeInTheDocument();
    expect(screen.queryByText('schema_review_required')).not.toBeInTheDocument();
  });

  it('offers passkey sign-in and explains when WebAuthn is unavailable', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({}, 401)));
    render(<App />);
    expect(await screen.findByRole('button', { name: /ورود با کلید عبور/ })).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /ورود با کلید عبور/ }));
    expect(await screen.findByRole('alert')).toHaveTextContent('HTTPS');
  });

  it('requires the initial password change before showing the management workspace', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ userName: 'vendor-admin', totpEnabled: true, passkeyCount: 0, mustChangePassword: true }))
      .mockResolvedValueOnce(response({ requestToken: 'csrf-token' }))
      .mockResolvedValueOnce(response({ changed: true, mustChangePassword: false }))
      .mockResolvedValueOnce(response({ userName: 'vendor-admin', totpEnabled: true, passkeyCount: 0, mustChangePassword: false }));
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    expect(await screen.findByRole('heading', { name: 'تغییر گذرواژه اولیه' })).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/گذرواژه فعلی/), { target: { value: 'Secure-Vendor#2026' } });
    fireEvent.change(screen.getByLabelText(/^گذرواژه جدید/), { target: { value: 'Changed-Vendor#2026-Strong' } });
    fireEvent.change(screen.getByLabelText(/تکرار گذرواژه جدید/), { target: { value: 'Changed-Vendor#2026-Strong' } });
    fireEvent.click(screen.getByRole('button', { name: 'تغییر گذرواژه و ادامه' }));

    expect(await screen.findByRole('heading', { name: 'مرکز کنترل فرانو' })).toBeInTheDocument();
    expect(screen.getByText('وضعیت عملیاتی Vendor')).toBeInTheDocument();
    // D-109: single-operator decisions are the V1 contract — the overview must not present
    // two-person (Maker/Checker) review as an active V1 capability.
    expect(screen.getByText(/درخواست راه‌اندازی نسخه ۴، تصمیم‌گیری مجوز-محور با ثبت Audit/)).toBeInTheDocument();
    expect(screen.getByText(/همان اپراتور مجاز می‌تواند درخواست را تصمیم‌گیری کند و دو اپراتور متفاوت پیش‌نیاز نیست/)).toBeInTheDocument();
    expect(screen.getByText('تصمیم‌گیری درخواست‌ها')).toBeInTheDocument();
    expect(screen.queryByText(/Maker\/Checker برای صدور/)).not.toBeInTheDocument();
    expect(screen.queryByText('تأیید دو نفره')).not.toBeInTheDocument();
    // D-107: SoftwareProtected signing (Windows CNG/Certificate Store) is allowed in V1 and
    // external HSM is NOT a prerequisite — but production readiness stays fail-closed until
    // the real operational controls on the target host are verified.
    expect(screen.getByText(/امضای SoftwareProtected با Windows CNG و Certificate Store/)).toBeInTheDocument();
    expect(screen.getByText(/HSM\/KMS خارجی پیش‌نیاز نیست/)).toBeInTheDocument();
    expect(screen.getByText(/SoftwareProtected به‌تنهایی Production Ready نیست/)).toBeInTheDocument();
    expect(screen.getByText(/Key Ceremony واقعی، ACL هویت سرویس، Trust Store، Rotation گواهی و آزمون بازیابی روی میزبان هدف/)).toBeInTheDocument();
    expect(screen.getByText('امضای Production')).toBeInTheDocument();
    expect(screen.queryByText(/تا تأمین HSM واقعی/)).not.toBeInTheDocument();
    expect(screen.getByText('مدیریت تجاری')).toBeInTheDocument();
    expect(screen.getByText('Provisioning v4')).toBeInTheDocument();
    expect(screen.queryByText('نمای آماری در مرحله بعد')).not.toBeInTheDocument();
    expect(screen.queryByText('نسخه اولیه رابط')).not.toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/change-password', expect.objectContaining({ method: 'POST', cache: 'no-store' }));
  });

  it('keeps TOTP setup secrets in the active UI flow and confirms enrollment through the API', async () => {
    const storageWrite = vi.spyOn(Storage.prototype, 'setItem');
    let meCalls = 0;
    let csrfCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/system/schema') {
        return Promise.resolve(
          response({ mode: 'Off', state: 'UpToDate', pending: [], pendingCount: 0, canApply: false, failureCode: null, lastApply: null }),
        );
      }
      if (url === '/api/auth/me') {
        meCalls += 1;
        return Promise.resolve(
          response({ userName: 'vendor-admin', totpEnabled: meCalls > 1, passkeyCount: 1 }),
        );
      }
      if (url === '/api/auth/antiforgery') {
        csrfCalls += 1;
        return Promise.resolve(response({ requestToken: csrfCalls === 1 ? 'csrf-one' : 'csrf-two' }));
      }
      if (url === '/api/auth/totp/setup') {
        return Promise.resolve(response({ sharedKey: 'TESTSHAREDKEY', authenticatorUri: 'otpauth://totp/test' }));
      }
      if (url === '/api/auth/totp/confirm') {
        return Promise.resolve(response({ enabled: true }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);
    fireEvent.click(await screen.findByRole('button', { name: /راه‌اندازی TOTP/ }));
    expect(await screen.findByText('•••• •••• •••• ••••')).toBeInTheDocument();
    expect(screen.queryByText('TESTSHAREDKEY')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /نمایش موقت کلید احراز هویت/ }));
    expect(await screen.findByText('TESTSHAREDKEY')).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText(/کد شش‌رقمی برای تأیید/), { target: { value: '123456' } });
    fireEvent.click(screen.getByRole('button', { name: 'تأیید و فعال‌سازی TOTP' }));
    expect(await screen.findByText('احراز هویت TOTP فعال شد. کلید مشترک را از این صفحه خارج نکنید.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/totp/confirm', expect.objectContaining({ method: 'POST', cache: 'no-store' }));
    expect(storageWrite).not.toHaveBeenCalled();
  });
  it('collapses the sidebar to an icon rail, keeps names accessible and remembers the choice', async () => {
    window.localStorage.removeItem('vendor.nav.collapsed');
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input) === '/api/auth/me') return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true }));
      return Promise.resolve(response({}, 404));
    }));
    const { container, unmount } = render(<App />);

    const toggle = await screen.findByRole('button', { name: 'جمع کردن نوار کناری' });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    expect(toggle).toHaveAttribute('aria-controls', 'vendor-sidebar');
    expect(container.querySelector('.workspace')).not.toHaveClass('nav-collapsed');
    expect(container.querySelector('header.topbar')).toBeInTheDocument();

    fireEvent.click(toggle);
    const reopen = screen.getByRole('button', { name: 'باز کردن نوار کناری' });
    expect(reopen).toHaveAttribute('aria-expanded', 'false');
    expect(container.querySelector('.workspace')).toHaveClass('nav-collapsed');
    // Labels stay in the DOM (hidden visually by CSS), so each item keeps its accessible name and a tooltip.
    const nav = screen.getByRole('navigation', { name: 'منوی اصلی' });
    expect(nav.querySelectorAll('.nav-label').length).toBeGreaterThan(0);
    expect(nav.querySelector('button[title]')).not.toBeNull();
    expect(window.localStorage.getItem('vendor.nav.collapsed')).toBe('1');

    unmount();
    const second = render(<App />);
    await screen.findByRole('button', { name: 'باز کردن نوار کناری' });
    expect(second.container.querySelector('.workspace')).toHaveClass('nav-collapsed');
    window.localStorage.removeItem('vendor.nav.collapsed');
  });

  it('loads real customer data and follows server pagination metadata', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: ['vendor.customers.read'] }));
      if (url.startsWith('/api/vendor/customers/')) {
        const page = Number(new URL(url, 'http://localhost').searchParams.get('page'));
        return Promise.resolve(response({
          items: [{ id: 'customer-1', customerNumber: 'C-001', legalName: 'شرکت نمونه', displayName: 'نمونه', status: 'Active',
            tenantView: { derivedFrom: 'customer-account', workspaceReference: 'C-001', status: 'Active' },
            createdAtUtc: '2026-10-27T08:00:00Z' }],
          page, pageSize: 25, totalCount: 26, totalPages: 2, hasPreviousPage: page > 1, hasNextPage: page < 2,
        }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مشتریان تجاری' }));
    expect(await screen.findByText('شرکت نمونه')).toBeInTheDocument();
    expect(screen.getByText(/مشتق از حساب مشتری — مرجع: C-001 — وضعیت: فعال/)).toBeInTheDocument();
    expect(screen.getByRole('columnheader', { name: 'فضای کاری (مشتق از حساب مشتری)' })).toBeInTheDocument();
    expect(screen.getByText(/تعداد کل:/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: /بعدی/ }));
    await screen.findByText('شرکت نمونه');
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/customers/?page=2&pageSize=25', expect.objectContaining({ credentials: 'same-origin', cache: 'no-store' }));
  });

  it('submits installation status changes for approval with a fresh token and RowVersion', async () => {
    const installationPage = {
      items: [{ id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=', installationCode: 'INS-001',
        name: 'نصب عملیاتی', environment: 'Production', status: 'Active', createdAtUtc: '2026-10-27T08:00:00Z', lastSeenAtUtc: null }],
      page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/approvals/status-change') return Promise.resolve(response({ id: 'approval-1', status: 'Pending' }, 202));
      if (url.startsWith('/api/vendor/installations/')) return Promise.resolve(response(installationPage));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-status' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<BusinessLists section="installations" permissions={['vendor.installations.manage', 'vendor.approvals.request']} />);

    fireEvent.click(await screen.findByRole('button', { name: 'تعلیق نصب نصب عملیاتی' }));
    expect(await screen.findByRole('status')).toHaveTextContent('درخواست تغییر وضعیت نصب برای تأیید مدیر دیگر ثبت شد.');
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/approvals/status-change', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-status' },
      body: JSON.stringify({ resourceType: 'installation', resourceId: 'installation-1', targetStatus: 'Suspended', rowVersion: 'AQIDBAUGBwg=' }),
    }));
  });

  it('explains stale RowVersion when an installation status change conflicts', async () => {
    const installationPage = {
      items: [{ id: 'installation-1', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=', installationCode: 'INS-001',
        name: 'نصب عملیاتی', environment: 'Production', status: 'Active', createdAtUtc: '2026-10-27T08:00:00Z', lastSeenAtUtc: null }],
      page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/approvals/status-change') return Promise.resolve(response({ error: 'stale_row_version' }, 409));
      if (url.startsWith('/api/vendor/installations/')) return Promise.resolve(response(installationPage));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-status' }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<BusinessLists section="installations" permissions={['vendor.installations.manage', 'vendor.approvals.request']} />);

    fireEvent.click(await screen.findByRole('button', { name: 'تعلیق نصب نصب عملیاتی' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('اطلاعات نصب تغییر کرده است؛ فهرست را تازه‌سازی کنید.');
  });

  it('allows contract edits only for Draft records and requires customer-read to create', async () => {
    const contractPage = {
      items: [
        { id: 'contract-draft', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=', contractNumber: 'CTR-DRAFT',
          status: 'Draft', startsAtUtc: '2026-10-27T00:00:00Z', endsAtUtc: null, currencyCode: 'IRR', createdAtUtc: '2026-10-27T08:00:00Z' },
        { id: 'contract-active', customerId: 'customer-1', rowVersion: 'AQIDBAUGBwg=', contractNumber: 'CTR-ACTIVE',
          status: 'Active', startsAtUtc: '2026-10-27T00:00:00Z', endsAtUtc: null, currencyCode: 'IRR', createdAtUtc: '2026-10-27T08:00:00Z' },
      ],
      page: 1, pageSize: 25, totalCount: 2, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
    };
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response(contractPage)));
    render(<BusinessLists section="contracts" permissions={['vendor.contracts.manage']} />);

    expect(await screen.findByRole('button', { name: 'ثبت قرارداد' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'ویرایش قرارداد CTR-DRAFT' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ویرایش قرارداد CTR-ACTIVE' })).not.toBeInTheDocument();
  });

  it('shows license edit only for Draft records when the manager permission is present', async () => {
    const licensePage = {
      items: [
        { id: 'license-draft', customerId: 'customer-1', contractId: null, installationId: null, rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-DRAFT', productCode: 'FARANOU-BASE', status: 'Draft', validFromUtc: '2026-10-27T00:00:00Z', validUntilUtc: null, createdAtUtc: '2026-10-27T08:00:00Z' },
        { id: 'license-active', customerId: 'customer-1', contractId: null, installationId: null, rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-ACTIVE', productCode: 'FARANOU-BASE', status: 'Active', validFromUtc: '2026-10-27T00:00:00Z', validUntilUtc: null, createdAtUtc: '2026-10-27T08:00:00Z' },
      ],
      page: 1, pageSize: 25, totalCount: 2, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
    };
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response(licensePage)));
    render(<BusinessLists section="licenses" permissions={['vendor.licenses.manage', 'vendor.customers.read']} />);
    expect(await screen.findByRole('button', { name: 'ثبت لایسنس' })).toBeEnabled();
    expect(screen.getByRole('button', { name: 'ویرایش لایسنس LIC-DRAFT' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ویرایش لایسنس LIC-ACTIVE' })).not.toBeInTheDocument();
  });

  it('preserves v3 subjects and deployment metadata when editing a Draft from the list', async () => {
    const license = {
      id: 'license-v3', customerId: 'customer-1', contractId: null, installationId: 'installation-1',
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-V3', productCode: 'FARANOU-BASE', status: 'Draft',
      licenseKind: 'term', maxCompanies: 1, subsystems: [], companies: [], graceDays: 0,
      formatVersion: 3, deploymentModel: 'cloud', planCode: 'standard', lastIssuedSequence: 0,
      subjects: [{ subjectReference: 'subject-1', subjectKind: 'individual', descriptor: 'فرد ذخیره‌شده',
        modules: [], moduleTerms: [], features: [] }],
      validFromUtc: '2026-10-27T00:00:00Z', validUntilUtc: '2027-10-27T00:00:00Z', createdAtUtc: '2026-10-27T08:00:00Z',
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/licenses/')) return Promise.resolve(response({
        items: [license], page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
      }));
      if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response({
        products: [], resolvedProductCode: 'FARANOU-BASE', plan: { code: 'standard', label: 'پایه', defaultMaxCompanies: 1, maxCompaniesCeiling: 100 }, plans: [],
      }));
      if (url.startsWith('/api/vendor/license-subjects/')) return Promise.resolve(response({
        items: [], page: 1, pageSize: 100, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false,
      }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<BusinessLists section="licenses" permissions={['vendor.licenses.manage']} />);
    fireEvent.click(await screen.findByRole('button', { name: 'ویرایش لایسنس LIC-V3' }));

    expect(await screen.findByRole('heading', { name: 'Subjectهای خریداری‌شده (v3)' }, { timeout: 10_000 })).toBeInTheDocument();
    expect(screen.getByLabelText('شناسه توصیفی Subject 1')).toHaveValue('فرد ذخیره‌شده');
    expect(screen.getByLabelText('نوع لایسنس')).toHaveValue('term');
    expect(screen.getByLabelText('مهلت ارفاق (روز، حداکثر ۹۰)')).toHaveValue(0);
    expect(document.querySelector('input[type="date"]')).toBeNull();
  }, 15_000); // The full-suite Windows worker can be slow to transform the lazily loaded form.

  it('shows a permission-specific message when a business list returns 403', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: ['vendor.contracts.read'] }));
      if (url.startsWith('/api/vendor/contracts/')) return Promise.resolve(response({}, 403));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'اشتراک‌ها و قراردادها' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('حساب شما مجوز مشاهده این بخش را ندارد.');
  });

  it('returns to sign-in with an explanation when a business API reports an expired session', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: ['vendor.contracts.read'] }));
      if (url.startsWith('/api/vendor/contracts')) return Promise.resolve(response({}, 401));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'اشتراک‌ها و قراردادها' }));
    expect(await screen.findByText('نشست شما پایان یافت')).toBeInTheDocument();
    expect(screen.getByText(/۳۰ دقیقه عدم فعالیت/)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'به پنل مرکزی وارد شوید' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'اشتراک‌ها و قراردادها' })).not.toBeInTheDocument();
  });

  it('shows a truthful empty state when the API returns no records', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: ['vendor.licenses.read'] }));
      if (url.startsWith('/api/vendor/licenses/')) return Promise.resolve(response({
        items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false,
      }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'مجوزها و لایسنس‌ها' }));
    expect(await screen.findByText('رکوردی برای نمایش وجود ندارد')).toBeInTheDocument();
  });

  it('loads the installations section from its own API endpoint', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') return Promise.resolve(response({ userName: 'vendor-admin', totpEnabled: true, permissions: ['vendor.installations.read'] }));
      if (url.startsWith('/api/vendor/installations/')) return Promise.resolve(response({
        items: [{ id: 'installation-1', installationCode: 'INS-001', name: 'نصب عملیاتی', environment: 'Production', status: 'Active', createdAtUtc: '2026-10-27T08:00:00Z', lastSeenAtUtc: null }],
        page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
      }));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'نصب‌ها' }));
    expect(await screen.findByText('INS-001')).toBeInTheDocument();
    expect(screen.getByText('عملیاتی')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/installations/?page=1&pageSize=25', expect.objectContaining({ credentials: 'same-origin' }));
  });

  it('hides customer write controls when the session lacks the manage permission', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({
      items: [], page: 1, pageSize: 25, totalCount: 0, totalPages: 0, hasPreviousPage: false, hasNextPage: false,
    })));
    render(<BusinessLists section="customers" permissions={['vendor.customers.read']} />);

    expect(await screen.findByText('رکوردی برای نمایش وجود ندارد')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'ثبت مشتری' })).not.toBeInTheDocument();
  });

  it('shows customer create and edit controls only with the manage permission', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({
      items: [{ id: 'customer-1', rowVersion: 'AQIDBAUGBwg=', customerNumber: 'C-001', legalName: 'شرکت نمونه', displayName: 'نمونه', status: 'Active' }],
      page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
    })));
    render(<BusinessLists section="customers" permissions={['vendor.customers.manage']} />);

    expect(await screen.findByRole('button', { name: 'ثبت مشتری' })).toBeInTheDocument();
    // Row-level edits are offered from the row menu, not as a fifth button in the row.
    fireEvent.click(await screen.findByRole('button', { name: 'عملیات مشتری نمونه' }));
    expect(await screen.findByRole('menuitem', { name: 'ویرایش اطلاعات' })).toBeInTheDocument();
  });


  it('preserves an in-progress setup form when navigating to installation prerequisites', async () => {
    const customerPage = {
      items: [{ id: 'customer-1', customerNumber: 'C-001', legalName: 'شرکت نمونه', displayName: 'نمونه', status: 'Active', rowVersion: 'AQIDBAUGBwg=' }],
      page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false,
    };
    const installationPage = { items: [{ id: 'install-1', customerId: 'customer-1', installationCode: 'INS-001', name: 'نصب اصلی', environment: 'Production', status: 'Active', createdAtUtc: '2026-10-27T08:00:00Z' }], page: 1, pageSize: 25, totalCount: 1, totalPages: 1, hasPreviousPage: false, hasNextPage: false };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/vendor/customers/?page=1&pageSize=25') return Promise.resolve(response(customerPage));
      if (url === '/api/vendor/installations/?page=1&pageSize=25') return Promise.resolve(response(installationPage));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    function NavigationHarness() {
      const [section, setSection] = useState<BusinessSection>('customers');
      // A host must run the accepted-navigation hook: the retained prerequisite hop of the setup form
      // is only recorded once the guard accepted the move.
      return <BusinessLists section={section} permissions={['vendor.customers.read', 'vendor.customers.manage', 'vendor.installations.read', 'vendor.installations.manage']}
        onNavigateSection={(target, options) => { options?.onAccepted?.(); setSection(target); }} />;
    }

    render(<NavigationHarness />);
    await chooseCustomerAction('نمونه', 'تنظیم راه‌اندازی نصب');
    const companyName = await screen.findByRole('textbox', { name: 'نام شرکت حسابداری' });
    fireEvent.change(companyName, { target: { value: 'شرکت در حال راه‌اندازی' } });
    fireEvent.click(await screen.findByRole('button', { name: 'رفتن به مدیریت نصب‌ها' }));

    expect(await screen.findByRole('heading', { name: 'نصب‌ها' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /تنظیم راه‌اندازی مشتری/ })).not.toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'نام شرکت حسابداری' })).toHaveValue('شرکت در حال راه‌اندازی');
  });

  it('warns before switching sections when a form holds unsaved changes', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(response({
          userName: 'vendor-admin', totpEnabled: true,
          permissions: ['vendor.customers.read', 'vendor.customers.manage', 'vendor.administrators.manage'],
        }));
      }
      return Promise.resolve(response({}, 404));
    }));
    render(<App />);

    fireEvent.click(await screen.findByRole('button', { name: 'راه‌اندازی مشتری جدید' }));
    const nameField = await screen.findByLabelText('نام حقوقی');
    fireEvent.change(nameField, { target: { value: 'شرکت نمونه' } });

    // Internal navigation must warn first while the create form is unsaved.
    fireEvent.click(screen.getByRole('button', { name: 'امنیت و احراز هویت' }));
    const dialog = await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' });
    fireEvent.click(within(dialog).getByRole('button', { name: 'ماندن و بررسی' }));
    expect(screen.getByRole('button', { name: 'ثبت مشتری و ادامه' })).toBeInTheDocument();
    expect(nameField).toHaveValue('شرکت نمونه');

    // Confirming the warning performs the section switch.
    fireEvent.click(screen.getByRole('button', { name: 'امنیت و احراز هویت' }));
    fireEvent.click(within(await screen.findByRole('dialog', { name: 'تغییرات ذخیره‌نشده' }))
      .getByRole('button', { name: 'ادامه با وجود تغییرات ذخیره‌نشده' }));
    await waitFor(() => expect(screen.queryByRole('button', { name: 'ثبت مشتری و ادامه' })).not.toBeInTheDocument());
  });

});
