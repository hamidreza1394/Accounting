import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { ProvisioningForm } from './ProvisioningForm';

// 2026-10-28 = 1405/08/06 → default fiscal period 1405/01/01 – 1405/12/29.
beforeEach(() => { vi.useFakeTimers({ toFake: ['Date'] }); vi.setSystemTime(new Date(2026, 9, 28, 10)); });
afterEach(() => { cleanup(); vi.useRealTimers(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

type License = { licenseId: string; licenseNumber: string; productCode: string; sequence: number; subsystems: string[] };
type MockOptions = {
  installations?: unknown[];
  licenses?: () => ReturnType<typeof response>;
  post?: () => Promise<ReturnType<typeof response>> | ReturnType<typeof response>;
};

const INSTALLATIONS_URL = '/api/vendor/installations/?customerId=customer-1&page=1&pageSize=100';
const REQUESTS_URL = '/api/vendor/provisioning-requests?customerId=customer-1&page=1&pageSize=10';
const LICENSES_URL = '/api/vendor/provisioning-requests/eligible-licenses?customerId=customer-1&installationId=install-1';
const activeInstallation = { id: 'install-1', installationCode: 'INSTALL-01', name: 'نصب اصلی', status: 'Active' };
const license = (subsystems: string[]): License => ({ licenseId: 'license-1', licenseNumber: 'LIC-001', productCode: 'FARANOU', sequence: 7, subsystems });

function mockApi({ installations = [activeInstallation], licenses = () => response({ items: [license(['finance', 'sales'])] }), post }: MockOptions = {}) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === INSTALLATIONS_URL) return response({ items: installations });
    if (url === REQUESTS_URL) return response({ items: [] });
    if (url === LICENSES_URL) return licenses();
    if (url === '/api/auth/antiforgery') return response({ requestToken: 'csrf' });
    if (url === '/api/vendor/provisioning-requests/' && init?.method === 'POST' && post) return post();
    throw new Error(`Unexpected request: ${url}`);
  });
  vi.stubGlobal('fetch', fetchMock);
  vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('request-1') });
  return fetchMock;
}

function renderForm(extra: Partial<Parameters<typeof ProvisioningForm>[0]> = {}) {
  return render(<ProvisioningForm customerId="customer-1" customerName="CUS-0001 — مشتری نمونه" defaultCompanyName="مشتری نمونه" onCancel={vi.fn()} onSaved={vi.fn()} {...extra} />);
}

const textbox = (name: string) => screen.getByRole('textbox', { name });

const combobox = (name: string) => screen.getByRole('combobox', { name });
async function chooseOption(name: string, option: string | RegExp) {
  fireEvent.click(combobox(name));
  fireEvent.click(await screen.findByRole('option', { name: option }));
}
/** A valid form is reviewed first; the second button sends it. */
async function submitWithReview() {
  fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
  const confirm = await screen.findByRole('button', { name: /ثبت نهایی درخواست راه‌اندازی/ });
  await waitFor(() => expect(confirm).toBeEnabled());
  fireEvent.click(confirm);
}
const posts = (fetchMock: ReturnType<typeof mockApi>) =>
  fetchMock.mock.calls.filter(([url, init]) => String(url) === '/api/vendor/provisioning-requests/' && init?.method === 'POST');

function fillRequired() {
  fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: 'شرکت الف' } });
  fireEvent.change(textbox('نام کاربری مدیر اولیه'), { target: { value: 'admin.alef' } });
  fireEvent.change(textbox('ایمیل مدیر اولیه'), { target: { value: 'admin@example.com' } });
}

