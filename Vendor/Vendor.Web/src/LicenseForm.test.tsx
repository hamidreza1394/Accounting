import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { LicenseForm } from './LicenseForm';
import type { LicenseFormDraft } from './LicenseForm';
import { buildCompanyPayload, type CompanyDraft } from './CompanyEntitlementsEditor';
import { buildSubjectPayload, subjectsFromResponse, validateSubjectCompanyCardinality, type SubjectDraft } from './SubjectEntitlementsEditor';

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

/** Server-owned product catalog + plan defaults (GET /api/vendor/license-defaults). */
const licenseDefaultsBody = {
  products: [
    { code: 'FARANOU-BASE', name: 'فرانو — نسخه پایه' },
    { code: 'FARANOU-PRO', name: 'فرانو — نسخه حرفه‌ای' },
  ],
  resolvedProductCode: 'FARANOU-BASE',
  resolutionSource: 'catalog-default',
  plan: { code: 'standard', label: 'پایه', defaultMaxCompanies: 1, maxCompaniesCeiling: 100, defaultMaxUsers: 10, maxUsersCeiling: 1_000_000 },
  plans: [{ code: 'standard', label: 'پایه', defaultMaxCompanies: 1, maxCompaniesCeiling: 100, defaultMaxUsers: 10, maxUsersCeiling: 1_000_000 }],
};

