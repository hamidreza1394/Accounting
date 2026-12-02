import { afterEach, describe, expect, it, vi } from 'vitest';
import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { VendorOverviewMetrics, formatUtcStamp } from './VendorOverviewMetrics';

afterEach(() => { cleanup(); vi.restoreAllMocks(); vi.unstubAllGlobals(); });

function response(body: unknown, status = 200) {
  return { ok: status >= 200 && status < 300, status, json: async () => body };
}

const metricsPayload = {
  generatedAtUtc: '2026-12-02T09:30:00Z',
  customersTotal: 7,
  customersActive: 3,
  installationsActive: 3,
  licensesIssued: 9,
  licensesDraft: 1,
  licensesExpiringSoon: 2,
  licensesExpired: 4,
  provisioningAwaitingSigner: 2,
  provisioningPendingDelivery: 1,
  provisioningConfirmed: 10,
  provisioningFailed: 1,
  amendmentsIssued: 1,
  amendmentsDelivered: 2,
  paymentsAwaitingDecision: 2,
  approvalsPending: 1,
  lastAuditEventAtUtc: '2026-12-02T09:25:00Z',
};

describe('VendorOverviewMetrics', () => {
  it('renders nothing for operators without vendor.customers.read', () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    const { container } = render(<VendorOverviewMetrics permissions={['vendor.sales.read']} />);
    expect(container).toBeEmptyDOMElement();
    expect(fetchMock).not.toHaveBeenCalled();
  });

  it('shows a live status while the counters are loading', async () => {
    let resolveFetch: (value: unknown) => void = () => undefined;
    vi.stubGlobal('fetch', vi.fn(() => new Promise(resolve => { resolveFetch = resolve; })));
    render(<VendorOverviewMetrics permissions={['vendor.customers.read']} />);
    expect(await screen.findByRole('status')).toHaveTextContent('در حال دریافت شاخص‌های عملیاتی');
    resolveFetch(response(metricsPayload));
  });

  it('renders real counters in Persian digits from the endpoint payload', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => {
      expect(String(input)).toBe('/api/vendor/metrics/overview');
      return Promise.resolve(response(metricsPayload));
    }));
    render(<VendorOverviewMetrics permissions={['vendor.customers.read']} />);

    expect(await screen.findByText('از مجموع ۷ مشتری ثبت‌شده')).toBeInTheDocument();
    expect(screen.getByText('در آستانهٔ انقضا (۳۰ روز)')).toBeInTheDocument();
    // Awaiting signer + pending delivery are aggregated into one counter (2 + 1 = ۳).
    const pendingCard = screen.getByText('امضا یا تحویل بسته در جریان است').closest('.metric');
    expect(pendingCard?.textContent).toContain('۳');
    // Expiring-soon carries the warn styling; a zero would not.
    const expiringCard = screen.getByText('لایسنس‌های صادرهٔ term با پایان نزدیک').closest('.metric');
    expect(expiringCard?.textContent).toContain('۲');
    expect(screen.getByText(/آخرین رخداد Audit:/)).toBeInTheDocument();
    expect(screen.getByText(/آخرین به‌روزرسانی: ۱۴۰۵\/۰۹\/۱۱/)).toBeInTheDocument();
  });

  it('maps a server failure to a Persian message and recovers through the retry button', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(response({ error: 'internal_error' }, 500))
      .mockResolvedValueOnce(response(metricsPayload));
    vi.stubGlobal('fetch', fetchMock);
    render(<VendorOverviewMetrics permissions={['vendor.customers.read']} />);

    expect(await screen.findByRole('alert')).toHaveTextContent('خطای داخلی سامانه');
    fireEvent.click(screen.getByRole('button', { name: /به‌روزرسانی/ }));
    expect(await screen.findByText('از مجموع ۷ مشتری ثبت‌شده')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledTimes(2);
  });

  it('uses the shared session message on 401', async () => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(response({}, 401)));
    render(<VendorOverviewMetrics permissions={['vendor.customers.read']} />);
    expect(await screen.findByRole('alert')).toHaveTextContent('نشست شما معتبر نیست');
  });

  it('formats Jalali date stamps deterministically', () => {
    expect(formatUtcStamp('2026-12-02T09:30:00Z')).toBe('۱۴۰۵/۰۹/۱۱ — ۰۹:۳۰ UTC');
  });
});
