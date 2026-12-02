import { useCallback, useEffect, useState } from 'react';
import { RefreshCw } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent } from '@/components/ui/card';
import { InlineAlert } from '@/components/ui/form-primitives';
import { GET_INIT, commonStatusMessage, errorCodeOf, readErrorBody } from '@/lib/vendorApi';
import { toPersianDigits } from '@/lib/persian';
import { isoToJalali } from '@/lib/jalali';

/**
 * Shape of GET /api/vendor/metrics/overview: aggregate counters computed from persisted Vendor
 * rows only (no PII, no payload content, no secrets). Field names mirror the server record's
 * camelCase JSON contract; the endpoint is no-store and gated by `vendor.customers.read`.
 */
export type VendorMetricsOverview = {
  generatedAtUtc: string;
  customersTotal: number;
  customersActive: number;
  installationsActive: number;
  licensesIssued: number;
  licensesDraft: number;
  licensesExpiringSoon: number;
  licensesExpired: number;
  provisioningAwaitingSigner: number;
  provisioningPendingDelivery: number;
  provisioningConfirmed: number;
  provisioningFailed: number;
  amendmentsIssued: number;
  amendmentsDelivered: number;
  paymentsAwaitingDecision: number;
  approvalsPending: number;
  lastAuditEventAtUtc: string | null;
};

/** Deterministic Jalali-date + UTC clock stamp; no locale-dependent output in tests or runtime. */
export function formatUtcStamp(iso: string): string {
  const date = isoToJalali(iso.slice(0, 10));
  if (!date) return iso;
  const clock = iso.slice(11, 16);
  const jalali =
    `${toPersianDigits(date.year)}/${toPersianDigits(String(date.month).padStart(2, '0'))}` +
    `/${toPersianDigits(String(date.day).padStart(2, '0'))}`;
  return `${jalali} — ${toPersianDigits(clock)} UTC`;
}

async function loadMetrics(): Promise<VendorMetricsOverview> {
  const response = await fetch('/api/vendor/metrics/overview', GET_INIT);
  if (!response.ok) {
    const body = await readErrorBody(response);
    const code = errorCodeOf(body);
    throw new Error(
      commonStatusMessage(response.status) ??
        (code ? `دریافت شاخص‌های عملیاتی ناموفق بود (${code}).` : null) ??
        'دریافت شاخص‌های عملیاتی ناموفق بود؛ کمی بعد دوباره تلاش کنید.',
    );
  }
  return (await response.json()) as VendorMetricsOverview;
}

/**
 * Live operational counters for the Vendor control-plane landing page, fed exclusively by the
 * real `/api/vendor/metrics/overview` endpoint. Rendered only for admins holding
 * `vendor.customers.read`; without it the band stays absent instead of showing an error for a
 * permission the operator intentionally does not have. No sample or placeholder numbers: a
 * zero is a real zero from the Vendor database.
 */
export function VendorOverviewMetrics({ permissions }: { permissions: readonly string[] }) {
  const canRead = permissions.includes('vendor.customers.read');
  const [metrics, setMetrics] = useState<VendorMetricsOverview | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(false);
  const [reloadKey, setReloadKey] = useState(0);

  const load = useCallback(async () => {
    setLoading(true);
    setError(null);
    try {
      setMetrics(await loadMetrics());
    } catch (loadError) {
      setMetrics(null);
      setError(loadError instanceof Error ? loadError.message : 'دریافت شاخص‌های عملیاتی ناموفق بود.');
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    if (canRead) void load();
  }, [canRead, load, reloadKey]);

  if (!canRead) return null;

  const pendingProvisioning = metrics
    ? metrics.provisioningAwaitingSigner + metrics.provisioningPendingDelivery
    : 0;

  const cards: Array<{ label: string; value: number; hint: string; warn?: boolean }> = metrics
    ? [
        { label: 'مشتریان فعال', value: metrics.customersActive, hint: `از مجموع ${toPersianDigits(metrics.customersTotal)} مشتری ثبت‌شده` },
        { label: 'نصب‌های فعال', value: metrics.installationsActive, hint: 'نصب‌های با وضعیت Active' },
        { label: 'در آستانهٔ انقضا (۳۰ روز)', value: metrics.licensesExpiringSoon, hint: 'لایسنس‌های صادرهٔ term با پایان نزدیک', warn: metrics.licensesExpiringSoon > 0 },
        { label: 'لایسنس منقضی', value: metrics.licensesExpired, hint: 'لایسنس‌های صادرهٔ term با پایان گذشته', warn: metrics.licensesExpired > 0 },
        { label: 'Provisioning در انتظار', value: pendingProvisioning, hint: 'امضا یا تحویل بسته در جریان است', warn: pendingProvisioning > 0 },
        { label: 'Provisioning ناموفق', value: metrics.provisioningFailed, hint: 'نیازمند بررسی و Retry مجاز', warn: metrics.provisioningFailed > 0 },
        { label: 'پرداخت در انتظار تصمیم', value: metrics.paymentsAwaitingDecision, hint: 'پرداخت‌های ثبت‌شده بدون تأیید/رد', warn: metrics.paymentsAwaitingDecision > 0 },
        { label: 'تأییدهای در انتظار', value: metrics.approvalsPending, hint: 'درخواست‌های Pending طبق D-109', warn: metrics.approvalsPending > 0 },
      ]
    : [];

  return (
    <section aria-label="شاخص‌های عملیاتی زنده" className="mb-5">
      <div className="mb-3 flex flex-wrap items-center justify-between gap-2">
        <h2 className="text-sm font-bold text-[#4b5c6f]">شاخص‌های عملیاتی زنده</h2>
        <div className="flex items-center gap-3">
          {metrics ? (
            <span className="text-xs text-slate-500">
              آخرین به‌روزرسانی: {formatUtcStamp(metrics.generatedAtUtc)}
            </span>
          ) : null}
          <Button
            type="button"
            variant="outline"
            size="sm"
            onClick={() => setReloadKey(key => key + 1)}
            disabled={loading}
          >
            <RefreshCw size={14} /> به‌روزرسانی
          </Button>
        </div>
      </div>

      {error ? (
        <InlineAlert variant="error" title="شاخص‌ها دریافت نشد" className="mb-3">
          {error}
        </InlineAlert>
      ) : null}
      {loading ? (
        <p role="status" className="text-sm text-muted-foreground">
          در حال دریافت شاخص‌های عملیاتی…
        </p>
      ) : null}
      {metrics ? (
        <div className="metrics" aria-live="polite">
          {cards.map(card => (
            <Card key={card.label} className="metric">
              <CardContent>
                <span>{card.label}</span>
                <b className={card.warn ? 'warn' : undefined}>{toPersianDigits(card.value)}</b>
                <small>{card.hint}</small>
              </CardContent>
            </Card>
          ))}
        </div>
      ) : null}
      {metrics?.lastAuditEventAtUtc ? (
        <p className="text-xs text-slate-500">
          آخرین رخداد Audit: {formatUtcStamp(metrics.lastAuditEventAtUtc)}
        </p>
      ) : null}
    </section>
  );
}