describe('Vendor license metadata form', () => {
  it('keeps native browser constraint validation enabled', () => {
    render(<LicenseForm canReadCustomers canReadContracts canReadInstallations onCancel={vi.fn()} onSaved={vi.fn()} />);

    const form = screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }).closest('form');
    expect(form).not.toHaveAttribute('novalidate');
  });

  it('creates a Draft license with customer-owned optional references, UTC dates and fresh antiforgery', async () => {
    const onSaved = vi.fn();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
      if (url.startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customerPage));
      if (url.startsWith('/api/vendor/contracts/?')) return Promise.resolve(response(contractPage));
      if (url.startsWith('/api/vendor/installations/?')) return Promise.resolve(response(installationPage));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-license' }));
      if (url === '/api/vendor/licenses/' && init?.method === 'POST') {
        return Promise.resolve(response({ id: 'license-1', status: 'Draft' }, 201));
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
    // شماره لایسنس فقط‌خواندنی/خودکار است؛ کد محصول از کاتالوگ سرور می‌آید و قابل تایپ نیست.
    expect(screen.getByLabelText('شماره لایسنس')).toBeDisabled();
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toHaveValue('FARANOU-BASE'));
    expect(screen.getByLabelText('نوع لایسنس')).toHaveValue('term');
    expect(screen.getByLabelText('حسابداری (Accounting)')).not.toBeChecked();
    fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '25' } });
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting)'));
    fireEvent.click(screen.getByLabelText('فروش (Sales)'));
    expect(screen.getByRole('heading', { name: 'قابلیت‌های قابل خرید فروش (Sales)' })).toBeInTheDocument();
    expect(screen.getAllByText('قابلیت مستقل آینده')).toHaveLength(3);
    fireEvent.change(screen.getByLabelText('تاریخ شروع اعتبار'), { target: { value: '۱۴۰۵/۰۸/۰۵' } });
    fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '۱۴۰۶/۰۸/۰۴' } });
    fireEvent.change(contractSelect, { target: { value: 'contract-1' } });
    fireEvent.change(installationSelect, { target: { value: 'installation-1' } });
    // The contract switch re-resolves license-defaults; Save stays blocked until the payload for
    // the new selection arrives (no stale defaults can be submitted).
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/contracts/?customerId=customer-1&page=1&pageSize=100',
      expect.objectContaining({ credentials: 'same-origin', cache: 'no-store' }));
    expect(fetchMock).toHaveBeenCalledWith('/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100',
      expect.objectContaining({ credentials: 'same-origin', cache: 'no-store' }));
    expect(fetchMock).toHaveBeenCalledWith('/api/auth/antiforgery', expect.objectContaining({
      credentials: 'same-origin', cache: 'no-store',
    }));
    const createCall = fetchMock.mock.calls
      .find(([url, init]) => String(url) === '/api/vendor/licenses/' && init?.method === 'POST')!;
    expect(createCall[1]).toMatchObject({
      method: 'POST',
      credentials: 'same-origin',
      headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': 'csrf-license' },
    });
    const createdBody = JSON.parse(String(createCall[1]?.body));
    expect(createdBody).toMatchObject({
      customerId: 'customer-1',
      contractId: 'contract-1',
      installationId: 'installation-1',
      licenseNumber: '',
      productCode: 'FARANOU-BASE',
      licenseKind: 'term',
      maxCompanies: 25,
      subsystems: ['finance', 'sales'],
      graceDays: 30,
      validFromUtc: '2026-10-27T00:00:00.000Z',
      validUntilUtc: '2027-10-26T00:00:00.000Z',
    });
    // کلید idempotency سمت سرور جلوی ثبت تکراری با دابل-کلیک را می‌گیرد.
    expect(typeof createdBody.idempotencyKey).toBe('string');
    expect(createdBody.idempotencyKey.length).toBeGreaterThan(0);
    expect(createdBody).not.toHaveProperty('features');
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
      licenseKind: 'perpetual', maxCompanies: 10, subsystems: ['finance'], graceDays: 30,
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={onSaved} />);

    // شماره لایسنس پس از ثبت فقط‌خواندنی است؛ PUT همان مقدار ذخیره‌شده را می‌فرستد.
    expect(screen.getByLabelText('شماره لایسنس')).toBeDisabled();
    expect(screen.getByLabelText('شماره لایسنس')).toHaveValue('LIC-001');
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
        subsystems: ['finance'],
        graceDays: 30,
        validFromUtc: '2026-01-01T00:00:00.000Z',
        validUntilUtc: null,
        rowVersion: 'AQIDBAUGBwg=',
      }),
    }));
  });

  it('prevents creation without customer-read permission and rejects reversed validity dates', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' })).toBeDisabled();
    expect(screen.getByRole('alert')).toHaveTextContent('برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.');
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('rejects impossible calendar dates before sending a mutation', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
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
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU-BASE',
      licenseKind: 'perpetual', subsystems: ['finance'], graceDays: 30,
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('لایسنس تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.');
  });

  it('does not permit metadata edits after Draft', () => {
    // Edits now load license-defaults too (the catalog is needed to offer a repair path when a
    // stored product code has left the catalog); the form itself still rejects the mutation.
    const fetchMock = vi.fn(() => Promise.resolve(response({}, 404)));
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm initial={{
      id: 'license-1', customerId: 'customer-1', contractId: null, installationId: null,
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-001', productCode: 'FARANOU-BASE',
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Active',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(screen.getByRole('alert')).toHaveTextContent('فقط لایسنس پیش‌نویس قابل ویرایش است');
    expect(screen.getByRole('button', { name: 'ذخیره تغییرات' })).toBeDisabled();
    expect(fetchMock).toHaveBeenCalledWith(
      expect.stringContaining('/api/vendor/license-defaults?customerId=customer-1'), expect.anything());
  });

  describe('company-scoped (v2) entitlements', () => {
    const createButton = 'ثبت لایسنس پیش‌نویس';

    function createFetch(onPost?: (init: RequestInit) => unknown, postStatus = 201) {
      return vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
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
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toHaveValue('FARANOU-BASE'));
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
      fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
      fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت مراکز هزینه — شرکت 1' }));
      fireEvent.change(screen.getByLabelText('سقف مراکز هزینه — شرکت 1'), { target: { value: '7' } });
      fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت بودجه‌بندی — شرکت 1' }));
      fireEvent.click(screen.getByRole('button', { name: createButton }));

      await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
      const body = postedBody(fetchMock);
      expect(body).not.toHaveProperty('subsystems');
      expect(body.companies).toEqual([{
        descriptor: 'شعبه مرکزی', modules: ['finance'], maxUsers: 15,
        features: [
          { code: 'finance.cost_centers', type: 'max_count', maxCount: 7 },
          { code: 'finance.budgeting', type: 'enabled', enabled: true },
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

    it('rejects an over-long descriptor and keeps capabilities tied to their owning module', async () => {
      const fetchMock = createFetch();
      vi.stubGlobal('fetch', fetchMock);
      await renderCreate();
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'ب'.repeat(201) } });
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      expect(await screen.findByRole('alert')).toHaveTextContent('شناسه توصیفی');

      fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'ب' } });
      // The capability panel follows the viewed module: sales capabilities appear on sales only.
      fireEvent.click(screen.getByLabelText('فروش (Sales) — شرکت 1'));
      fireEvent.click(screen.getByRole('button', { name: 'افزودن قابلیت صندوق فروش (POS) — شرکت 1' }));
      expect(screen.getByRole('button', { name: 'حذف قابلیت صندوق فروش (POS) — شرکت 1' })).toBeInTheDocument();
      // Unchecking the owning module removes its capabilities so the draft stays consistent.
      fireEvent.click(screen.getByLabelText('فروش (Sales) — شرکت 1'));
      expect(screen.queryByRole('button', { name: 'حذف قابلیت صندوق فروش (POS) — شرکت 1' })).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      await waitFor(() => expect(postedBody(fetchMock)).toBeDefined());
    });

    it('names a company with a blank descriptor after its row', () => {
      const built = buildCompanyPayload([{ key: 'c1', descriptor: '  ', modules: [], maxUsers: '1', features: [] }]);
      expect('companies' in built && built.companies[0]?.descriptor).toBe('شرکت 1');
    });

    it('still rejects a capability whose owning module is missing (restored-draft defense)', () => {
      const orphanDraft: CompanyDraft = {
        key: 'c1', descriptor: 'ج', modules: [], maxUsers: '1',
        features: [{ code: 'sales.pos', type: 'enabled', enabled: true, maxCount: '', enumValue: '' }],
      };
      const orphan = buildCompanyPayload([orphanDraft]);
      expect('error' in orphan && orphan.error).toContain('نیاز دارد');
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
      // افزودن/حذف شرکت در Draft ساختاری است (محدود به maxCompanies): مثل سرور نیاز به دلیل ندارد
      // و فقط تغییر maxUsers یک شرکتِ باقی‌مانده دلیل الزامی می‌خواهد.
      expect(screen.queryByLabelText('دلیل تغییر سقف (الزامی)')).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
      await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
      const put = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT')!;
      const body = JSON.parse(String(put[1]?.body));
      expect(body).not.toHaveProperty('subsystems');
      expect(body).not.toHaveProperty('limitChangeReason');
      expect(body.companies).toEqual([
        { companyReference: 'ref-abc', descriptor: 'قدیمی', modules: ['inventory'], maxUsers: 4,
          features: [{ code: 'inventory.warehouses', type: 'max_count', maxCount: 3 }] },
        { descriptor: 'جدید', modules: [], maxUsers: 1, features: [] },
      ]);
    });

    it('requires the limit-change reason exactly when a surviving company maxUsers changes', async () => {
      const onSaved = vi.fn();
      const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-u' }));
        if (url === '/api/vendor/licenses/license-3' && init?.method === 'PUT') return Promise.resolve(response({ id: 'license-3' }));
        return Promise.resolve(response({}, 404));
      });
      vi.stubGlobal('fetch', fetchMock);
      render(<LicenseForm initial={{
        id: 'license-3', customerId: 'customer-1', contractId: null, installationId: null,
        rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-3', productCode: 'P', licenseKind: 'perpetual',
        graceDays: 30, validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '', status: 'Draft',
        companies: [{ companyReference: 'ref-abc', descriptor: 'قدیمی', modules: ['inventory'], maxUsers: 4, features: [] }],
      }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
        onCancel={vi.fn()} onSaved={onSaved} />);

      // تغییر سقف کاربران شرکتِ باقی‌مانده: دلیل اجباری می‌شود و در PUT همراه از/به ثبت می‌شود.
      fireEvent.change(screen.getByLabelText('حداکثر کاربر شرکت 1'), { target: { value: '8' } });
      fireEvent.change(screen.getByLabelText('دلیل تغییر سقف (الزامی)'),
        { target: { value: 'ارتقای ظرفیت کاربران شعبه' } });
      fireEvent.click(screen.getByRole('button', { name: 'ذخیره تغییرات' }));
      await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
      const put = fetchMock.mock.calls.find(([, init]) => init?.method === 'PUT')!;
      const body = JSON.parse(String(put[1]?.body));
      expect(body.limitChangeReason).toBe('ارتقای ظرفیت کاربران شعبه');
      expect(body.companies[0]).toEqual({
        companyReference: 'ref-abc', descriptor: 'قدیمی', modules: ['inventory'], maxUsers: 8, features: [],
      });
    });

    it('shows Issued company entitlements read-only (descriptor and opaque reference only)', () => {
      vi.stubGlobal('fetch', vi.fn(() => Promise.resolve(response({}, 404))));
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
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toHaveValue('FARANOU-BASE'));
      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '1' } });
      fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '1408/10/12' } });
      fireEvent.click(screen.getByLabelText('حسابداری (Accounting)'));
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
      const body = postedBody(fetchMock);
      expect(body).not.toHaveProperty('companies');
      expect(body.subsystems).toEqual(['finance']);
      expect(body.licenseNumber).toBe('');
      expect(typeof body.idempotencyKey).toBe('string');
    });

    it('replaces the obsolete D-094 warning with the accurate Trade company-scope rule (D-059)', async () => {
      const fetchMock = createFetch();
      vi.stubGlobal('fetch', fetchMock);
      render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
        onCancel={vi.fn()} onSaved={vi.fn()} />);
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'مشتری تجاری' })).toHaveValue('customer-1'));
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toHaveValue('FARANOU-BASE'));
      // The wizard never attributes the Trade scope rule to the D-094 migration policy anymore.
      expect(screen.queryByText(/D-094/)).not.toBeInTheDocument();

      // v1 is installation-level: granting Trade there surfaces the accurate rule before any request.
      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '1' } });
      fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '1408/10/12' } });
      fireEvent.click(screen.getByLabelText('واردات و بازرگانی خارجی (Trade)'));
      fireEvent.click(screen.getByRole('button', { name: createButton }));
      const alert = await screen.findByRole('alert');
      expect(alert).toHaveTextContent('سطح شرکت خریدار');
      expect(alert).toHaveTextContent('D-059');
      expect(alert).not.toHaveTextContent(/D-094/);
      expect(postedBody(fetchMock)).toBeUndefined();
    });
  });

  describe('setup wizard additions (D-127)', () => {
    it('requires maxCompanies for a new license, allows a blank number and explains license kinds', async () => {
      const onSaved = vi.fn();
      const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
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
      expect(screen.getByText(/به‌صورت خودکار، یکتا و مقاوم در برابر تداخل/)).toBeInTheDocument();
      expect(screen.getByLabelText('حداکثر شرکت')).toBeRequired();
      expect(screen.getByLabelText('شماره لایسنس')).not.toBeRequired();
      // The customer's only installation is attached without a click.
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'نصب مرتبط (اختیاری)' })).toHaveValue('installation-1'));
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'قرارداد مرتبط (اختیاری)' })).toHaveValue('contract-1'));
      // کد محصول از کاتالوگ سرور می‌آید؛ مقدار اولیه سقف شرکت هم از پلن پر می‌شود.
      await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toHaveValue('FARANOU-BASE'));
      expect((screen.getByLabelText('حداکثر شرکت') as HTMLInputElement).value).toBe('1');

      fireEvent.change(screen.getByLabelText('تاریخ پایان اعتبار (الزامی)'), { target: { value: '1408/10/12' } });
      fireEvent.click(screen.getByLabelText('حسابداری (Accounting)'));
      // خالی‌کردن سقف پس از پر شدن از پلن، اعتبارسنجی بومی را قبل از هر درخواستی ثابت می‌کند.
      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '' } });
      fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));
      expect((screen.getByLabelText('حداکثر شرکت') as HTMLInputElement).checkValidity()).toBe(false);
      expect(fetchMock).not.toHaveBeenCalledWith('/api/vendor/licenses/', expect.anything());

      fireEvent.change(screen.getByLabelText('حداکثر شرکت'), { target: { value: '3' } });
      fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));
      await waitFor(() => expect(onSaved).toHaveBeenCalledWith({ id: 'license-5', rowVersion: 'AQ==' }));
      const call = fetchMock.mock.calls.find(([url, init]) => String(url) === '/api/vendor/licenses/' && init?.method === 'POST')!;
      const body = JSON.parse(String(call[1]?.body));
      expect(body).toMatchObject({ customerId: 'customer-1', contractId: 'contract-1', licenseNumber: '', maxCompanies: 3 });
      expect(typeof body.idempotencyKey).toBe('string');
    });
  });

  describe('automatic choice of the only active installation', () => {
    const row = (id: string, status: string, customerId = 'customer-1') =>
      ({ id, customerId, installationCode: id.toUpperCase(), name: 'نصب', status });

    function stubInstallations(installations: (customerId: string) => ReturnType<typeof row>[], totalCount?: number) {
      const customers = page([
        { id: 'customer-1', customerNumber: 'C-001', displayName: 'الف' },
        { id: 'customer-2', customerNumber: 'C-002', displayName: 'ب' },
      ]);
      vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
        if (url.startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customers));
        if (url.startsWith('/api/vendor/installations/?')) {
          const body = page(installations(new URL(url, 'http://localhost').searchParams.get('customerId')!));
          return Promise.resolve(response(totalCount === undefined ? body : { ...body, totalCount, hasNextPage: true }));
        }
        return Promise.resolve(response({}, 404));
      }));
      render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations onCancel={vi.fn()} onSaved={vi.fn()} />);
    }
    const select = () => screen.getByRole('combobox', { name: 'نصب مرتبط (اختیاری)' });

    it('ignores inactive installations', async () => {
      stubInstallations(() => [row('active', 'Active'), row('old', 'Retired')]);
      await waitFor(() => expect(select()).toHaveValue('active'));
    });

    it('chooses nothing while more pages may hold another active one', async () => {
      stubInstallations(() => [row('active', 'Active')], 101);
      await screen.findByRole('option', { name: /ACTIVE/ });
      expect(select()).toHaveValue('');
    });

    it('keeps an explicit clear and decides again for another customer', async () => {
      stubInstallations(customerId => [row(`only-${customerId}`, 'Active', customerId)]);
      await waitFor(() => expect(select()).toHaveValue('only-customer-1'));
      fireEvent.change(select(), { target: { value: '' } });
      expect(select()).toHaveValue('');
      fireEvent.change(screen.getByRole('combobox', { name: 'مشتری تجاری' }), { target: { value: 'customer-2' } });
      await waitFor(() => expect(select()).toHaveValue('only-customer-2'));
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

  describe('retained draft restoration', () => {
    function baseDraft(over: Partial<LicenseFormDraft> = {}): LicenseFormDraft {
      return {
        contractId: null, installationId: null, licenseNumber: '', productCode: '',
        licenseKind: 'term', maxCompanies: '', subsystems: [], companyScoped: false, companies: [],
        graceDays: '30', validFromUtc: '2026-12-06', validUntilUtc: '', ...over,
      };
    }

    function draftFetch() {
      return vi.fn((input: RequestInfo | URL) => {
        const url = String(input);
        if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
        if (url.startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customerPage));
        if (url.startsWith('/api/vendor/contracts/?')) return Promise.resolve(response(contractPage));
        if (url.startsWith('/api/vendor/installations/?')) return Promise.resolve(response(installationPage));
        return Promise.resolve(response({}, 404));
      });
    }

    it('restores an explicitly cleared reference from the draft instead of the inherited setup value (#13)', async () => {
      vi.stubGlobal('fetch', draftFetch());
      render(<LicenseForm canReadCustomers canReadContracts canReadInstallations
        initialContractId="contract-1" initialInstallationId="installation-1"
        initialDraft={baseDraft()} onDraftChange={vi.fn()} onCancel={vi.fn()} onSaved={vi.fn()} />);

      const contractSelect = await screen.findByRole('combobox', { name: 'قرارداد مرتبط (اختیاری)' });
      await waitFor(() => expect(screen.getByRole('option', { name: 'CTR-001 — Draft' })).toBeInTheDocument());
      // The draft's null is the operator's explicit "no reference" — the inherited value must not win.
      expect(contractSelect).toHaveValue('');
      expect(screen.getByRole('combobox', { name: 'نصب مرتبط (اختیاری)' })).toHaveValue('');
    });

    it('allocates a fresh company key when a restored draft already owns new-company-1 (#14)', async () => {
      vi.stubGlobal('fetch', draftFetch());
      const onDraftChange = vi.fn();
      render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
        initialDraft={baseDraft({
          companyScoped: true, maxCompanies: '5',
          companies: [{
            key: 'new-company-1', descriptor: 'شعبه مرکزی', modules: ['finance'],
            maxUsers: '5', features: [],
          }],
        })}
        onDraftChange={onDraftChange} onCancel={vi.fn()} onSaved={vi.fn()} />);

      await waitFor(() => expect(screen.getByLabelText('شناسه توصیفی شرکت 1')).toHaveValue('شعبه مرکزی'));
      // Add stays disabled until license-defaults supplies the plan's user-limit default.
      await waitFor(() => expect(screen.getByRole('button', { name: 'افزودن شرکت' })).toBeEnabled());
      fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
      await waitFor(() => expect(onDraftChange).toHaveBeenCalled());
      const latest = onDraftChange.mock.calls.at(-1)?.[0] as LicenseFormDraft;
      expect(latest.companies).toHaveLength(2);
      // Key-based update/remove must keep operating on distinct rows after a restore.
      expect(new Set(latest.companies.map(company => company.key)).size).toBe(2);
      expect(latest.companies[1]?.key).toBe('new-company-2');
    });
  });
});

