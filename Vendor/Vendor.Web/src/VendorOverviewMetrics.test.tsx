import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { VendorOverviewMetrics, type VendorMetricsSection } from './VendorOverviewMetrics';

afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

// Every rendered counter value below is deliberately unique so tests can target each card value.
const overview = (overrides: Record<string, unknown> = {}) => ({
  generatedAtUtc: '2026-12-02T10:00:00Z',
  customersTotal: 12,
  customersActive: 9,
  installationsActive: 7,
  licensesIssued: 15,
  licensesDraft: 2,
  licensesExpiringSoon: 3,
  licensesExpired: 1,
  provisioningAwaitingSigner: 2,
  provisioningPendingDelivery: 2,
  provisioningConfirmed: 8,
  provisioningFailed: 1,
  amendmentsIssued: 5,
  amendmentsDelivered: 1,
  paymentsAwaitingDecision: 1,
  approvalsPending: 6,
  lastAuditEventAtUtc: '2026-12-02T09:30:00Z',
  ...overrides,
});

const READ_PERMISSION = ['vendor.customers.read'];

function deferredResponse() {
  let resolve!: (value: ReturnType<typeof response>) => void;
  const promise = new Promise<ReturnType<typeof response>>(r => { resolve = r; });
  return { promise, resolve };
}

