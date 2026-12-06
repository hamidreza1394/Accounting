import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { LicenseForm } from './LicenseForm';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

function page<T>(items: T[]) {
  return { items, page: 1, pageSize: 100, totalCount: items.length, totalPages: items.length ? 1 : 0,
    hasPreviousPage: false, hasNextPage: false };
}

const customerPage = page([{ id: 'customer-1', customerNumber: 'C-001', displayName: 'شرکت نمونه' }]);
const contractPage = page([{ id: 'contract-1', customerId: 'customer-1', contractNumber: 'CTR-001', status: 'Draft' }]);
const installationPage = page([{ id: 'installation-1', customerId: 'customer-1', installationCode: 'INST-001', name: 'نصب اصلی', status: 'Active' }]);

/** Server-owned product catalog + plan policy the form always loads before enabling the product pick. */
const productCatalog = {
  products: [
    { code: 'FARANOU', title: 'سامانه جامع فرانو', includedSubsystems: ['accounting', 'inventory', 'sales', 'treasury', 'payroll'],
      defaultMaxCompanies: 5, maxCompaniesCeiling: 100, defaultMaxUsers: 25, maxUsersCeiling: 500, isDefault: true, companyModuleCode: null },
    { code: 'FARANOU-BASE', title: 'هسته حسابداری فرانو', includedSubsystems: ['accounting', 'treasury'],
      defaultMaxCompanies: 1, maxCompaniesCeiling: 10, defaultMaxUsers: 10, maxUsersCeiling: 100, isDefault: false, companyModuleCode: null },
  ],
};