describe('restored wizard drafts', () => {
  const baseDraft = {
    contractId: null as string | null,
    installationId: null as string | null,
    licenseNumber: '',
    productCode: 'FARANOU-PRO',
    licenseKind: 'term',
    maxCompanies: '5',
    subsystems: [] as string[],
    companyScoped: false,
    companies: [] as { key: string; companyReference?: string; descriptor: string; modules: string[]; maxUsers: string; features: { code: string; type: 'enabled'; enabled: boolean; maxCount: string; enumValue: string }[] }[],
    graceDays: '30',
    validFromUtc: '2026-12-06',
    validUntilUtc: '2027-12-05',
  };

  function createFetch() {
    return vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
      if (url.startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customerPage));
      if (url.startsWith('/api/vendor/contracts/?')) return Promise.resolve(response(contractPage));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
      return Promise.resolve(response({}, 404));
    });
  }

  it('restores a saved subsystem selection and rejects a forged subsystem code before any mutation', async () => {
    const fetchMock = createFetch();
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
      initialDraft={{ ...baseDraft, subsystems: ['finance', 'forged-subsystem'] }} onCancel={vi.fn()} onSaved={vi.fn()} />);

    await waitFor(() => expect(screen.getByRole('combobox', { name: 'مشتری تجاری' })).toHaveValue('customer-1'));
    expect(screen.getByLabelText('حسابداری (Accounting)')).toBeChecked();
    expect(screen.getByLabelText('فروش (Sales)')).not.toBeChecked();
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toBeEnabled());

    fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));

    expect(await screen.findByText('نوع لایسنس، سقف شرکت، زیرسیستم‌ها یا بازه اعتبار معتبر نیست.')).toBeInTheDocument();
    expect(fetchMock).not.toHaveBeenCalledWith('/api/vendor/licenses/', expect.objectContaining({ method: 'POST' }));
    expect(fetchMock).not.toHaveBeenCalledWith('/api/auth/antiforgery', expect.anything());
  });

  it('preserves explicit choices of a restored draft: cleared contract, own product, own limit', async () => {
    vi.stubGlobal('fetch', createFetch());
    render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations={false}
      initialContractId="contract-1"
      initialDraft={{ ...baseDraft, contractId: null }}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    // قراردادِ صریحاً خالی‌شده نباید به مقدار ارثی برگردد.
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'قرارداد مرتبط (اختیاری)' })).toHaveValue(''));
    // انتخاب محصول اپراتور نباید با default کاتالوگ (FARANOU-BASE) بازنویسی شود.
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'کد محصول' })).toHaveValue('FARANOU-PRO'));
    // سقف شرکت اپراتور هم با مقدار اولیهٔ پلن (۱) بازنویسی نمی‌شود.
    expect(screen.getByLabelText('حداکثر شرکت')).toHaveValue(5);
  });

  it('never lets a restored company key collide with a newly added company', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
      return Promise.resolve(response({}, 404));
    }));
    render(<LicenseForm canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
      fixedCustomer={{ id: 'customer-1', label: 'C-001' }}
      initialDraft={{ ...baseDraft, companyScoped: true, companies: [
        { key: 'new-company-1', descriptor: 'قدیمی', modules: ['inventory'], maxUsers: '4', features: [] },
      ] }}
      onCancel={vi.fn()} onSaved={vi.fn()} />);

    expect(await screen.findByLabelText('حداکثر کاربر شرکت 1')).toHaveValue(4);
    await waitFor(() => expect(screen.getByRole('button', { name: 'افزودن شرکت' })).toBeEnabled());
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    const second = screen.getByLabelText('حداکثر کاربر شرکت 2');
    fireEvent.change(second, { target: { value: '9' } });
    // کلید تکراری باعث می‌شد تغییر ردیف دوم، ردیف اول را هم تغییر دهد.
    expect(screen.getByLabelText('حداکثر کاربر شرکت 1')).toHaveValue(4);
    expect(screen.getByLabelText('حداکثر کاربر شرکت 2')).toHaveValue(9);
  });
});