describe('provisioning prerequisites', () => {
  it('explains a customer without an active installation and links to installation management', async () => {
    mockApi({ installations: [{ ...activeInstallation, status: 'Inactive' }] });
    const onNavigateSection = vi.fn();
    renderForm({ onNavigateSection });

    expect(await screen.findByText('این مشتری هنوز نصب فعالی ندارد.')).toBeInTheDocument();
    expect(screen.queryByText('برای این نصب لایسنس معتبری پیدا نشد.')).not.toBeInTheDocument();
    expect(screen.getByText(/پس از انتخاب نصب و لایسنس، زیرسیستم‌های مجاز اینجا نمایش داده می‌شوند/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'رفتن به مدیریت نصب‌ها' }));
    expect(onNavigateSection).toHaveBeenCalledWith('installations');
  });

  it('gives an installation without a valid license a different message and links to licenses', async () => {
    mockApi({ licenses: () => response({ items: [] }) });
    const onNavigateSection = vi.fn();
    renderForm({ onNavigateSection });

    expect(await screen.findByText('برای این نصب لایسنس معتبری پیدا نشد.')).toBeInTheDocument();
    expect(screen.getByText(/لایسنس منقضی، باطل یا امضانشده نمایش داده نمی‌شود/)).toBeInTheDocument();
    expect(screen.queryByText('این مشتری هنوز نصب فعالی ندارد.')).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'رفتن به مجوزها و لایسنس‌ها' }));
    expect(onNavigateSection).toHaveBeenCalledWith('licenses');
  });

  it('shows a license loading error with a working retry', async () => {
    let fail = true;
    mockApi({ licenses: () => fail ? response({}, 500) : response({ items: [license(['finance'])] }) });
    renderForm();

    const retry = await screen.findByRole('button', { name: 'تلاش دوباره' });
    fail = false;
    fireEvent.click(retry);
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
  });
});

describe('subsystems of the selected license', () => {
  it('lists every catalog subsystem with its license state and keeps unknown codes visible but unselectable', async () => {
    mockApi({ licenses: () => response({ items: [license(['finance', 'sales', 'TRADE_IMPORT', 'payroll'])] }) });
    renderForm();

    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    expect(screen.getByRole('checkbox', { name: 'فروش' })).toBeChecked();
    for (const name of ['انبار', 'خزانه‌داری']) {
      const box = screen.getByRole('checkbox', { name });
      expect(box).toBeDisabled();
      expect(box).toHaveAccessibleDescription('در لایسنس نیست');
    }
    expect(screen.getByRole('checkbox', { name: 'واردات بازرگانی' })).toBeDisabled();
    // payroll در لایسنس هست ولی فعال‌سازی سمت مشتری هنوز وجود ندارد: نمایش داده می‌شود ولی
    // قابل راه‌اندازی نیست (قرارداد IsProvisioningReady) — همان رفتار Trade.
    const payroll = screen.getByRole('checkbox', { name: 'حقوق و دستمزد' });
    expect(payroll).toBeDisabled();
    expect(payroll).not.toBeChecked();
    expect(payroll).toHaveAccessibleDescription('در لایسنس هست؛ در این مرحله قابل راه‌اندازی نیست');
    // یک کد ناشناخته همچنان دیده می‌شود ولی قابل انتخاب نیست.
    const views = screen.getAllByRole('checkbox');
    expect(views.length).toBeGreaterThanOrEqual(6);
    expect(screen.getByText(/مجاز:/)).toHaveTextContent('مجاز: ۲ · انتخاب‌شده: ۲ · غیرقابل انتخاب: ۴');
  });

  it('shows inline errors and accessible descriptions for the destination selects', async () => {
    mockApi({ installations: [{ ...activeInstallation, status: 'Inactive' }] });
    renderForm();
    await screen.findByText('این مشتری هنوز نصب فعالی ندارد.');
    await chooseOption('نوع شرکت', /^تابعه/);
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));

    const installation = screen.getByRole('combobox', { name: 'نصب مقصد' });
    const selectedLicense = screen.getByRole('combobox', { name: 'لایسنس صادرشده' });
    const parent = screen.getByRole('combobox', { name: 'شرکت مادر تأییدشده در همین نصب' });
    expect(installation).toHaveAttribute('aria-invalid', 'true');
    expect(installation.getAttribute('aria-describedby')).toContain('provisioning-installation-error');
    expect(screen.getByText('یک نصب فعال برای مقصد انتخاب کنید.')).toBeInTheDocument();
    expect(selectedLicense).toHaveAttribute('aria-invalid', 'true');
    expect(selectedLicense.getAttribute('aria-describedby')).toContain('provisioning-license-error');
    expect(screen.getByText('یک لایسنس معتبر انتخاب کنید.')).toBeInTheDocument();
    expect(parent).toHaveAttribute('aria-invalid', 'true');
    expect(parent.getAttribute('aria-describedby')).toContain('provisioning-parent-company-reference-error');
    expect(screen.getByText('برای شرکت تابعه، شرکت مادر را انتخاب کنید.')).toBeInTheDocument();
  });

  it('selects and clears all allowed subsystems and requires at least one', async () => {
    const fetchMock = mockApi({ post: () => response({ id: 'p1' }, 201) });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'فروش' })).toBeChecked());

    fireEvent.click(screen.getByRole('button', { name: 'لغو انتخاب همه' }));
    expect(screen.getByRole('checkbox', { name: 'مالی' })).not.toBeChecked();
    fillRequired();
    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
    expect(await screen.findAllByText('دست‌کم یک زیرسیستم مجاز را انتخاب کنید.')).not.toHaveLength(0);
    expect(screen.getByRole('checkbox', { name: 'مالی' })).toHaveAttribute('aria-invalid', 'true');
    expect(screen.getByRole('checkbox', { name: 'مالی' }).getAttribute('aria-describedby')).toContain('provisioning-subsystems-title-error');
    expect(posts(fetchMock)).toHaveLength(0);

    fireEvent.click(screen.getByRole('button', { name: 'انتخاب همهٔ موارد مجاز' }));
    expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'فروش' })).toBeChecked();
  });

  it('preserves subsystem choices when a license refresh fails and later succeeds', async () => {
    let calls = 0;
    mockApi({
      licenses: () => {
        calls++;
        if (calls === 2) return response({}, 500);
        return response({ items: [license(['finance', 'sales'])] });
      },
    });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'فروش' })).toBeChecked());
    fireEvent.click(screen.getByRole('checkbox', { name: 'فروش' }));
    expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked();
    expect(screen.getByRole('checkbox', { name: 'فروش' })).not.toBeChecked();

    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت' }));
    expect(await screen.findAllByText('خطای داخلی رخ داد. اطلاعات حساس نمایش داده نمی‌شود.')).not.toHaveLength(0);
    fireEvent.click(await screen.findByRole('button', { name: 'تلاش دوباره' }));

    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    expect(screen.getByRole('checkbox', { name: 'فروش' })).not.toBeChecked();
  });

  it('keeps the user selection after a refresh and after unrelated edits', async () => {
    const fetchMock = mockApi();
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'فروش' })).toBeChecked());

    fireEvent.click(screen.getByRole('checkbox', { name: 'فروش' }));
    fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: 'شرکت الف' } });
    await chooseOption('نوع شرکت', /^مادر/);
    const licenseCalls = () => fetchMock.mock.calls.filter(([url]) => String(url) === LICENSES_URL).length;
    const before = licenseCalls();
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی وضعیت' }));
    await waitFor(() => expect(licenseCalls()).toBeGreaterThan(before));
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    expect(screen.getByRole('checkbox', { name: 'فروش' })).not.toBeChecked();
  });
});

