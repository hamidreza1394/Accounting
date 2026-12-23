import { useEffect, useState } from 'react';
import { AlertTriangle, CheckCircle2, CircleDashed, Info, LoaderCircle, RefreshCw, XCircle } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { formatDateOnly } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { PROFILE_FIELD_LABELS } from '@/lib/customerProfile';
import {
  PROFILE_COMPLETENESS_LABELS, SOFTWARE_STATUS_LABELS, SUMMARY_WARNING_LABELS, SUPPORT_STATUS_LABELS, labelOf,
  type CustomerSummaryResponse,
} from '@/lib/customerSetup';
import { commonStatusMessage, correlationIdOf, getJson, VendorApiError } from '@/lib/vendorApi';
import { CorrelationReference } from '@/components/ui/CorrelationReference';

type Tone = 'success' | 'warning' | 'danger' | 'info';

const SOFTWARE_TONES: Record<string, Tone> = {
  Ready: 'info', InProgress: 'warning', AwaitingActivation: 'warning', Active: 'success', Failed: 'danger',
};
const COMPLETENESS_TONES: Record<string, Tone> = { Basic: 'info', Incomplete: 'warning', Complete: 'success' };

function ToneIcon({ tone }: { tone: Tone }) {
  const props = { size: 14, 'aria-hidden': true } as const;
  if (tone === 'success') return <CheckCircle2 {...props} />;
  if (tone === 'danger') return <XCircle {...props} />;
  if (tone === 'warning') return <CircleDashed {...props} />;
  return <Info {...props} />;
}

/** Status badge: icon + text, never colour alone. */
export function StatusBadge({ label, value, tone }: { label: string; value: string; tone: Tone }) {
  return <span className={`vw-badge vw-badge-${tone}`} data-badge={label}>
    <ToneIcon tone={tone} />
    <span className="font-medium text-muted-foreground">{label}:</span>
    <span>{value}</span>
  </span>;
}

function summaryError(status: number): string {
  if (status === 404) return 'مشتری موردنظر یافت نشد.';
  return commonStatusMessage(status) ?? 'دریافت خلاصهٔ مشتری ناموفق بود.';
}

type Props = {
  customerId: string;
  canManage: boolean;
  onContinueSetup: (setupId: string) => void;
  onStartSetup: () => void;
};

/**
 * Customer summary card (GET /api/vendor/customers/{id}/summary). The software status and the profile
 * completeness are two independent server-computed statuses and are shown as two separate badges.
 */