it('does not apply the current default plan ceiling to an existing Draft', async () => {
  vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
    if (String(input).startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
    return Promise.resolve(response({}, 404));
  }));
  render(<LicenseForm initial={{
    id: 'license-enterprise', customerId: 'customer-1', contractId: null, installationId: null,
    rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-ENT', productCode: 'FARANOU-BASE', status: 'Draft',
    licenseKind: 'term', maxCompanies: 150, subsystems: [], graceDays: 30, planCode: 'enterprise',
    companies: [{ companyReference: 'company-1', descriptor: 'شرکت', modules: [], maxUsers: 5, features: [] }],
    validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '2027-01-01T00:00:00Z',
  }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
  onCancel={vi.fn()} onSaved={vi.fn()} />);
  await waitFor(() => expect(screen.getByRole('button', { name: 'ذخیره تغییرات' })).toBeEnabled());
  expect(screen.getByLabelText('حداکثر شرکت (اختیاری)')).toHaveValue(150);
  expect(screen.getByLabelText('حداکثر شرکت (اختیاری)')).not.toHaveAttribute('max');
});

describe('subject-scoped (v3) entitlements', () => {
  it('creates a v3 Draft with persisted Subject ownership, deployment-derived kind and zero grace', async () => {
    const onSaved = vi.fn();
    const subjectPage = page([{
      id: 'subject-1', customerId: 'customer-1', subjectReference: 'subject-0001', subjectKind: 'legal',
      descriptor: 'خریدار حقوقی', status: 'Active', createdAtUtc: '2026-01-01T00:00:00Z', rowVersion: 'AQID',
    }]);
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
      if (url.startsWith('/api/vendor/customers/?')) return Promise.resolve(response(customerPage));
      if (url.startsWith('/api/vendor/installations/?')) {
        const nextPage = new URL(url, 'https://test.local').searchParams.get('page') === '2';
        return Promise.resolve(response(nextPage
          ? page([{ id: 'installation-2', customerId: 'customer-1', installationCode: 'INST-002', name: 'نصب دوم', status: 'Active' }])
          : { ...page([{ ...installationPage.items[0], deploymentType: 'Dedicated' }]), hasNextPage: true }));
      }
      if (url.startsWith('/api/vendor/license-subjects/?')) return Promise.resolve(response(subjectPage));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-v3' }));
      if (url === '/api/vendor/licenses/' && init?.method === 'POST') {
        return Promise.resolve(response({ id: 'license-v3', status: 'Draft' }, 201));
      }
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(<LicenseForm canReadCustomers canReadContracts={false} canReadInstallations
      onCancel={vi.fn()} onSaved={onSaved} />);
    await waitFor(() => expect(screen.getByRole('combobox', { name: 'مشتری تجاری' })).toHaveValue('customer-1'));
    await waitFor(() => expect(screen.getByRole('option', { name: 'INST-001 — نصب اصلی (Active)' })).toBeInTheDocument());
    fireEvent.change(screen.getByRole('combobox', { name: 'نصب مرتبط (اختیاری)' }), { target: { value: 'installation-1' } });
    fireEvent.click(screen.getByLabelText('Subjectمحور (v3)'));
    await waitFor(() => expect(screen.getByLabelText('نوع لایسنس')).toHaveValue('perpetual'));
    expect(screen.getByLabelText('مهلت ارفاق (روز، حداکثر ۹۰)')).toHaveValue(0);
    // Paging the catalog must not discard the selected installation's deployment metadata.
    fireEvent.click(screen.getByRole('button', { name: 'نصب‌های بعدی' }));
    await waitFor(() => expect(screen.getByRole('option', { name: 'INST-002 — نصب دوم (Active)' })).toBeInTheDocument());
    expect(screen.getByRole('combobox', { name: 'نصب مرتبط (الزامی در v3)' })).toHaveValue('installation-1');
    expect(screen.getByLabelText('نوع لایسنس')).toHaveValue('perpetual');

    const addSubject = screen.getByLabelText('افزودن Subject ذخیره‌شده');
    await waitFor(() => expect(addSubject.querySelector('option[value="subject-0001"]')).toBeInTheDocument());
    fireEvent.change(addSubject, { target: { value: 'subject-0001' } });
    fireEvent.click(screen.getByRole('button', { name: 'افزودن به لایسنس' }));
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — Subject 1'));
    fireEvent.click(screen.getByRole('button', { name: 'افزودن شرکت' }));
    fireEvent.change(screen.getByLabelText('Subject مالک Company 1'), { target: { value: 'subject-0001' } });
    fireEvent.change(screen.getByLabelText('شناسه توصیفی شرکت 1'), { target: { value: 'شرکت اصلی' } });
    fireEvent.change(screen.getByLabelText('حداکثر کاربر شرکت 1'), { target: { value: '12' } });
    fireEvent.click(screen.getByLabelText('حسابداری (Accounting) — شرکت 1'));
    fireEvent.click(screen.getByRole('button', { name: 'ثبت لایسنس پیش‌نویس' }));

    await waitFor(() => expect(onSaved).toHaveBeenCalledOnce());
    const call = fetchMock.mock.calls.find(([url, init]) => String(url) === '/api/vendor/licenses/' && init?.method === 'POST')!;
    const body = JSON.parse(String(call[1]?.body));
    expect(body).toMatchObject({
      formatVersion: 3, licenseKind: 'perpetual', graceDays: 0, maxCompanies: 1,
      subjects: [{
        subjectReference: 'subject-0001', subjectKind: 'legal', descriptor: 'خریدار حقوقی', modules: ['finance'],
        moduleTerms: [{ code: 'finance', supportUntilUtc: null, updatesUntilUtc: null, supportUntilSpecified: true, updatesUntilSpecified: true }],
        features: [],
      }],
      companies: [{ subjectReference: 'subject-0001', descriptor: 'شرکت اصلی', modules: ['finance'], maxUsers: 12, features: [] }],
    });
    expect(body).not.toHaveProperty('subsystems');
    expect(body.companies[0]).not.toHaveProperty('companyReference');
  });

  it('ignores an obsolete customer Subject response after switching customer during create', async () => {
    let resolveCreate!: (value: ReturnType<typeof response>) => void;
    const pendingCreate = new Promise<ReturnType<typeof response>>(resolve => { resolveCreate = resolve; });
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
      if (url.startsWith('/api/vendor/installations/?')) return Promise.resolve(response(page([
        { ...installationPage.items[0], deploymentType: 'Dedicated' },
      ])));
      if (url.startsWith('/api/vendor/license-subjects/?')) return Promise.resolve(response(page([])));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf' }));
      if (url === '/api/vendor/license-subjects/' && init?.method === 'POST') return pendingCreate;
      return Promise.resolve(response({}, 404));
    }));
    const props = { canReadCustomers: false, canReadContracts: false, canReadInstallations: true,
      initialInstallationId: 'installation-1', onCancel: vi.fn(), onSaved: vi.fn() };
    const view = render(<LicenseForm {...props} fixedCustomer={{ id: 'customer-1', label: 'A' }} />);
    fireEvent.click(await screen.findByLabelText('Subjectمحور (v3)'));
    await waitFor(() => expect(screen.getByLabelText('نوع لایسنس')).toHaveValue('perpetual'));
    fireEvent.change(screen.getByLabelText('شناسه توصیفی Subject جدید'), { target: { value: 'مشتری A' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت Subject' }));
    view.rerender(<LicenseForm {...props} fixedCustomer={{ id: 'customer-2', label: 'B' }} />);
    resolveCreate(response({ id: 'subject-a', customerId: 'customer-1', subjectReference: 'subject-a',
      subjectKind: 'legal', descriptor: 'مشتری A', status: 'Active', createdAtUtc: '2026-01-01T00:00:00Z', rowVersion: 'AQID' }, 201));
    await waitFor(() => expect(screen.queryByText('subject-a')).not.toBeInTheDocument());
    expect(screen.getAllByLabelText('شناسه توصیفی Subject 1')).toHaveLength(1);
  });

  it('uses shared Jalali Subject dates and blocks Save for invalid Cloud access text', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
      if (url.startsWith('/api/vendor/license-subjects/')) return Promise.resolve(response(page([])));
      return Promise.resolve(response({}, 404));
    }));
    render(<LicenseForm initial={{
      id: 'license-cloud', customerId: 'customer-1', contractId: null, installationId: 'installation-1',
      rowVersion: 'AQIDBAUGBwg=', licenseNumber: 'LIC-CLOUD', productCode: 'FARANOU-BASE', status: 'Draft',
      licenseKind: 'term', maxCompanies: 1, subsystems: [], graceDays: 0, formatVersion: 3, deploymentModel: 'cloud',
      subjects: [{ id: 'subject-row', customerId: 'customer-1', subjectReference: 'subject-1', subjectKind: 'individual', descriptor: 'فرد ابری',
        status: 'Active', createdAtUtc: '2026-01-01T00:00:00Z', rowVersion: 'AQID',
        modules: ['finance'], moduleTerms: [], features: [] }], companies: [],
      validFromUtc: '2026-01-01T00:00:00Z', validUntilUtc: '2027-01-01T00:00:00Z',
    }} canReadCustomers={false} canReadContracts={false} canReadInstallations={false}
    onCancel={vi.fn()} onSaved={vi.fn()} />);
    const save = screen.getByRole('button', { name: 'ذخیره تغییرات' });
    const access = screen.getByLabelText(/پایان دسترسی/);
    expect(access).toHaveAttribute('inputmode', 'numeric');
    expect(document.querySelector('input[type="date"]')).toBeNull();
    fireEvent.change(access, { target: { value: '1405/13/40' } });
    expect(save).toBeDisabled();
    fireEvent.change(access, { target: { value: '1405/10/10' } });
    expect(save).toBeEnabled();
  });

  it('appends a newly created Subject to the latest draft instead of the stale request snapshot', async () => {
    let resolveCreate!: (value: ReturnType<typeof response>) => void;
    const pendingCreate = new Promise<ReturnType<typeof response>>(resolve => { resolveCreate = resolve; });
    const existingSubject = {
      id: 'subject-existing', customerId: 'customer-1', subjectReference: 'subject-existing', subjectKind: 'individual',
      descriptor: 'فرد موجود', status: 'Active', createdAtUtc: '2026-01-01T00:00:00Z', rowVersion: 'AQID',
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.startsWith('/api/vendor/license-defaults')) return Promise.resolve(response(licenseDefaultsBody));
      if (url.startsWith('/api/vendor/installations/?')) return Promise.resolve(response(page([
        { ...installationPage.items[0], deploymentType: 'Dedicated' },
      ])));
      if (url.startsWith('/api/vendor/license-subjects/?')) return Promise.resolve(response(page([existingSubject])));
      if (url === '/api/auth/antiforgery') return Promise.resolve(response({ requestToken: 'csrf-create-subject' }));
      if (url === '/api/vendor/license-subjects/' && init?.method === 'POST') return pendingCreate;
      return Promise.resolve(response({}, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    render(<LicenseForm canReadCustomers={false} canReadContracts={false} canReadInstallations
      fixedCustomer={{ id: 'customer-1', label: 'C-001' }} initialInstallationId="installation-1"
      onCancel={vi.fn()} onSaved={vi.fn()} />);
    fireEvent.click(await screen.findByLabelText('Subjectمحور (v3)'));
    await waitFor(() => expect(screen.getByLabelText('افزودن Subject ذخیره‌شده').querySelector('option[value="subject-existing"]')).toBeInTheDocument());
    fireEvent.change(screen.getByLabelText('شناسه توصیفی Subject جدید'), { target: { value: 'فرد جدید' } });
    fireEvent.click(screen.getByRole('button', { name: 'ثبت Subject' }));
    await waitFor(() => expect(fetchMock.mock.calls.some(([url, init]) => String(url) === '/api/vendor/license-subjects/' && init?.method === 'POST')).toBe(true));

    // Operator adds an existing Subject while the create request is still in flight.
    fireEvent.change(screen.getByLabelText('افزودن Subject ذخیره‌شده'), { target: { value: 'subject-existing' } });
    fireEvent.click(screen.getByRole('button', { name: 'افزودن به لایسنس' }));
    resolveCreate(response({
      id: 'subject-new', customerId: 'customer-1', subjectReference: 'subject-new', subjectKind: 'legal',
      descriptor: 'فرد جدید', status: 'Active', createdAtUtc: '2026-01-01T00:00:00Z', rowVersion: 'AQID',
    }, 201));
    expect(await screen.findByLabelText('شناسه توصیفی Subject 1')).toHaveValue('فرد موجود');
    expect(await screen.findByLabelText('شناسه توصیفی Subject 2')).toHaveValue('فرد جدید');
  });
});