describe('fiscal period', () => {
  it('defaults to the current Jalali year and shows Persian dates instead of a Gregorian input', async () => {
    mockApi();
    const { container } = renderForm();
    await screen.findByRole('checkbox', { name: 'مالی' });

    expect(container.querySelector('input[type="date"]')).toBeNull();
    expect(textbox('تاریخ شروع دوره مالی')).toHaveValue('۱۴۰۵/۰۱/۰۱');
    expect(textbox('تاریخ پایان دوره مالی')).toHaveValue('۱۴۰۵/۱۲/۲۹');
    expect(textbox('عنوان دوره مالی')).toHaveValue('سال مالی ۱۴۰۵');
  });

  it('recomputes the end and the title when the start changes, and keeps a title the user typed', async () => {
    const fetchMock = mockApi({ post: () => response({ id: 'p1' }, 201) });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());

    const fiscalSection = screen.getByRole('region', { name: 'دوره مالی' });
    fireEvent.click(within(fiscalSection).getAllByRole('button', { name: 'باز کردن تقویم شمسی' })[0]!);
    const dialog = await screen.findByRole('dialog', { name: 'انتخاب تاریخ شمسی' });
    expect(within(dialog).getAllByText('فروردین').length).toBeGreaterThan(0);
    // Day 15 of Farvardin 1405 = 2026-04-04 → end 1406/01/14 = 2027-04-03, title crosses years.
    fireEvent.click(within(dialog).getByRole('button', { name: /۱۵-ام فروردین ۱۴۰۵/ }));
    await waitFor(() => expect(textbox('تاریخ پایان دوره مالی')).toHaveValue('۱۴۰۶/۰۱/۱۴'));
    expect(textbox('عنوان دوره مالی')).toHaveValue('سال مالی ۱۴۰۵–۱۴۰۶');

    fireEvent.change(textbox('عنوان دوره مالی'), { target: { value: 'دوره ویژه' } });
    fillRequired();
    await submitWithReview();
    await waitFor(() => expect(posts(fetchMock)).toHaveLength(1));
    expect(JSON.parse(String((posts(fetchMock)[0]![1] as RequestInit).body))).toMatchObject({
      fiscalPeriodTitle: 'دوره ویژه',
      fiscalPeriodStartDate: '2026-04-04',
      fiscalPeriodEndDate: '2027-04-03',
    });
  });
});

