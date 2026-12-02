import { useCallback, useEffect, useRef, useState } from 'react';
import { RefreshCw } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { InlineAlert } from '@/components/ui/form-primitives';
import {
  GET_INIT,
  VendorApiError,
  commonStatusMessage,
  errorCodeOf,
  readErrorBody,
} from '@/lib/vendorApi';
import { toPersianDigits } from '@/lib/persian';

/**
 * Real operational counters for the overview page, sourced exclusively from
 * `GET /api/vendor/metrics/overview` (permission `vendor.customers.read`,
 * response is no-store). There are no sample or placeholder numbers: a zero is
 * a real zero, any failure is shown as a failure with retry, and previous data
 * is explicitly marked stale instead of being presented as fresh. Historical
 * trends and service-health widgets are intentionally absent because no read
 * API exposes them yet (decision recorded in the PR handoff).
 */

export type VendorMetricsSection =
  | 'customers'
  | 'installations'
  | 'licenses'
  | 'approvals'
  | 'sales'
  | 'readiness';

type VendorMetricsOverview = {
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

const METRIC_FIELDS = [
  'customersTotal',
  'customersActive',
  'installationsActive',
  'licensesIssued',
  'licensesDraft',
  'licensesExpiringSoon',
  'licensesExpired',
  'provisioningAwaitingSigner',
  'provisioningPendingDelivery',
  'provisioningConfirmed',
  'provisioningFailed',
  'amendmentsIssued',
  'amendmentsDelivered',
  'paymentsAwaitingDecision',
  'approvalsPending',
] as const;

function isVendorMetricsOverview(value: unknown): value is VendorMetricsOverview {
  if (!value || typeof value !== 'object') return false;
  const record = value as Record<string, unknown>;
  if (typeof record.generatedAtUtc !== 'string') return false;
  if (
    record.lastAuditEventAtUtc !== null &&
    typeof record.lastAuditEventAtUtc !== 'string'
  ) {
    return false;
  }
  return METRIC_FIELDS.every(field => typeof record[field] === 'number');
}

function overviewMessage(status: number): string {
  if (status === 403) {
    return 'حساب شما مجوز مشاهدهٔ شاخص‌های عملیاتی Vendor را ندارد.';
  }
  return (
    commonStatusMessage(status) ??
    'دریافت شاخص‌های عملیاتی ناموفق بود؛ دوباره تلاش کنید.'
  );
}

function formatPersianDateTime(value: string): string {
  return new Date(value).toLocaleString('fa-IR');
}

type MetricCellProps = {
  label: string;
  value: string;
  detail?: string;
  tone?: 'default' | 'warn' | 'danger';
  target?: VendorMetricsSection;
  onNavigate?: (section: VendorMetricsSection) => void;
};

function MetricCell({ label, value, detail, tone, target, onNavigate }: MetricCellProps) {
  const valueClass =
    tone === 'warn' ? 'warn' : tone === 'danger' ? 'danger' : undefined;
  const content = (
    <>
      <span>{label}</span>
      <b className={valueClass}>{value}</b>
      {detail ? <small>{detail}</small> : null}
    </>
  );
  if (!target || !onNavigate) {
    return <div className="metric">{content}</div>;
  }
  return (
    <button
      type="button"
      className="metric metric-btn rounded-xl bg-white"
      onClick={() => onNavigate(target)}
      aria-label={`مشاهدهٔ ${label}`}
    >
      {content}
    </button>
  );
}

export function VendorOverviewMetrics({
  permissions,
  onNavigate,
}: {
  permissions: string[];
  onNavigate: (section: VendorMetricsSection) => void;
}) {
  // The API requires `vendor.customers.read`; the UI mirrors that gate so an
  // operator without the permission sees nothing instead of a 403 banner.
  const canRead = permissions.includes('vendor.customers.read');

  const [status, setStatus] = useState<'loading' | 'ready' | 'error'>('loading');
  const [data, setData] = useState<VendorMetricsOverview | null>(null);
  const [error, setError] = useState('');
  const [stale, setStale] = useState(false);
  const [refreshing, setRefreshing] = useState(false);

  const requestIdRef = useRef(0);
  const abortRef = useRef<AbortController | null>(null);
  const dataRef = useRef<VendorMetricsOverview | null>(null);

  const load = useCallback(async () => {
    if (!canRead) return;
    const id = ++requestIdRef.current;
    abortRef.current?.abort();
    const controller = new AbortController();
    abortRef.current = controller;
    setRefreshing(true);
    setError('');
    try {
      const response = await fetch('/api/vendor/metrics/overview', {
        ...GET_INIT,
        signal: controller.signal,
      });
      if (id !== requestIdRef.current) return;
      if (!response.ok) {
        const body = await readErrorBody(response);
        throw new VendorApiError(
          response.status,
          errorCodeOf(body),
          body,
          overviewMessage(response.status),
        );
      }
      const payload: unknown = await response.json();
      if (id !== requestIdRef.current) return;
      if (!isVendorMetricsOverview(payload)) {
        throw new VendorApiError(
          0,
          'invalid_overview_payload',
          {},
          'پاسخ شاخص‌های عملیاتی با قرارداد مورد انتظار سازگار نیست.',
        );
      }
      dataRef.current = payload;
      setData(payload);
      setStale(false);
      setStatus('ready');
    } catch (reason) {
      if (id !== requestIdRef.current || controller.signal.aborted) return;
      const message =
        reason instanceof VendorApiError
          ? reason.message
          : 'برقراری ارتباط با سرور مرکزی ممکن نشد؛ دوباره تلاش کنید.';
      setError(message);
      setStale(Boolean(dataRef.current));
      setStatus(dataRef.current ? 'ready' : 'error');
    } finally {
      if (id === requestIdRef.current) setRefreshing(false);
    }
  }, [canRead]);

  useEffect(() => {
    void load();
    return () => abortRef.current?.abort();
  }, [load]);

  if (!canRead) return null;

  const overview = data;
  const allZero =
    Boolean(overview) &&
    overview!.customersTotal === 0 &&
    overview!.installationsActive === 0 &&
    overview!.licensesIssued === 0 &&
    overview!.provisioningAwaitingSigner === 0 &&
    overview!.provisioningPendingDelivery === 0;

  const retryButton = (
    <Button type="button" variant="outline" size="sm" onClick={() => void load()} disabled={refreshing}>
      تلاش دوباره
    </Button>
  );

  const cards: MetricCellProps[] = overview
    ? [
        {
          label: 'مشتریان',
          value: toPersianDigits(overview.customersTotal),
          detail: `فعال: ${toPersianDigits(overview.customersActive)} · غیرفعال: ${toPersianDigits(
            overview.customersTotal - overview.customersActive,
          )}`,
          target: 'customers',
        },
        {
          label: 'نصب‌های فعال',
          value: toPersianDigits(overview.installationsActive),
          target: 'installations',
        },
        {
          label: 'لایسنس‌های صادرشده',
          value: toPersianDigits(overview.licensesIssued),
          detail: `پیش‌نویس: ${toPersianDigits(overview.licensesDraft)}`,
          target: 'licenses',
        },
        {
          label: 'نزدیک انقضا',
          value: toPersianDigits(overview.licensesExpiringSoon),
          detail: 'لایسنس دوره‌ای با سررسید در ۳۰ روز آینده',
          tone: overview.licensesExpiringSoon > 0 ? 'warn' : 'default',
          target: 'licenses',
        },
        {
          label: 'لایسنس‌های منقضی',
          value: toPersianDigits(overview.licensesExpired),
          tone: overview.licensesExpired > 0 ? 'danger' : 'default',
          target: 'licenses',
        },
        {
          label: 'راه‌اندازی در جریان',
          value: toPersianDigits(
            overview.provisioningAwaitingSigner + overview.provisioningPendingDelivery,
          ),
          detail:
            `در انتظار امضا: ${toPersianDigits(overview.provisioningAwaitingSigner)}` +
            ` · در انتظار تحویل: ${toPersianDigits(overview.provisioningPendingDelivery)}` +
            ` · تأییدشده: ${toPersianDigits(overview.provisioningConfirmed)}` +
            ` · ناموفق: ${toPersianDigits(overview.provisioningFailed)}`,
          tone: overview.provisioningFailed > 0 ? 'warn' : 'default',
          target: 'readiness',
        },
        {
          label: 'Amendment لایسنس',
          value: toPersianDigits(overview.amendmentsIssued),
          detail: `تحویل‌شده: ${toPersianDigits(overview.amendmentsDelivered)}`,
          target: 'licenses',
        },
        {
          label: 'در انتظار تصمیم',
          value: toPersianDigits(overview.approvalsPending),
          detail: `پرداخت در انتظار تصمیم: ${toPersianDigits(overview.paymentsAwaitingDecision)}`,
          tone: overview.approvalsPending > 0 ? 'warn' : 'default',
          target: 'approvals',
        },
        {
          label: 'آخرین رخداد ممیزی',
          value: overview.lastAuditEventAtUtc
            ? formatPersianDateTime(overview.lastAuditEventAtUtc)
            : '—',
          detail: 'زمان ثبت آخرین رخداد زنجیرهٔ Audit',
        },
      ]
    : [];

  return (
    <section aria-label="شاخص‌های عملیاتی از دادهٔ واقعی Vendor" className="space-y-3">
      {status === 'loading' ? (
        <p role="status" className="text-sm text-muted-foreground">
          در حال دریافت شاخص‌های عملیاتی…
        </p>
      ) : null}

      {status === 'error' ? (
        <InlineAlert variant="error" title="دریافت شاخص‌های عملیاتی انجام نشد" action={retryButton}>
          {error}
        </InlineAlert>
      ) : null}

      {status === 'ready' && overview ? (
        <>
          {stale ? (
            <InlineAlert variant="warning" title="به‌روزرسانی ناموفق بود" action={retryButton}>
              شاخص‌های زیر از آخرین دریافت موفق نمایش داده می‌شوند و ممکن است قدیمی باشند. {error}
            </InlineAlert>
          ) : null}

          {allZero ? (
            <p className="text-xs text-muted-foreground">
              تاکنون رکورد عملیاتی ثبت نشده است و اعداد صفر واقعی هستند.
            </p>
          ) : null}

          <div className="metrics !mb-1">
            {cards.map(card => (
              <MetricCell key={card.label} {...card} onNavigate={onNavigate} />
            ))}
          </div>

          <div className="flex flex-wrap items-center justify-between gap-2">
            <small className="text-muted-foreground">
              آخرین به‌روزرسانی: {formatPersianDateTime(overview.generatedAtUtc)}
            </small>
            <Button
              type="button"
              variant="outline"
              size="sm"
              onClick={() => void load()}
              disabled={refreshing}
              aria-label="تازه‌سازی شاخص‌های عملیاتی"
            >
              <RefreshCw size={14} aria-hidden="true" />
              {refreshing ? 'در حال به‌روزرسانی…' : 'تازه‌سازی'}
            </Button>
          </div>
        </>
      ) : null}
    </section>
  );
}

export default VendorOverviewMetrics;