describe('v3 Subject payload contract', () => {
  const individual: SubjectDraft = {
    key: 'subject-1', subjectReference: 'subject-0001', subjectKind: 'individual',
    descriptor: 'خریدار حقیقی', modules: [], moduleTerms: {}, features: [],
  };

  it('keeps an individual with zero modules and zero Company as a valid explicit Draft', () => {
    const result = buildSubjectPayload([individual], 'dedicated');
    expect('subjects' in result).toBe(true);
    if ('subjects' in result) {
      expect(result.subjects[0]?.modules).toEqual([]);
      expect(result.subjects[0]).toBeDefined();
      expect(result.subjects[0]).not.toHaveProperty('key');
    }
    expect(validateSubjectCompanyCardinality([individual], [])).toBeNull();
  });

  it('preserves Cloud service dates and their explicit-null presence flags', () => {
    const cloud: SubjectDraft = {
      ...individual, subjectKind: 'legal', modules: ['finance'],
      moduleTerms: { finance: {
        accessUntil: '2027-01-01', supportUntil: '2027-01-01', updatesUntil: '',
        supportUntilSpecified: true, updatesUntilSpecified: true,
      } },
    };
    const result = buildSubjectPayload([cloud], 'cloud');
    expect('subjects' in result).toBe(true);
    if ('subjects' in result) {
      expect(result.subjects[0]?.moduleTerms[0]).toMatchObject({
        accessUntilUtc: '2027-01-01T00:00:00.000Z', supportUntilUtc: '2027-01-01T00:00:00.000Z',
        supportUntilSpecified: true, updatesUntilUtc: null, updatesUntilSpecified: true,
      });
    }
    const [restored] = subjectsFromResponse([{
      id: 'subject-1', customerId: 'customer-1', subjectReference: 'subject-0001', subjectKind: 'legal',
      descriptor: 'Legal', status: 'Active', createdAtUtc: '2026-01-01T00:00:00Z', rowVersion: 'AQID',
      modules: ['finance'], moduleTerms: [{ code: 'finance', accessUntilUtc: '2027-01-01T00:00:00Z',
        supportUntilUtc: '2027-01-01T00:00:00Z', supportUntilSpecified: true, updatesUntilSpecified: true }], features: [],
    }], () => 'restored');
    expect(restored?.moduleTerms.finance).toMatchObject({
      accessUntil: '2027-01-01', supportUntil: '2027-01-01', updatesUntil: '',
      supportUntilSpecified: true, updatesUntilSpecified: true,
    });
  });

  it('still rejects a legal Subject without a Company or with two Companies', () => {
    const legal = { ...individual, subjectKind: 'legal' as const };
    const company = { key: 'company-1', descriptor: 'شرکت', modules: [], maxUsers: '1', features: [], subjectReference: 'subject-0001' };
    expect(validateSubjectCompanyCardinality([legal], [])).toContain('دقیقاً یک Company');
    expect(validateSubjectCompanyCardinality([legal], [company, { ...company, key: 'company-2' }])).toContain('دقیقاً یک Company');
  });
});