describe('Vendor license metadata form', () => {
  it('keeps native browser constraint validation enabled', () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) =>
      String(input).endsWith('/product-catalog') ? Promise.resolve(response(productCatalog)) : Promise.resolve(response({}, 404))));
    render(<LicenseForm canReadCustomers canReadContracts canReadInstallations onCancel={vi.fn()} onSaved={vi.fn()} />);

    const form = screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');
  });

  it('creates a Draft license with server-generated number, catalog product, plan-seeded limits and fresh antiforgery', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/product-catalog')) return Promise.resolve(response(productCatalog));
      if (url.startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customerPage));
      if (url.startsWith('/api/vendor/contracts/?')) return Promise.resolve(response(contractPage));
      if (url.startsWith('/api/vendor/installations/?')) return Promise.resolve(response(installationPage));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-license' }));
      if (url === '/api/vendor/licenses/' && init?.method === 'POST') {
        return Promise.resolve(response({ id: 'license-1', status: 'Draft', licenseNumber: 'LIC-0001' }, 201));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<LicenseForm canReadCustomers canReadContracts canReadInstallations onCancel={vi.fn()} onSaved={onSaved} />);
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'مشتری تجاری' })).toHaveValue('customer-1'));
    const contractSelect = await screen.findByRole('combobox', { name: 'قرارداد مرتبط (اختیاری)' });
    const installationSelect = await screen.findByRole('combobox', { name: 'نصب مرتبط (اختیاری)' });
    await waitFor(() => expect(screen.getByRole('option', { name: 'CTR-001 — Draft' })).toBeInTheDocument());
    await waitFor(() => expect(screen.getByRole('option', { name: 'INST-001 — نصب اصلی (Active)' })).toBeInTheDocument());

    // The license number is never typed: it is displayed as a server-owned auto value.
    expect(screen.getByText('پس از ذخیره به‌صورت خودکار اختصاص می‌یابد')).toBeInTheDocument();
    // The product defaults to the catalog's default product and seeds the plan limits.
    await waitFor(() => expect(screen.getByRole('combobox', { name: /محصول/ })).toHaveValue('FARANOU'));
    expect(screen.getByLabelText('حداکثر شرکت')).toHaveValue(5);
    expect(screen.getByLabelText('حداکثر کاربران')).toHaveValue(25);
    expect(screen.getByLabelText('نوع لایسنس')).toHaveValue('term');
    // Nothing is pre-selected in the six-subsystem list.
    expect(screen.getByLabelText('حسابداری')).not.toBeChecked();
    expect(screen.queryByLabelText(/کد قدیمی finance/)).not.toBeInTheDocument();

    const productSelect = screen.getByRole('combobox', { name: /محصول/ });
    fireEvent.change(productSelect, { target: { value: 'FARANOU' } });
    fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '25' } });
    fireEvent.click(screen.getByLabelText('حسابداری'));
    fireEvent.click(screen.getByLabelText('فروش'));
    fireEvent.change(screen.getByLabelText('تاریخ شروع اعتبار'), { target: { value: '۱۴۰۵/۰۸/۰۵' } });
    fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '۱۴۰۶/۰۸/۰۴' } });
    fireEvent.change(contractSelect, { target: { value: 'contract-1' } });
    fireEvent.change(installationSelect, { target: { value: 'installation-1' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/contracts/?customerId=customer-1&page=1&pageSize=100',
      expect.objectContaining({ credentials: 'same-origin', cache: 'no-store' }));
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100',
      expect.objectContaining({ credentials: 'same-origin', cache: 'no-store' }));
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/antiforgery', expect.objectContaining({
      credentials: 'same-origin', cache: 'no-store',
    }));
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/licenses/', expect.objectContaining({
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-license' },
      body: JSON.stringify({
        customerId: 'customer-1',
        contractId: 'contract-1',
        installationId: 'installation-1',
        // No licenseNumber on create: the backend generates the unique LIC-#### value.
        productCode: 'FARANOU',
        licenseKind: 'term',
        maxCompanies: 25,
        maxUsers: 25,
        subsystems: ['accounting', 'sales'],
        graceDays: 30,
        internalNotes: null,
        validFromUtc: '2026-10-27T00:00:00.000Z',
        validUntilUtc: '2027-10-26T00:00:00.000Z',
      }),
    }));
  });

  it('explains an empty catalog precisely instead of fabricating a product', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) =>
      String(input).endsWith('/product-catalog') ? Promise.resolve(response({ products: [] })) : Promise.resolve(response({}, 404))));
    render(<LicenseForm canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(await screen.findByText(/کاتالوگ محصول خالی است/)).toBeInTheDocument();
    expect(screen.queryByRole('combobox', { name: /محصول/ })).toBeDisabled();
  });

  it('preserves existing references and RowVersion when the operator cannot read reference lists', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-edit-license' }));
      if (url === '/api/vendor/licenses/license-1' && init?.method === 'PUT') {
        return Promise.resolve(response({ id: 'license-1', status: 'Draft' }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<LicenseForm initial={{
      id: 'license-1', customerId: 'customer-1', contractId: 'contract-1', installationId: 'installation-1',
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU-BASE',
      licenseKind: 'perpetual', maxCompanies: 10, maxUsers: 20, subsystems: ['finance'], graceDays: 30,
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={onSaved} />);

    // The stored number is shown read-only and the legacy finance subsystem is marked, not re-offered.
    expect(screen.getByText('LIC-001')).toBeInTheDocument();
    expect(screen.getByText(/کد قدیمی «finance» دارد/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/licenses/license-1', expect.objectContaining({
      method: 'PUT',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-edit-license' },
      body: JSON.stringify({
        contractId: 'contract-1',
        installationId: 'installation-1',
        licenseNumber: 'LIC-001',
        productCode: 'FARANOU-BASE',
        licenseKind: 'perpetual',
        maxCompanies: 10,
        maxUsers: 20,
        subsystems: ['finance'],
        graceDays: 30,
        internalNotes: null,
        validFromUtc: '2026-01-01T00:00:00.000Z',
        validUntilUtc: null,
        rowVersion: 'AQIDBAUGBwg=',
      }),
    }));
  });

  it('demands the dedicated limits permission and a change reason when a protected limit changes', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-limits' }));
      if (url === '/api/vendor/licenses/license-1' && init?.method === 'PUT') {
        return Promise.resolve(response({ id: 'license-1', status: 'Draft' }));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm initial={{
      id: 'license-1', customerId: 'customer-1', contractId: null, installationId: null,
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU',
      licenseKind: 'perpetual', maxCompanies: 5, maxUsers: 25, subsystems: ['accounting'], graceDays: 30,
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false} canManageLimits={false}
      onCancel={vi.fn()} onSaved={onSaved} />);

    expect(screen.getAllByText(/تغییر این مقدار به مجوز جداگانهٔ «مدیریت سقف‌های لایسنس» نیاز دارد/).length).toBe(2);
    expect(screen.getByLabelText('حداکثر شرکت')).toBeDisabled();
    expect(screen.getByLabelText('حداکثر کاربران')).toBeDisabled();

    // With the permission the reason field appears as soon as a limit changes, and blocks submission.
    cleanup();
    render(<LicenseForm initial={{
      id: 'license-1', customerId: 'customer-1', contractId: null, installationId: null,
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU',
      licenseKind: 'perpetual', maxCompanies: 5, maxUsers: 25, subsystems: ['accounting'], graceDays: 30,
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false} canManageLimits
      onCancel={vi.fn()} onSaved={onSaved} />);
    fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '10' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('ثبت دلیل تغییر الزامی است');
    expect(fetchMock).not.toHaveBeenCalledWith('/api/auth/antiforgery', expect.anything());

    fireEvent.change(screen.getByLabelText('دلیل تغییر سقف‌ها'), { target: { value: 'افزایش شعب مشتری طبق قرارداد جدید' } });
    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    const put = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT')!;
    const body = JSON.parse(String(put[1]?.body));
    expect(body).toMatchObject({ maxCompanies: 10, limitsChangeReason: 'افزایش شعب مشتری طبق قرارداد جدید' });
  });

  it('prevents creation without customer-read permission before any mutation', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) =>
      String(input).endsWith('/product-catalog') ? Promise.resolve(response(productCatalog)) : Promise.resolve(response({}, 404))));
    render(<LicenseForm canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' })).toBeDisabled();
    expect(screen.getByRole('alert')).toHaveTextContent('برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.');
  });

  it('rejects impossible calendar dates before sending a mutation', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input).endsWith('/product-catalog')) return Promise.resolve(response(productCatalog));
      if (String(input).startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customerPage));
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    await waitFor(() => expect(screen.getByRole('combobox', { name: 'مشتری تجاری' })).toHaveValue('customer-1'));
    fireEvent.change(screen.getByLabelText('تاریخ شروع اعتبار'), { target: { value: '1404/12/30' } });

    expect(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' })).toBeDisabled();
    expect(fetchMock).not.toHaveBeenCalledWith('/api/auth/antiforgery', expect.anything());
    expect(fetchMock).not.toHaveBeenCalledWith('/api/vendor/licenses/', expect.anything());
  });

  it('explains stale RowVersion conflicts without claiming the license was saved', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-stale' }));
      if (url === '/api/vendor/licenses/license-1' && init?.method === 'PUT') {
        return Promise.resolve(response({ error: 'stale_row_version' }, 409));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm initial={{
      id: 'license-1', customerId: 'customer-1', contractId: null, installationId: null,
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU',
      licenseKind: 'perpetual', maxCompanies: 5, subsystems: ['accounting'], graceDays: 30,
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('لایسنس تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.');
  });

  it('does not permit metadata edits after Draft', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm initial={{
      id: 'license-1', customerId: 'customer-1', contractId: null, installationId: null,
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU-BASE',
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Active',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByRole('alert')).toHaveTextContent('فقط لایسنس پیش‌نویس قابل ویرایش است');
    expect(screen.getByRole('button', { name: 'ذخیره تغییرات' })).toBeDisabled();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  describe('company-scoped (v2) entitlements', () => {
    const createButton = 'ثبت لایسنس پیش‌نویس';

    function createFetch(onPost?: (init: RequestInit) => unknown, postStatus = 201) {
      return vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.endsWith('/product-catalog')) return Promise.resolve(response(productCatalog));
        if (url.startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customerPage));
        if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-v2' }));
        if (url === '/api/vendor/licenses/' && init?.method === 'POST') {
          return Promise.resolve(response(onPost ? onPost(init) : { id: 'l1' }, postStatus));
        }
        return Promise.resolve(response({}, 404));
      });
    }

    async function renderCreate(onSaved = vi.fn()) {
      render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
        onCancel={vi.fn()} onSaved={onSaved} />);
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'مشتری تجاری' })).toHaveValue('customer-1'));
      await waitFor(() => expect(screen.getByRole('combobox', { name: /محصول/ })).toHaveValue('FARANOU'));
      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '5' } });
      fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '1408/10/12' } });
      fireEvent.click(screen.getByLabelText('شرکت‌محور (v2)'));
      return onSaved;
    }

    function postedBody(fetchMock: ReturnType<typeof createFetch>) {
      const call = fetchMock.mock.calls.find(([url, init]) => String(url) === '/api/vendor/licenses/' && init?.method === 'POST');
      return call ? JSON.parse(String(call[1]?.body)) : undefined;
    }

    it('sends companies without subsystems on create and no reference for new companies', async () => {
      const fetchMock = createFetch();
      vi.stubGlobal('fetch', fetchMock);
      const onSaved = await renderCreate();
      expect(screen.queryByText('زیرسیستم‌های خریداری‌شده')).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: ' شعبه مرکزی ' } });
      fireEvent.change(screen.getByLabelText('حداکثر کاربر شرکت 1'), { target: { value: '15' } });
      fireEvent.click(screen.getByLabelText('حسابداری (accounting) — شرکت 1'));
      fireEvent.change(screen.getByLabelText('افزودن قابلیت به شرکت 1'), { target: { value: 'accounting.cost_centers' } });
      fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت انتخاب‌شده — شرکت 1' }));
      fireEvent.change(screen.getByLabelText('سقف مراکز هزینه — شرکت 1'), { target: { value: '7' } });
      fireEvent.change(screen.getByLabelText('افزودن قابلیت به شرکت 1'), { target: { value: 'accounting.budgeting' } });
      fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت انتخاب‌شده — شرکت 1' }));
      fireEvent.click(screen.getByRole('button', { name: createButton }));

      await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
      const body = postedBody(fetchMock);
      expect(body).not.toHaveProperty('subsystems');
      expect(body.companies).toEqual([{
        descriptor: 'شعبه مرکزی', modules: ['accounting'], maxUsers: 15,
        features: [
          { code: 'accounting.cost_centers', type: 'max_count', maxCount: 7 },
          { code: 'accounting.budgeting', type: 'enabled', enabled: true },
        ],
      }]);
      expect(body.companies[0]).not.toHaveProperty('companyReference');
    });

    it('rejects an empty company list and invalid maxUsers before any request', async () => {
      const fetchMock = createFetch();
      vi.stubGlobal('fetch', fetchMock);
      await renderCreate();
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      expect(await screen.findByRole('alert')).toHaveTextContent('حداقل یک شرکت');

      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'الف' } });
      for (const bad of ['0', '1000001', '1.5', '']) {
        fireEvent.change(screen.getByLabelText('حداکثر کاربر شرکت 1'), { target: { value: bad } });
        fireEvent.click(screen.getByRole('button', { name: createButton }));
        expect(await screen.findByRole('alert')).toHaveTextContent('حداکثر کاربر');
      }
      expect(fetchMock).not.toHaveBeenCalledWith('/api/auth/antiforgery', expect.anything());
      expect(postedBody(fetchMock)).toBeUndefined();
    });

    it('requires the owning module for a feature and a descriptor', async () => {
      const fetchMock = createFetch();
      vi.stubGlobal('fetch', fetchMock);
      await renderCreate();
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      expect(await screen.findByRole('alert')).toHaveTextContent('شناسه توصیفی');

      fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'ب' } });
      fireEvent.change(screen.getByLabelText('افزودن قابلیت به شرکت 1'), { target: { value: 'sales.pos' } });
      fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت انتخاب‌شده — شرکت 1' }));
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      expect(await screen.findByRole('alert')).toHaveTextContent('نیاز دارد');
      expect(postedBody(fetchMock)).toBeUndefined();

      fireEvent.click(screen.getByLabelText('فروش (sales) — شرکت 1'));
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      await waitFor(() => expect(postedBody(fetchMock)).toBeDefined());
    });

    it('warns when companies exceed maxCompanies', async () => {
      vi.stubGlobal('fetch', createFetch());
      await renderCreate();
      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '1' } });
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      expect(screen.queryByRole('status')).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      expect(screen.getByRole('status')).toHaveTextContent('بیشتر است');
    });

    it('round-trips companyReference on update, omits it for new companies and locks the scope', async () => {
      const onSaved = vi.fn();
      const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-u' }));
        if (url === '/api/vendor/licenses/license-2' && init?.method === 'PUT') return Promise.resolve(response({ id: 'license-2' }));
        return Promise.resolve(response({}, 404));
      });
      vi.stubGlobal('fetch', fetchMock);
      render(<LicenseForm initial={{
        id: 'license-2', customerId: 'customer-1', contractId: null, installationId: null,
        rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-2', productCode: 'P', licenseKind: 'perpetual',
        graceDays: 30, validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
        companies: [{ companyReference: 'ref-abc', descriptor: 'قدیمی', modules: ['inventory'], maxUsers: 4,
          features: [{ code: 'inventory.warehouses', type: 'max_count', maxCount: 3 }] }],
      }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
        onCancel={vi.fn()} onSaved={onSaved} />);

      expect(screen.getByLabelText('شرکت‌محور (v2)')).toBeChecked();
      expect(screen.getByLabelText('شرکت‌محور (v2)')).toBeDisabled();
      expect(screen.getByLabelText('سطح نصب (زیرسیستم‌ها، نسخه قدیمی)')).toBeDisabled();
      expect(screen.getByText('ref-abc')).toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 2'), { target: { value: 'جدید' } });
      fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
      await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
      const put = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT')!;
      const body = JSON.parse(String(put[1]?.body));
      expect(body).not.toHaveProperty('subsystems');
      expect(body.companies).toEqual([
        { companyReference: 'ref-abc', descriptor: 'قدیمی', modules: ['inventory'], maxUsers: 4,
          features: [{ code: 'inventory.warehouses', type: 'max_count', maxCount: 3 }] },
        { descriptor: 'جدید', modules: [], maxUsers: 1, features: [] },
      ]);
    });

    it('shows Issued company entitlements read-only (descriptor and opaque reference only)', () => {
      vi.stubGlobal('fetch', vi.fn());
      render(<LicenseForm initial={{
        id: 'license-3', customerId: 'customer-1', contractId: null, installationId: null,
        rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-3', productCode: 'P', status: 'Active',
        validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '',
        companies: [{ companyReference: 'ref-issued', descriptor: 'صادرشده', modules: null, maxUsers: null, features: null }],
      }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
        onCancel={vi.fn()} onSaved={vi.fn()} />);
      expect(screen.getByText('صادرشده')).toBeInTheDocument();
      expect(screen.getByText('ref-issued')).toBeInTheDocument();
      expect(screen.queryByRole('button', { name: 'افزودن شرکت' })).not.toBeInTheDocument();
    });

    it.each([
      ['invalid_company_entitlements', 'مجوزهای شرکت‌ها معتبر نیست'],
      ['company_entitlements_too_large', 'حجم مجوزهای شرکت‌ها'],
      ['company_reference_not_assignable', 'شناسه مرجع یکی از شرکت‌ها'],
      ['company_entitlements_required', 'باید فهرست شرکت‌ها را بفرستید'],
      ['subsystems_not_allowed_for_company_license', 'زیرسیستم‌های سطح نصب مجاز نیست'],
    ])('maps server error %s to a Persian message', async (code, text) => {
      vi.stubGlobal('fetch', createFetch(() => ({ error: code }), 400));
      await renderCreate();
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'ج' } });
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      expect(await screen.findByRole('alert')).toHaveTextContent(text);
    });

    it('keeps the legacy payload free of a companies key', async () => {
      const fetchMock = createFetch();
      vi.stubGlobal('fetch', fetchMock);
      const onSaved = vi.fn();
      render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
        onCancel={vi.fn()} onSaved={onSaved} />);
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'مشتری تجاری' })).toHaveValue('customer-1'));
      await waitFor(() => expect(screen.getByRole('combobox', { name: /محصول/ })).toHaveValue('FARANOU'));
      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '1' } });
      fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '1408/10/12' } });
      fireEvent.click(screen.getByLabelText('حسابداری'));
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
      const body = postedBody(fetchMock);
      expect(body).not.toHaveProperty('companies');
      expect(body.subsystems).toEqual(['accounting']);
    });
  });

  describe('setup wizard additions (D-127)', () => {
    it('auto-seeds plan limits, keeps the number server-owned and explains license kinds', async () => {
      const onSaved = vi.fn();
      const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.endsWith('/product-catalog')) return Promise.resolve(response(productCatalog));
        if (url.startsWith('/api/vendor/contracts/?')) return Promise.resolve(response(contractPage));
        if (url.startsWith('/api/vendor/installations/?')) return Promise.resolve(response(installationPage));
        if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
        if (url === '/api/vendor/licenses/' && init?.method === 'POST') return Promise.resolve(response({ id: 'license-5', rowVersion: 'AQ==' }, 201));
        return Promise.resolve(response({}, 404));
      });
      vi.stubGlobal('fetch', fetchMock);
      render(<LicenseForm canReadCustomers canReadContracts canReadInstallations
        fixedCustomer={{ id: 'customer-1', label: 'C-001 — شرکت نمونه' }} initialContractId="contract-1"
        onCancel={vi.fn()} onSaved={onSaved} />);

      expect(screen.queryByRole('combobox', { name: 'مشتری تجاری' })).not.toBeInTheDocument();
      expect(screen.getByText(/دائمی: بدون تاریخ پایان/)).toBeInTheDocument();
      expect(screen.getByText(/فقط توسط سرور و به‌صورت خودکار تولید می‌شود/)).toBeInTheDocument();
      await waitFor(() => expect(screen.getByRole('combobox', { name: /محصول/ })).toHaveValue('FARANOU'));
      expect(screen.getByLabelText('حداکثر شرکت')).toBeRequired();
      expect(screen.getByRole('combobox', { name: 'قرارداد مرتبط (اختیاری)' })).toHaveValue('contract-1');

      fireEvent.click(screen.getByLabelText('حسابداری'));
      fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '1408/10/12' } });
      // Native constraint validation blocks the submit while maxCompanies is empty.
      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '' } });
      fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));
      expect((screen.getByLabelText('حداکثر شرکت') as HTMLInputElement).checkValidity()).toBe(false);
      expect(fetchMock).not.toHaveBeenCalledWith('/api/vendor/licenses/', expect.anything());

      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '3' } });
      fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));
      await waitFor(() => expect(onSaved).toHaveBeenCalledWith({ id: 'license-5', rowVersion: 'AQ==' }));
      const call = fetchMock.mock.calls.find(([url, init]) => String(url) === '/api/vendor/licenses/' && init?.method === 'POST')!;
      const body = JSON.parse(String(call[1]?.body));
      expect(body).toMatchObject({ customerId: 'customer-1', contractId: 'contract-1', productCode: 'FARANOU', maxCompanies: 3, maxUsers: 25 });
      expect(body).not.toHaveProperty('licenseNumber');
    });
  });

  describe('UTC default for validFrom (F3)', () => {
    // Node reads process.env.TZ at runtime; typed locally because the browser tsconfig has no Node types.
    const env = (globalThis as unknown as { process: { env: Record<string, string | undefined> } }).process.env;
    const originalTz = env.TZ;
    afterEach(() => { vi.useRealTimers(); if (originalTz === undefined) delete env.TZ; else env.TZ = originalTz; });

    it('defaults a new license to the UTC day at 01:00 Tehran time while contracts keep the local day', async () => {
      env.TZ = 'Asia/Tehran';
      vi.useFakeTimers({ toFake: ['Date'] });
      vi.setSystemTime(new Date('2026-12-01T21:30:00.000Z')); // 2026-12-02 01:00 in Tehran
      vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response(page([]))));
      const { todayIso, todayUtcIso } = await import('@/lib/jalali');
      expect(todayUtcIso()).toBe('2026-12-01');
      expect(todayIso()).toBe('2026-12-02');

      render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
        fixedCustomer={{ id: 'customer-1', label: 'C-001' }} onCancel={vi.fn()} onSaved={vi.fn()} />);
      expect(screen.getByLabelText('تاریخ شروع اعتبار')).toHaveValue('۱۴۰۵/۰۹/۱۰');
    });
  });

  it('blocks Save while the optional end date holds invalid text and works after fixing or clearing it', () => {
    vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(response({}, 404))));
    render(<LicenseForm initial={{
      id: 'license-1', customerId: 'customer-1', contractId: '', installationId: '',
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU-BASE',
      licenseKind: 'term', maxCompanies: 10, subsystems: ['finance'], graceDays: 30,
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '2027-01-01T00:00:00Z', status: 'Draft',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
    onCancel={vi.fn()} onSaved={vi.fn()} />);

    const save = screen.getByRole('button', { name: 'ذخیره تغییرات' });
    const until = screen.getByLabelText('تاریخ پایان اعتبار (الزامی)');
    expect(save).toBeEnabled();

    fireEvent.change(until, { target: { value: '1405/1' } });
    expect(save).toBeDisabled();
    fireEvent.change(until, { target: { value: '1406/01/01' } });
    expect(save).toBeEnabled();
  });
});
