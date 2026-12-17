import { useCallback, useEffect, useState } from 'react';
import {
  AlertTriangle,
  Building2,
  CheckCircle2,
  CreditCard,
  FileKey,
  RefreshCw,
  Rocket,
  Server,
  ShieldCheck,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { InlineAlert } from '@/components/ui/form-primitives';
import { formatDateTime } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { commonStatusMessage, getJson } from '@/lib/vendorApi';
import { canOpenSection, type VendorSection } from '@/lib/vendorRoutes';

export type VendorMetricsOverviewDto = {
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

export type DashboardTargetSection =
  | 'customers'
  | 'installations'
  | 'contracts'
  | 'licenses'
  | 'approvals'
  | 'sales'
  | 'securityOps';

type DonutSlice = {
  key: string;
  label: string;
  count: number;
  color: string;
};

export function VendorLiveMetricsPanel({
  permissions,
  onNavigate,
}: {
  permissions: string[];
  onNavigate: (section: DashboardTargetSection) => void;
}) {
  /**
   * A KPI tile is a navigation shortcut, so it must honour the same permission as the sidebar
   * item it duplicates. The numbers stay visible (the overview is a read the session may make),
   * but a tile that would open a page the session cannot load is not clickable.
   */
  const navigationProps = (target: DashboardTargetSection) => {
    const allowed = canOpenSection(target as VendorSection, permissions);
    return {
      disabled: !allowed,
      'aria-disabled': allowed ? undefined : true,
      title: allowed ? undefined : 'حساب شما مجوز باز کردن این صفحه را ندارد.',
    } as const;
  };
  const canReadMetrics = permissions.includes('vendor.customers.read');
  const [data, setData] = useState<VendorMetricsOverviewDto | null>(null);
  const [loading, setLoading] = useState(canReadMetrics);
  const [error, setError] = useState('');
  const [activeTooltip, setActiveTooltip] = useState<string | null>(null);

  const loadMetrics = useCallback(async () => {
    if (!canReadMetrics) {
      setLoading(false);
      return;
    }
    setLoading(true);
    setError('');
    try {
      const body = await getJson<VendorMetricsOverviewDto>('/api/vendor/metrics/overview',
        status => commonStatusMessage(status) ?? 'بارگذاری شاخص‌های زنده داشبورد انجام نشد.');
      setData(body);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'خطا در ارتباط با سرویس شاخص‌های عملیاتی.');
    } finally {
      setLoading(false);
    }
  }, [canReadMetrics]);

  useEffect(() => {
    void loadMetrics();
  }, [loadMetrics]);

  if (!canReadMetrics) {
    return null;
  }

  if (loading && !data) {
    return (
      <Card className="mb-5">
        <CardContent className="py-6 text-sm text-slate-500" role="status">
          در حال دریافت شاخص‌های زنده مشتریان، مجوزها و صف عملیات از سرور…
        </CardContent>
      </Card>
    );
  }

  if (error && !data) {
    return (
      <div className="mb-5 space-y-3">
        <InlineAlert variant="error" title="بارگذاری داشبورد عملیاتی ناموفق بود">
          <div className="flex flex-wrap items-center justify-between gap-3">
            <span>{error}</span>
            <Button type="button" variant="outline" size="sm" onClick={() => void loadMetrics()}>
              <RefreshCw className="size-3.5" />
              <span>تلاش مجدد</span>
            </Button>
          </div>
        </InlineAlert>
      </div>
    );
  }

  if (!data) {
    return null;
  }

  const healthyIssued = Math.max(
    0,
    data.licensesIssued - data.licensesExpiringSoon - data.licensesExpired,
  );
  const licenseSlices: DonutSlice[] = [
    { key: 'healthy', label: 'صادرشده معتبر', count: healthyIssued, color: '#0f766e' },
    { key: 'expiring', label: 'در آستانه انقضا (۳۰ روز)', count: data.licensesExpiringSoon, color: '#d97706' },
    { key: 'expired', label: 'اشتراک مدت‌دار منقضی', count: data.licensesExpired, color: '#dc2626' },
    { key: 'draft', label: 'پیش‌نویس در انتظار صدور', count: data.licensesDraft, color: '#64748b' },
  ];
  const totalLicenseItems = licenseSlices.reduce((acc, item) => acc + item.count, 0);

  const pipelineBars = [
    {
      key: 'prov-confirmed',
      label: 'راه‌اندازی تأییدشده (ACK)',
      count: data.provisioningConfirmed,
      color: '#0f766e',
      target: 'installations' as DashboardTargetSection,
    },
    {
      key: 'prov-pending',
      label: 'در انتظار تحویل / امضا',
      count: data.provisioningAwaitingSigner + data.provisioningPendingDelivery,
      color: '#1d4ed8',
      target: 'installations' as DashboardTargetSection,
    },
    {
      key: 'prov-failed',
      label: 'راه‌اندازی ناموفق نیازمند بررسی',
      count: data.provisioningFailed,
      color: '#dc2626',
      target: 'installations' as DashboardTargetSection,
    },
    {
      key: 'amendments',
      label: 'اصلاحیه‌های مجوز (صادر / تحویل‌شده)',
      count: data.amendmentsIssued + data.amendmentsDelivered,
      color: '#7c3aed',
      target: 'licenses' as DashboardTargetSection,
    },
    {
      key: 'payments',
      label: 'پرداخت‌های در انتظار تأیید مالی',
      count: data.paymentsAwaitingDecision,
      color: '#d97706',
      target: 'sales' as DashboardTargetSection,
    },
    {
      key: 'approvals',
      label: 'درخواست‌های منتظر تصمیم‌گیری',
      count: data.approvalsPending,
      color: '#0369a1',
      target: 'approvals' as DashboardTargetSection,
    },
  ];
  const maxPipelineCount = Math.max(1, ...pipelineBars.map(item => item.count));

  const radius = 52;
  const circumference = 2 * Math.PI * radius;
  let cumulativeFraction = 0;

  return (
    <div className="mb-5 space-y-4" data-testid="vendor-live-metrics">
      <div className="flex flex-wrap items-center justify-between gap-2">
        <div className="text-xs text-slate-600">
          <strong>شاخص‌های زنده عملیاتی</strong> — محاسبه‌شده مستقیماً از پایگاه داده Vendor در{' '}
          {formatDateTime(data.generatedAtUtc)}
          {data.lastAuditEventAtUtc
            ? ` | آخرین رخداد ممیزی: ${formatDateTime(data.lastAuditEventAtUtc)}`
            : ''}
        </div>
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={() => void loadMetrics()}
          disabled={loading}
        >
          <RefreshCw className={`size-3.5 ${loading ? 'animate-spin' : ''}`} />
          <span>به‌روزرسانی شاخص‌ها</span>
        </Button>
      </div>

      {/* Live KPI Navigation Cards */}
      <div className="grid gap-3 sm:grid-cols-2 lg:grid-cols-4">
        <button
          type="button"
          {...navigationProps('customers')}
          onClick={() => onNavigate('customers')}
          className="text-right rounded-xl border border-slate-200 bg-white p-4 shadow-xs transition hover:border-[#163554]/40 focus:outline-none focus:ring-2 focus:ring-[#163554]"
        >
          <div className="flex items-center justify-between text-slate-500 text-xs">
            <span>مشتریان فعال / کل</span>
            <Building2 className="size-4 text-[#163554]" />
          </div>
          <div className="mt-2 text-2xl font-bold text-slate-900">
            {toPersianDigits(data.customersActive)}{' '}
            <span className="text-sm font-normal text-slate-500">
              از {toPersianDigits(data.customersTotal)}
            </span>
          </div>
          <div className="mt-1 text-xs text-emerald-700">مشاهده فهرست مشتریان ←</div>
        </button>

        <button
          type="button"
          {...navigationProps('installations')}
          onClick={() => onNavigate('installations')}
          className="text-right rounded-xl border border-slate-200 bg-white p-4 shadow-xs transition hover:border-[#163554]/40 focus:outline-none focus:ring-2 focus:ring-[#163554]"
        >
          <div className="flex items-center justify-between text-slate-500 text-xs">
            <span>نصب‌های فعال مشتریان</span>
            <Server className="size-4 text-[#163554]" />
          </div>
          <div className="mt-2 text-2xl font-bold text-slate-900">
            {toPersianDigits(data.installationsActive)}
          </div>
          <div className="mt-1 text-xs text-slate-600">مدیریت محیط‌های نصب ←</div>
        </button>

        <button
          type="button"
          {...navigationProps('licenses')}
          onClick={() => onNavigate('licenses')}
          className="text-right rounded-xl border border-slate-200 bg-white p-4 shadow-xs transition hover:border-[#163554]/40 focus:outline-none focus:ring-2 focus:ring-[#163554]"
        >
          <div className="flex items-center justify-between text-slate-500 text-xs">
            <span>مجوزهای صادرشده / هشدار انقضا</span>
            <FileKey className="size-4 text-[#163554]" />
          </div>
          <div className="mt-2 text-2xl font-bold text-slate-900">
            {toPersianDigits(data.licensesIssued)}{' '}
            {data.licensesExpiringSoon > 0 ? (
              <span className="text-xs font-semibold text-amber-700">
                ({toPersianDigits(data.licensesExpiringSoon)} رو به انقضا)
              </span>
            ) : null}
          </div>
          <div className="mt-1 text-xs text-slate-600">پیش‌نویس‌ها: {toPersianDigits(data.licensesDraft)} ←</div>
        </button>

        <button
          type="button"
          {...navigationProps(data.paymentsAwaitingDecision > 0 ? 'sales' : 'approvals')}
          onClick={() => onNavigate(data.paymentsAwaitingDecision > 0 ? 'sales' : 'approvals')}
          className="text-right rounded-xl border border-slate-200 bg-white p-4 shadow-xs transition hover:border-[#163554]/40 focus:outline-none focus:ring-2 focus:ring-[#163554]"
        >
          <div className="flex items-center justify-between text-slate-500 text-xs">
            <span>صف اقدام فوری (پرداخت / تصمیم)</span>
            <CreditCard className="size-4 text-[#163554]" />
          </div>
          <div className="mt-2 text-2xl font-bold text-slate-900">
            {toPersianDigits(data.paymentsAwaitingDecision + data.approvalsPending)}
          </div>
          <div className="mt-1 text-xs text-amber-700">
            پرداخت منتظر تأیید: {toPersianDigits(data.paymentsAwaitingDecision)} | تصمیم: {toPersianDigits(data.approvalsPending)} ←
          </div>
        </button>
      </div>

      {/* Dedicated Support Expiry vs Cloud Subscription Policy Banner */}
      <div className="rounded-xl border border-slate-200 bg-slate-50/90 px-4 py-3 text-xs leading-6 text-slate-700 flex items-start gap-2.5">
        {data.licensesExpired > 0 || data.licensesExpiringSoon > 0 ? (
          <AlertTriangle className="size-4 shrink-0 text-amber-600 mt-1" />
        ) : (
          <CheckCircle2 className="size-4 shrink-0 text-emerald-700 mt-1" />
        )}
        <div>
          <strong className="text-slate-900">تفکیک سیاست مجوز Dedicated و Cloud: </strong>
          شمارنده‌های انقضای بالا صرفاً مربوط به مجوزهای اشتراکی مدت‌دار (<code dir="ltr">Term / Cloud</code>) هستند. در استقرارهای{' '}
          <strong>اختصاصی و مالکیت دائم (Dedicated / Perpetual)</strong>، پایان دوره پشتیبانی هرگز عملیات روزانه مشتری را قفل نمی‌کند و صرفاً هشدار تمدید قرارداد پشتیبانی و دریافت ارتقا محسوب می‌شود.
        </div>
      </div>

      {/* Pure-SVG RTL Charts with Interactive Tooltips & Legends */}
      <div className="grid gap-4 lg:grid-cols-2">
        <Card>
          <CardHeader>
            <CardTitle className="text-base">توزیع وضعیت مجوزهای تجاری</CardTitle>
            <CardDescription>
              تفکیک مجوزهای صادرشده معتبر، در آستانه انقضا، منقضی و پیش‌نویس
            </CardDescription>
          </CardHeader>
          <CardContent>
            {totalLicenseItems === 0 ? (
              <p className="py-6 text-center text-sm text-slate-500">
                هنوز هیچ مجوزی در پایگاه داده ثبت نشده است.
              </p>
            ) : (
              <div className="flex flex-wrap items-center justify-around gap-6">
                <div className="relative flex items-center justify-center">
                  <svg
                    width="144"
                    height="144"
                    viewBox="0 0 144 144"
                    role="img"
                    aria-label="نمودار حلقه‌ای وضعیت مجوزها"
                  >
                    <circle cx="72" cy="72" r={radius} fill="none" stroke="#e2e8f0" strokeWidth="18" />
                    {licenseSlices.map(slice => {
                      if (slice.count <= 0) return null;
                      const fraction = slice.count / totalLicenseItems;
                      const dash = fraction * circumference;
                      const offset = -cumulativeFraction * circumference;
                      cumulativeFraction += fraction;
                      return (
                        <circle
                          key={slice.key}
                          cx="72"
                          cy="72"
                          r={radius}
                          fill="none"
                          stroke={slice.color}
                          strokeWidth="18"
                          strokeDasharray={`${dash} ${circumference - dash}`}
                          strokeDashoffset={offset}
                          transform="rotate(-90 72 72)"
                          className="cursor-pointer transition-opacity hover:opacity-80"
                          onMouseEnter={() =>
                            setActiveTooltip(`${slice.label}: ${toPersianDigits(slice.count)} مجوز`)
                          }
                          onMouseLeave={() => setActiveTooltip(null)}
                        >
                          <title>{`${slice.label}: ${toPersianDigits(slice.count)}`}</title>
                        </circle>
                      );
                    })}
                    <text
                      x="72"
                      y="69"
                      textAnchor="middle"
                      className="fill-slate-900 text-lg font-bold"
                    >
                      {toPersianDigits(totalLicenseItems)}
                    </text>
                    <text x="72" y="87" textAnchor="middle" className="fill-slate-500 text-[11px]">
                      کل مجوزها
                    </text>
                  </svg>
                </div>

                <ul className="space-y-2 text-xs min-w-52">
                  {licenseSlices.map(slice => (
                    <li
                      key={slice.key}
                      className="flex items-center justify-between gap-3 rounded-lg px-2 py-1 hover:bg-slate-50"
                      onMouseEnter={() =>
                        setActiveTooltip(`${slice.label}: ${toPersianDigits(slice.count)} مجوز`)
                      }
                      onMouseLeave={() => setActiveTooltip(null)}
                    >
                      <span className="flex items-center gap-2 text-slate-700">
                        <span
                          className="inline-block size-3 rounded-sm"
                          style={{ backgroundColor: slice.color }}
                          aria-hidden="true"
                        />
                        {slice.label}
                      </span>
                      <strong className="font-semibold text-slate-900">
                        {toPersianDigits(slice.count)}
                      </strong>
                    </li>
                  ))}
                </ul>
              </div>
            )}
            {activeTooltip ? (
              <div role="status" className="mt-3 rounded-lg bg-slate-900 px-3 py-1.5 text-center text-xs text-white">
                {activeTooltip}
              </div>
            ) : null}
          </CardContent>
        </Card>

        <Card>
          <CardHeader>
            <CardTitle className="text-base">خط لوله راه‌اندازی، اصلاحیه و مالی</CardTitle>
            <CardDescription>
              مقایسه زنده وضعیت بسته‌های Provisioning، اصلاحیه‌ها و تصمیم‌های منتظر اقدام
            </CardDescription>
          </CardHeader>
          <CardContent className="space-y-3">
            {pipelineBars.map(bar => {
              const widthPercent = Math.max(bar.count > 0 ? 6 : 0, Math.round((bar.count / maxPipelineCount) * 100));
              return (
                <button
                  key={bar.key}
                  type="button"
                  {...navigationProps(bar.target)}
                  onClick={() => onNavigate(bar.target)}
                  className="w-full text-right group focus:outline-none"
                >
                  <div className="flex items-center justify-between text-xs mb-1">
                    <span className="text-slate-700 group-hover:text-slate-950">{bar.label}</span>
                    <strong className="text-slate-900">{toPersianDigits(bar.count)}</strong>
                  </div>
                  <svg
                    width="100%"
                    height="10"
                    viewBox="0 0 200 10"
                    preserveAspectRatio="none"
                    aria-hidden="true"
                    className="rounded-full bg-slate-100 overflow-hidden"
                  >
                    <rect
                      x={200 - widthPercent * 2}
                      y="0"
                      width={widthPercent * 2}
                      height="10"
                      rx="5"
                      fill={bar.color}
                    />
                  </svg>
                </button>
              );
            })}
            <div className="pt-1 flex items-center justify-between text-[11px] text-slate-500">
              <span className="inline-flex items-center gap-1">
                <Rocket className="size-3.5" /> کلیک روی هر ردیف بخش مرتبط را باز می‌کند
              </span>
              <span className="inline-flex items-center gap-1">
                <ShieldCheck className="size-3.5" /> بدون هیچ داده نمونه یا ساختگی
              </span>
            </div>
          </CardContent>
        </Card>
      </div>
    </div>
  );
}

export default VendorLiveMetricsPanel;