describe('validation and submission', () => {
  it('lists every missing item, marks the fields and sends nothing', async () => {
    const fetchMock = mockApi({ post: () => response({ id: 'p1' }, 201) });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());

    // The name is prefilled from the customer; clearing it must still be caught.
    fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: '' } });
    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
    expect(await screen.findByText('پیش از ثبت، این موارد را کامل یا اصلاح کنید')).toBeInTheDocument();
    for (const link of ['نام شرکت', 'نام کاربری مدیر اولیه', 'ایمیل مدیر اولیه']) {
      expect(screen.getByRole('link', { name: link })).toBeInTheDocument();
    }
    expect(textbox('نام شرکت حسابداری')).toHaveAttribute('aria-invalid', 'true');
    expect(posts(fetchMock)).toHaveLength(0);

    fireEvent.change(textbox('ایمیل مدیر اولیه'), { target: { value: 'wrong' } });
    expect(screen.getAllByText(/نشانی ایمیل معتبر نیست/).length).toBeGreaterThan(0);
  });

  it('sends one request even when the user clicks save repeatedly', async () => {
    let release!: () => void;
    const fetchMock = mockApi({ post: () => new Promise(resolve => { release = () => resolve(response({ id: 'p1' }, 201)); }) });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    fillRequired();

    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
    const save = await screen.findByRole('button', { name: /ثبت نهایی درخواست راه‌اندازی/ });
    await waitFor(() => expect(save).toBeEnabled());
    fireEvent.click(save);
    await screen.findByText('در حال ثبت…');
    fireEvent.click(screen.getByRole('button', { name: /در حال ثبت/ }));
    fireEvent.submit(save.closest('form')!);
    release();
    await screen.findByText(/تنظیمات در سامانه مرکزی ذخیره شد/);
    expect(posts(fetchMock)).toHaveLength(1);
  });

  it('keeps the entered data when the server rejects the request', async () => {
    mockApi({ post: () => response({ error: 'invalid_provisioning_admin_email' }, 400) });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    fillRequired();
    await submitWithReview();

    expect(await screen.findByText('نشانی ایمیل مدیر اولیه را به‌درستی وارد کنید.')).toBeInTheDocument();
    expect(textbox('نام شرکت حسابداری')).toHaveValue('شرکت الف');
    expect(textbox('ایمیل مدیر اولیه')).toHaveValue('admin@example.com');
  });

  it('never sends a license from the previous installation while the new one is still loading', async () => {
    const second = { id: 'install-2', installationCode: 'INSTALL-02', name: 'نصب دوم', status: 'Active' };
    let releaseSecond!: () => void;
    const fetchMock = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === INSTALLATIONS_URL) return response({ items: [activeInstallation, second] });
      if (url === REQUESTS_URL) return response({ items: [] });
      if (url === LICENSES_URL) return response({ items: [license(['finance'])] });
      if (url.endsWith('installationId=install-2')) {
        return new Promise<ReturnType<typeof response>>(resolve => {
          releaseSecond = () => resolve(response({ items: [{ ...license(['sales']), licenseId: 'license-2', licenseNumber: 'LIC-002' }] }));
        });
      }
      if (url === '/api/auth/antiforgery') return response({ requestToken: 'csrf' });
      if (url === '/api/vendor/provisioning-requests/' && init?.method === 'POST') return response({ id: 'p1' }, 201);
      throw new Error(`Unexpected request: ${url}`);
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal('crypto', { randomUUID: vi.fn().mockReturnValue('request-1') });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    fillRequired();

    await chooseOption('نصب مقصد', /نصب دوم/);
    expect(combobox('لایسنس صادرشده')).toHaveAttribute('data-value', '');
    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
    expect(await screen.findByText(/در حال به‌روزرسانی است/)).toBeInTheDocument();
    expect(posts(fetchMock)).toHaveLength(0);

    releaseSecond();
    await waitFor(() => expect(combobox('لایسنس صادرشده')).toHaveAttribute('data-value', 'license-2'));
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'فروش' })).toBeChecked());
    await submitWithReview();
    await screen.findByText(/تنظیمات در سامانه مرکزی ذخیره شد/);
    const body = JSON.parse(String(posts(fetchMock)[0]?.[1]?.body)) as { installationId: string; licenseId: string };
    expect(body).toMatchObject({ installationId: 'install-2', licenseId: 'license-2' });
  });
});