export function CustomerSummary({ customerId, canManage, onContinueSetup, onStartSetup }: Props) {
  const [summary, setSummary] = useState<CustomerSummaryResponse | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [correlationId, setCorrelationId] = useState<string | null>(null);
  const [reload, setReload] = useState(0);

  useEffect(() => {
    let active = true;
    setLoading(true);
    setError('');
    setCorrelationId(null);
    getJson<CustomerSummaryResponse>(`/api/vendor/customers/${encodeURIComponent(customerId)}/summary`, summaryError)
      .then(next => { if (active) setSummary(next); })
      .catch(reason => {
        if (!active) return;
        setSummary(null);
        setError(reason instanceof Error ? reason.message : 'دریافت خلاصهٔ مشتری ناموفق بود.');
        setCorrelationId(reason instanceof VendorApiError ? correlationIdOf(reason.body) : null);
      })
      .finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [customerId, reload]);

  if (loading) return <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground"><LoaderCircle size={18} className="animate-spin" /> در حال دریافت خلاصهٔ مشتری…</p>;
  if (error || !summary) return <div role="alert" className="space-y-2 text-sm text-destructive">
    <p>{error || 'خلاصهٔ مشتری در دسترس نیست.'}{correlationId && <CorrelationReference correlationId={correlationId} />}</p>
    <Button type="button" variant="outline" onClick={() => setReload(value => value + 1)}>تلاش دوباره</Button>
  </div>;

  const software = typeof summary.softwareStatus === 'string' ? summary.softwareStatus : '';
  const completeness = typeof summary.profileCompleteness === 'string' ? summary.profileCompleteness : '';
  const missing = Array.isArray(summary.missingProfileFields) ? summary.missingProfileFields : [];
  const warnings = Array.isArray(summary.warnings) ? summary.warnings : [];
  const counts: [string, number | undefined][] = [
    ['قراردادها', summary.contractCount],
    ['لایسنس‌ها', summary.licenseCount],
    ['نصب‌ها', summary.installationCount],
    ['درخواست‌های فعال‌سازی', summary.activationRequestCount ?? summary.provisioningRequestCount],
  ];

  return <Card>
    <CardHeader className="border-b">
      <CardTitle>خلاصهٔ مشتری</CardTitle>
      <CardDescription>همهٔ وضعیت‌ها در سرور و از سوابق واقعی محاسبه می‌شوند.</CardDescription>
    </CardHeader>
    <CardContent className="space-y-4 pt-4">
      <div className="flex flex-wrap gap-2">
        <StatusBadge label="وضعیت راه‌اندازی نرم‌افزار" value={labelOf(SOFTWARE_STATUS_LABELS, software)} tone={SOFTWARE_TONES[software] ?? 'info'} />
        <StatusBadge label="وضعیت تکمیل پرونده" value={labelOf(PROFILE_COMPLETENESS_LABELS, completeness)} tone={COMPLETENESS_TONES[completeness] ?? 'info'} />
      </div>
      <dl className="grid gap-3 text-sm sm:grid-cols-2 lg:grid-cols-3">
        {counts.filter(([, value]) => typeof value === 'number').map(([label, value]) => <div key={label}>
          <dt className="text-muted-foreground">{label}</dt><dd className="font-semibold tabular-nums">{toPersianDigits(value!)}</dd>
        </div>)}
        <div><dt className="text-muted-foreground">نزدیک‌ترین پایان اعتبار لایسنس</dt><dd>{summary.nearestLicenseExpiryUtc ? formatDateOnly(summary.nearestLicenseExpiryUtc) : '—'}</dd></div>
        <div><dt className="text-muted-foreground">وضعیت پشتیبانی</dt><dd>{labelOf(SUPPORT_STATUS_LABELS, summary.supportStatus)}</dd></div>
      </dl>
      {missing.length > 0 && <div>
        <h3 className="text-sm font-semibold">اطلاعات تکمیلی ثبت‌نشده</h3>
        <ul className="mt-2 flex flex-wrap gap-2" aria-label="فیلدهای تکمیل‌نشدهٔ پرونده">
          {missing.map(field => <li key={field} className="rounded-md border border-dashed border-border px-2 py-1 text-xs">
            {PROFILE_FIELD_LABELS[field as keyof typeof PROFILE_FIELD_LABELS] ?? 'فیلد دیگر'}
          </li>)}
        </ul>
      </div>}
      {warnings.length > 0 && <ul className="grid gap-2" aria-label="هشدارهای مشتری">
        {warnings.map(code => <li key={code} className="flex items-start gap-2 rounded-md border border-[#f0c987] bg-[#fff7e8] px-3 py-2 text-sm text-[#8a530b]">
          <AlertTriangle size={16} className="mt-0.5 shrink-0" aria-hidden="true" />
          <span>{SUMMARY_WARNING_LABELS[code] ?? 'هشدار دیگری برای این مشتری ثبت شده است.'}</span>
        </li>)}
      </ul>}
      <div className="flex flex-wrap gap-2">
        {summary.activeSetupId
          ? <Button type="button" onClick={() => onContinueSetup(summary.activeSetupId!)}>ادامه راه‌اندازی</Button>
          : canManage && software !== 'Active' && software !== 'AwaitingActivation' && <Button type="button" variant="outline" onClick={onStartSetup}>شروع راه‌اندازی</Button>}
        <Button type="button" variant="outline" onClick={() => setReload(value => value + 1)}><RefreshCw size={15} /> تازه‌سازی</Button>
      </div>
    </CardContent>
  </Card>;
}