function stubFetch(handler: (url: string) => ReturnType<typeof response> | Promise<ReturnType<typeof response>>) {
  const fetchMock = vi.fn(async (input: RequestInfo | URL) => handler(String(input)));
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

describe('VendorOverviewMetrics', () => {
  it('renders real counters with Persian digits and honest details from the API', async () => {
    stubFetch(() => response(overview()));
    const onNavigate = vi.fn();

    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={onNavigate} />);

    expect(await screen.findByText('۱۲')).toBeInTheDocument();
    expect(screen.getByText('فعال: ۹ · غیرفعال: ۳')).toBeInTheDocument();
    expect(screen.getByText('۷')).toBeInTheDocument();
    expect(screen.getByText('۱۵')).toBeInTheDocument();
    expect(screen.getByText('پیش‌نویس: ۲')).toBeInTheDocument();
    expect(screen.getByText('۳')).toBeInTheDocument();
    expect(screen.getByText('۱')).toBeInTheDocument();
    expect(screen.getByText('۴')).toBeInTheDocument();
    expect(screen.getByText(/در انتظار امضا: ۲/)).toBeInTheDocument();
    expect(screen.getByText('۵')).toBeInTheDocument();
    expect(screen.getByText(/تحویل‌شده: ۱/)).toBeInTheDocument();
    expect(screen.getByText('۶')).toBeInTheDocument();
    expect(screen.getByText(/پرداخت در انتظار تصمیم: ۱/)).toBeInTheDocument();
    expect(screen.getByText('آخرین رخداد ممیزی')).toBeInTheDocument();
    expect(screen.getByText(/آخرین به‌روزرسانی:/)).toBeInTheDocument();
    expect(screen.queryByText('در حال دریافت شاخص‌های عملیاتی…')).not.toBeInTheDocument();
  });

  it('shows a loading state while the request is in flight', async () => {
    const { promise, resolve } = deferredResponse();
    stubFetch(() => promise);
    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={vi.fn()} />);

    expect(screen.getByRole('status')).toHaveTextContent('در حال دریافت شاخص‌های عملیاتی…');
    resolve(response(overview()));
    await waitFor(() => expect(screen.getByText('۱۲')).toBeInTheDocument());
  });

  it('maps an unauthorized session to a clear error without any numbers', async () => {
    stubFetch(() => response({}, 401));
    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={vi.fn()} />);

    expect(await screen.findByText('نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.')).toBeInTheDocument();
    expect(screen.queryByText('۱۲')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'تلاش دوباره' })).toBeEnabled();
  });

  it('maps a forbidden response to the permission message', async () => {
    stubFetch(() => response({}, 403));
    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={vi.fn()} />);

    expect(await screen.findByText('حساب شما مجوز مشاهدهٔ شاخص‌های عملیاتی Vendor را ندارد.')).toBeInTheDocument();
    expect(screen.queryByText('۱۲')).not.toBeInTheDocument();
  });

  it('shows a failure with retry and succeeds after the retry', async () => {
    let fail = true;
    stubFetch(() => (fail ? response({}, 500) : response(overview())));
    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={vi.fn()} />);

    expect(await screen.findByText('دریافت شاخص‌های عملیاتی انجام نشد')).toBeInTheDocument();
    expect(screen.getByText('خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.')).toBeInTheDocument();
    expect(screen.queryByText('۱۲')).not.toBeInTheDocument();

    fail = false;
    fireEvent.click(screen.getByRole('button', { name: 'تلاش دوباره' }));
    expect(await screen.findByText('۱۲')).toBeInTheDocument();
    expect(screen.queryByText('دریافت شاخص‌های عملیاتی انجام نشد')).not.toBeInTheDocument();
  });

  it('marks previous data as stale instead of presenting it as fresh when a refresh fails', async () => {
    let fail = false;
    stubFetch(() => (fail ? response({}, 500) : response(overview())));
    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={vi.fn()} />);

    expect(await screen.findByText('۱۲')).toBeInTheDocument();

    fail = true;
    fireEvent.click(screen.getByRole('button', { name: 'تازه‌سازی شاخص‌های عملیاتی' }));
    expect(await screen.findByText('به‌روزرسانی ناموفق بود')).toBeInTheDocument();
    expect(screen.getByText(/شاخص‌های زیر از آخرین دریافت موفق نمایش داده می‌شوند/)).toBeInTheDocument();
    // The previous snapshot stays visible but is explicitly marked, never presented as fresh.
    expect(screen.getByText('۱۲')).toBeInTheDocument();
    expect(screen.getByText(/آخرین به‌روزرسانی:/)).toBeInTheDocument();

    fail = false;
    fireEvent.click(screen.getByRole('button', { name: 'تلاش دوباره' }));
    await waitFor(() => expect(screen.queryByText('به‌روزرسانی ناموفق بود')).not.toBeInTheDocument());
    expect(screen.getByText('۱۲')).toBeInTheDocument();
  });

  it('navigates from metric cards to the related sections and keeps the audit cell non-navigable', async () => {
    stubFetch(() => response(overview()));
    const onNavigate = vi.fn<(section: VendorMetricsSection) => void>();
    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={onNavigate} />);

    await screen.findByText('۱۲');
    fireEvent.click(screen.getByRole('button', { name: 'مشاهدهٔ مشتریان' }));
    expect(onNavigate).toHaveBeenNthCalledWith(1, 'customers');
    fireEvent.click(screen.getByRole('button', { name: 'مشاهدهٔ نصب‌های فعال' }));
    expect(onNavigate).toHaveBeenNthCalledWith(2, 'installations');
    fireEvent.click(screen.getByRole('button', { name: 'مشاهدهٔ لایسنس‌های صادرشده' }));
    expect(onNavigate).toHaveBeenNthCalledWith(3, 'licenses');
    fireEvent.click(screen.getByRole('button', { name: 'مشاهدهٔ در انتظار تصمیم' }));
    expect(onNavigate).toHaveBeenNthCalledWith(4, 'approvals');
    expect(screen.queryByRole('button', { name: 'مشاهدهٔ آخرین رخداد ممیزی' })).not.toBeInTheDocument();
  });

  it('renders nothing for an operator without vendor.customers.read', () => {
    stubFetch(() => response(overview()));
    const { container } = render(<VendorOverviewMetrics permissions={[]} onNavigate={vi.fn()} />);

    expect(container).toBeEmptyDOMElement();
  });

  it('shows honest zeros with an explanatory note when no operational record exists yet', async () => {
    const zeros = overview({
      customersTotal: 0,
      customersActive: 0,
      installationsActive: 0,
      licensesIssued: 0,
      licensesDraft: 0,
      licensesExpiringSoon: 0,
      licensesExpired: 0,
      provisioningAwaitingSigner: 0,
      provisioningPendingDelivery: 0,
      provisioningConfirmed: 0,
      provisioningFailed: 0,
      amendmentsIssued: 0,
      amendmentsDelivered: 0,
      paymentsAwaitingDecision: 0,
      approvalsPending: 0,
      lastAuditEventAtUtc: null,
    });
    stubFetch(() => response(zeros));
    render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={vi.fn()} />);

    expect(
      await screen.findByText('تاکنون رکورد عملیاتی ثبت نشده است و اعداد صفر واقعی هستند.'),
    ).toBeInTheDocument();
    expect(screen.getAllByText('۰').length).toBeGreaterThan(0);
    expect(screen.getByText('—')).toBeInTheDocument();
  });

  it('ignores a response that arrives after unmount instead of rendering stale data', async () => {
    const { promise, resolve } = deferredResponse();
    stubFetch(() => promise);
    const { unmount } = render(<VendorOverviewMetrics permissions={READ_PERMISSION} onNavigate={vi.fn()} />);

    unmount();
    resolve(response(overview()));

    // Give the pending promise a chance to run its handler; nothing may be rendered or crash.
    await Promise.resolve();
    expect(document.body.querySelector('[aria-label="شاخص‌های عملیاتی از دادهٔ واقعی Vendor"]')).toBeNull();
  });
});