describe('redesigned layout', () => {
  it('names the company after the bare customer name, even when it arrives late, but never over typed text', async () => {
    mockApi();
    const props = { customerId: 'customer-1', onCancel: vi.fn(), onSaved: vi.fn() };
    const view = render(<ProvisioningForm {...props} customerName="2f0c-uuid" />);
    // While the customer is loading there is only an id to show; it must not become a company name.
    expect(await screen.findByRole('textbox', { name: 'نام شرکت حسابداری' })).toHaveValue('');
    view.rerender(<ProvisioningForm {...props} customerName="CUS-0001 — الف — ب" defaultCompanyName="الف — ب" />);
    expect(textbox('نام شرکت حسابداری')).toHaveValue('الف — ب');

    fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: 'نام دلخواه' } });
    view.rerender(<ProvisioningForm {...props} customerName="CUS-0001 — ج" defaultCompanyName="ج" />);
    expect(textbox('نام شرکت حسابداری')).toHaveValue('نام دلخواه');
  });

  it('shows four numbered sections and tracks their completion in the step list', async () => {
    mockApi();
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());

    for (const title of ['مقصد و مجوز', 'اطلاعات شرکت', 'دوره مالی', 'مدیر اولیه']) {
      expect(screen.getByRole('region', { name: title })).toBeInTheDocument();
    }
    const steps = screen.getByRole('navigation', { name: 'مراحل تنظیم راه‌اندازی' });
    expect(within(steps).getByText('۳ از ۴ بخش کامل است')).toBeInTheDocument();
    expect(within(steps).getByRole('link', { name: /مدیر اولیه/ })).toHaveAttribute('aria-current', 'step');

    fillRequired();
    expect(within(steps).getByText('۴ از ۴ بخش کامل است')).toBeInTheDocument();
    expect(within(steps).queryByRole('link', { current: 'step' })).not.toBeInTheDocument();
  });

  it('reviews a valid form before sending and cancels the review when a field changes', async () => {
    const fetchMock = mockApi({ post: () => response({ id: 'p1' }, 201) });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    fillRequired();

    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
    const review = await screen.findByRole('region', { name: 'مرور پیش از ثبت نهایی' });
    expect(within(review).getByText('نصب اصلی (INSTALL-01)')).toBeInTheDocument();
    expect(within(review).getByText('LIC-001 — FARANOU')).toBeInTheDocument();
    expect(within(review).getByText('مالی، فروش')).toBeInTheDocument();
    expect(within(review).getByText('شرکت الف — مستقل')).toBeInTheDocument();
    expect(within(review).getByText('سال مالی ۱۴۰۵: ۱ فروردین ۱۴۰۵ تا ۲۹ اسفند ۱۴۰۵')).toBeInTheDocument();
    expect(posts(fetchMock)).toHaveLength(0);

    fireEvent.change(textbox('نام شرکت حسابداری'), { target: { value: 'شرکت ب' } });
    expect(screen.queryByRole('region', { name: 'مرور پیش از ثبت نهایی' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /ثبت نهایی/ })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'بررسی پیش از ثبت' }));
    fireEvent.click(await screen.findByRole('button', { name: 'بازگشت به ویرایش' }));
    expect(screen.queryByRole('region', { name: 'مرور پیش از ثبت نهایی' })).not.toBeInTheDocument();
    expect(posts(fetchMock)).toHaveLength(0);

    await submitWithReview();
    await waitFor(() => expect(posts(fetchMock)).toHaveLength(1));
    expect(JSON.parse(String((posts(fetchMock)[0]![1] as RequestInit).body))).toMatchObject({ companyName: 'شرکت ب' });
  });

  it('does not skip the review when the review button is double-clicked', async () => {
    const fetchMock = mockApi({ post: () => response({ id: 'p1' }, 201) });
    renderForm();
    await waitFor(() => expect(screen.getByRole('checkbox', { name: 'مالی' })).toBeChecked());
    fillRequired();

    const button = screen.getByRole('button', { name: 'بررسی پیش از ثبت' });
    fireEvent.click(button);
    fireEvent.click(button);
    fireEvent.submit(button.closest('form')!);
    expect(await screen.findByRole('region', { name: 'مرور پیش از ثبت نهایی' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: /ثبت نهایی درخواست راه‌اندازی/ })).toBeDisabled();
    expect(posts(fetchMock)).toHaveLength(0);
  });
});
