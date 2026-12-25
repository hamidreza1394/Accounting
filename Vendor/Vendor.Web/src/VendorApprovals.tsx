import { useCallback, useEffect, useRef, useState } from 'react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';

type Approval = {
  id: string;
  resourceType: 'customer' | 'installation' | 'salesOrderPayment' | 'licenseAmendment' | 'license' | 'provisioning';
  resourceId: string;
  customerName?: string | null;
  targetStatus: 'Active' | 'Suspended' | 'Verified' | 'Rejected' | 'Issued' | 'Revoked' | string;
  requestedByUserId: string;
  requestedAtUtc: string;
  rowVersion: string;
  requestedMaxCompanies?: number | null;
  requestedSupportUntilUtc?: string | null;
  requestedUpdatesUntilUtc?: string | null;
  baseSequence?: number | null;
  reason?: string | null;
  requestedEntitlementsJson?: string | null;
};
type AmendmentTerm = { code: string; accessUntilUtc?: string | null; supportUntilUtc?: string | null; updatesUntilUtc?: string | null };
type AmendmentFeature = {
  code: string; type?: string | null; enabled?: boolean | null;
  maxCount?: number | null; enumValue?: string | null;
};
type AmendmentSubject = { subjectReference: string; subjectKind: string; descriptor?: string | null; modules?: string[] | null; moduleTerms?: AmendmentTerm[] | null; features?: AmendmentFeature[] | null };
type AmendmentCompany = { companyReference?: string | null; subjectReference?: string | null; descriptor?: string | null; modules?: string[] | null; maxUsers?: number | null; features?: AmendmentFeature[] | null };
type AmendmentSnapshot = { deploymentModel?: string; maxCompanies?: number; validUntilUtc?: string | null; draft?: { subjects?: AmendmentSubject[] | null; companies?: AmendmentCompany[] | null } };
type ApprovalPage = {
  items: Approval[];
  page: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
};

const resourceLabels: Record<Approval['resourceType'], string> = {
  customer: 'مشتری',
  installation: 'نصب',
  salesOrderPayment: 'پرداخت سفارش',
  licenseAmendment: 'Amendment لایسنس',
  license: 'لایسنس',
  provisioning: 'درخواست راه‌اندازی (Provisioning)',
};
function targetLabel(item: Approval): string {
  if (item.resourceType === 'license' && item.targetStatus === 'Issued') return 'صدور لایسنس';
  if (item.resourceType === 'license' && item.targetStatus === 'Revoked') return 'ابطال لایسنس';
  if (item.resourceType === 'customer' && item.targetStatus === 'Suspended') return 'غیرفعال‌کردن';
  if (item.resourceType === 'customer' && item.targetStatus === 'Active') return 'فعال‌کردن مجدد';
  return targetStatusLabels[item.targetStatus] ?? item.targetStatus;
}

/** Decisions on license issuance/amendments additionally require vendor.licenses.issue server-side. */
function needsIssuePermission(item: Approval): boolean {
  return item.resourceType === 'licenseAmendment' || item.resourceType === 'license';
}

const targetStatusLabels: Record<string, string> = {
  Active: 'فعال‌سازی',
  Suspended: 'تعلیق',
  Verified: 'تأیید پرداخت',
  Rejected: 'رد پرداخت',
  Issued: 'صدور Amendment',
};

function message(status: number, code = '') {
  if (status === 401) return 'نشست شما منقضی شده است؛ دوباره وارد شوید.';
  if (status === 403) return 'مجوز بررسی درخواست را ندارید یا درخواست خودتان قابل تصمیم‌گیری نیست.';
  if (code === 'setup_selection_changed') return 'راه‌اندازی بازِ این مشتری نصبی غیر از نصب این لایسنس را انتخاب کرده است؛ چیزی صادر نشد. در «راه‌اندازی مشتری» نصب انتخابی را با نصب لایسنس یکی کنید یا آن راه‌اندازی را لغو کنید و دوباره تأیید بزنید؛ در غیر این صورت همین درخواست را رد کنید.';
  if (code === 'approval_resource_stale') return 'رکورد اصلی تغییر کرده است؛ درخواست منقضی شد.';
  if (code === 'stale_approval_version' || code === 'stale_approval_or_resource_version') return 'درخواست هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی کنید.';
  if (code === 'approval_already_decided') return 'این درخواست قبلاً بررسی شده است.';
  if (code === 'customer_enforcement_not_ready') return 'صدور v3 تا تأیید آماده‌بودن Enforcement مشتری مسدود است.';
  if (code === 'amendment_base_sequence_stale') return 'Envelope مبنا تغییر کرده است؛ پیش‌نمایش را تازه‌سازی کنید.';
  if (code === 'amendment_base_payload_mismatch') return 'HashPayload مبنا معتبر نیست؛ درخواست را دوباره آماده کنید.';
  if (code === 'license_issuance_unavailable' || code === 'provisioning_signing_unavailable' || code === 'license_amendment_issuance_unavailable' ||
      code === 'signing_provider_unavailable' || code === 'signing_provider_failed' || code === 'signing_failed' || code === 'signing_result_invalid') {
    return 'امضای دیجیتال لایسنس انجام نشد؛ زیرساخت امضا (Signing Provider) آماده نیست. درخواست همچنان در انتظار تأیید است و پس از آماده‌شدن امضا می‌توانید دوباره تأیید کنید. وضعیت را در «عملیات امنیتی ← آمادگی سامانه» ببینید.';
  }
  if (code === 'license_sequence_already_issued') return 'برای این نصب قبلاً لایسنسی با همین شماره‌ی توالی صادر شده است؛ فهرست را تازه‌سازی کنید.';
  if (code === 'license_installation_mismatch') return 'نصب مشتری با درخواست مطابقت ندارد؛ لایسنس صادر نشد.';
  if (code === 'license_payload_invalid') return 'محتوای لایسنس معتبر نیست؛ درخواست را بازبینی کنید.';
  return 'عملیات انجام نشد؛ وضعیت درخواست را تازه‌سازی کنید.';
}

function record(value: unknown): value is Record<string, unknown> {
  return value !== null && typeof value === 'object' && !Array.isArray(value);
}
function nullableDate(value: unknown): boolean {
  return value == null || (typeof value === 'string' && !Number.isNaN(Date.parse(value)));
}
function validDescriptor(value: unknown): value is string | null | undefined {
  return value == null || (typeof value === 'string' && value.trim().length > 0 && value.trim().length <= 200 &&
    !/[\u0000-\u001F\u007F-\u009F\u202A-\u202E\u2066-\u2069\u200B\u200E\u200F]/.test(value));
}
function stringArray(value: unknown): value is string[] {
  return Array.isArray(value) && value.every(item => typeof item === 'string' && item.trim().length > 0) &&
    new Set(value).size === value.length;
}
function validFeature(value: unknown): value is AmendmentFeature {
  if (!record(value) || typeof value.code !== 'string' || !value.code.trim()) return false;
  if (value.type === 'enabled') return typeof value.enabled === 'boolean' && value.maxCount == null && value.enumValue == null;
  if (value.type === 'max_count') return Number.isSafeInteger(value.maxCount) && (value.maxCount as number) >= 0 && value.enabled == null && value.enumValue == null;
  if (value.type === 'enum') return typeof value.enumValue === 'string' && /^[A-Za-z0-9_.:-]{1,64}$/.test(value.enumValue) && value.enabled == null && value.maxCount == null;
  return false;
}
function validSnapshot(value: unknown): value is AmendmentSnapshot {
  if (!record(value) || !['dedicated', 'cloud'].includes(String(value.deploymentModel)) ||
      !Number.isSafeInteger(value.maxCompanies) || (value.maxCompanies as number) < 1 ||
      !nullableDate(value.validUntilUtc) || !record(value.draft) ||
      !Array.isArray(value.draft.subjects) || value.draft.subjects.length === 0 ||
      !Array.isArray(value.draft.companies)) return false;
  const subjects = value.draft.subjects;
  const companies = value.draft.companies;
  const subjectModules = new Map<string, string[]>();
  for (const subject of subjects) {
    if (!record(subject) || typeof subject.subjectReference !== 'string' || !subject.subjectReference.trim() ||
        !['legal', 'individual'].includes(String(subject.subjectKind)) || !validDescriptor(subject.descriptor) ||
        !stringArray(subject.modules) || !Array.isArray(subject.moduleTerms) || subjectModules.has(subject.subjectReference)) return false;
    const modules = subject.modules;
    const moduleTerms = subject.moduleTerms;
    if (!moduleTerms.every(term => record(term) && typeof term.code === 'string' && term.code.trim() &&
          modules.includes(term.code) && nullableDate(term.accessUntilUtc) &&
          nullableDate(term.supportUntilUtc) && nullableDate(term.updatesUntilUtc)) ||
        new Set(moduleTerms.map(term => record(term) ? term.code : '')).size !== moduleTerms.length ||
        !modules.every(code => moduleTerms.some(term => record(term) && term.code === code)) ||
        !Array.isArray(subject.features) || !subject.features.every(validFeature)) return false;
    subjectModules.set(subject.subjectReference, subject.modules);
  }
  const companyReferences = new Set<string>();
  for (const company of companies) {
    if (!record(company) || typeof company.companyReference !== 'string' || !company.companyReference.trim() ||
        typeof company.subjectReference !== 'string' || !subjectModules.has(company.subjectReference) ||
        !validDescriptor(company.descriptor) || !stringArray(company.modules) || companyReferences.has(company.companyReference)) return false;
    const modules = company.modules;
    if (!modules.every(code => subjectModules.get(company.subjectReference as string)?.includes(code)) ||
        !Number.isSafeInteger(company.maxUsers) || (company.maxUsers as number) < 1 ||
        !Array.isArray(company.features) || !company.features.every(validFeature)) return false;
    companyReferences.add(company.companyReference);
  }
  return subjects.filter(subject => record(subject) && subject.subjectKind === 'legal')
    .every(subject => companies.filter(company => record(company) && company.subjectReference === subject.subjectReference).length === 1);
}

function readSnapshot(json: string | null | undefined): { snapshot: AmendmentSnapshot | null; invalid: boolean } {
  if (!json) return { snapshot: null, invalid: false };
  try {
    const parsed: unknown = JSON.parse(json);
    return validSnapshot(parsed) ? { snapshot: parsed, invalid: false } : { snapshot: null, invalid: true };
  } catch { return { snapshot: null, invalid: true }; }
}

function featureLabel(feature: AmendmentFeature): string {
  const values = [feature.code];
  if (feature.type === 'enabled') values.push(feature.enabled ? 'فعال' : 'غیرفعال');
  if (feature.type === 'max_count') values.push(`سقف=${feature.maxCount ?? '—'}`);
  if (feature.type === 'enum') values.push(`مقدار=${feature.enumValue ?? '—'}`);
  return values.join(' — ');
}

export function VendorApprovals({ permissions }: { permissions: string[] }) {
  const [items, setItems] = useState<Approval[]>([]);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);
  const [totalPages, setTotalPages] = useState(0);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState<string | null>(null);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [preview, setPreview] = useState<Approval | null>(null);
  const deciding = useRef(false);
  const [confirming, setConfirming] = useState<{ item: Approval; decision: 'Approved' | 'Rejected' } | null>(null);
  const canRead = permissions.includes('vendor.approvals.read');
  const canReview = permissions.includes('vendor.approvals.review');
  // Amendment decisions additionally require the issuance permission server-side; the UI only
  // mirrors that gate so an authorized reviewer without vendor.licenses.issue sees why the
  // controls are disabled instead of a 404.
  const canIssueLicense = permissions.includes('vendor.licenses.issue');
  const previewInvalid = preview ? readSnapshot(preview.requestedEntitlementsJson).invalid : false;

  const load = useCallback(async () => {
    if (!canRead) { setError('مجوز مشاهده درخواست‌ها را ندارید.'); setLoading(false); return; }
    setLoading(true);
    setError('');
    try {
      const response = await fetch(`/api/vendor/approvals/?status=Pending&page=${page}&pageSize=${pageSize}`, {
        credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
      });
      if (!response.ok) throw new Error(message(response.status));
      const result = await response.json() as ApprovalPage;
      if (!Array.isArray(result.items) || typeof result.totalPages !== 'number') throw new Error('پاسخ فهرست درخواست‌ها معتبر نیست.');
      setItems(result.items);
      setTotalPages(result.totalPages);
      // Never keep a confirmation tied to an approval version that has left the pending queue
      // or changed concurrently. Preview must also disappear when its request is decided.
      setConfirming(null);
      setPreview(current => {
        if (!current) return null;
        const latest = result.items.find(item => item.resourceId === current.id);
        return latest ?? null;
      });
      if (result.items.length === 0 && page > 1 && page > result.totalPages) setPage(Math.max(1, result.totalPages));
    } catch (reason) {
      setItems([]);
      setError(reason instanceof Error ? reason.message : 'دریافت درخواست‌ها ناموفق بود.');
    } finally { setLoading(false); }
  }, [canRead, page, pageSize]);

  useEffect(() => { void load(); }, [load]);

  function openPreview(item: Approval) {
    // The approvals list carries the immutable snapshot; opening a preview must not require the
    // unrelated vendor.licenses.read permission on the amendment detail endpoint.
    setError(''); setConfirming(null); setPreview(item);
  }

  async function decide(item: Approval, decision: 'Approved' | 'Rejected') {
    if (!canReview || deciding.current) return;
    deciding.current = true;
    setBusy(item.id); setError(''); setNotice('');
    try {
      const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
      if (!tokenResponse.ok) throw new Error(message(tokenResponse.status));
      const token = await tokenResponse.json() as { requestToken?: string };
      if (!token.requestToken) throw new Error('توکن امنیتی سرور دریافت نشد.');
      const response = await fetch(`/api/vendor/approvals/${item.id}/decision`, {
        method: 'POST', credentials: 'same-origin', cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token.requestToken },
        body: JSON.stringify({ decision, rowVersion: item.rowVersion, comment: null }),
      });
      if (!response.ok) {
        let code = '';
        try { code = ((await response.json()) as { error?: string }).error ?? ''; } catch { /* use status fallback */ }
        if (response.status === 409) await load();
        throw new Error(message(response.status, code));
      }
      setPreview(null); setConfirming(null);
      setNotice(decision === 'Approved' ? 'درخواست تأیید و تغییر وضعیت اعمال شد.' : 'درخواست رد شد.');
      await load();
    } catch (reason) { setError(reason instanceof Error ? reason.message : 'بررسی درخواست ناموفق بود.'); }
    finally { deciding.current = false; setBusy(null); }
  }

  return <section className="space-y-5" dir="rtl" aria-labelledby="vendor-approvals-title">
    <div className="flex flex-wrap items-center justify-between gap-3">
      <div><h1 id="vendor-approvals-title" className="text-xl font-semibold">درخواست‌های تأیید</h1>
        <p className="mt-1 text-sm text-muted-foreground">تغییر وضعیت مشتری یا نصب و تأیید/رد پرداخت‌های سفارش پس از ثبت درخواست و تأیید مدیر مجاز اعمال می‌شود.</p></div>
      <Button type="button" variant="outline" onClick={() => void load()} disabled={loading}>تازه‌سازی</Button>
    </div>
    {error && <p role="alert" className="rounded-md border border-destructive/40 p-3 text-sm">{error}</p>}
    {notice && <p role="status" className="rounded-md border border-border p-3 text-sm">{notice}</p>}
    {preview && <AmendmentPreview item={preview} busy={Boolean(busy)} canReview={canReview} canIssue={canIssueLicense}
      confirming={confirming} onDecide={decide} onCancel={() => setConfirming(null)} onClose={() => { setPreview(null); setConfirming(null); }} />}
    <Card><CardHeader><CardTitle>در انتظار بررسی</CardTitle>
      <CardDescription>مدیر مجاز می‌تواند درخواست ثبت‌شده را خودش تأیید یا رد کند.</CardDescription></CardHeader>
      <CardContent>
        {loading ? <p role="status" className="py-6 text-sm text-muted-foreground">در حال دریافت درخواست‌ها…</p>
          : items.length === 0 ? <p className="py-6 text-sm text-muted-foreground">درخواست در انتظاری وجود ندارد.</p>
          : <div className="overflow-x-auto"><table className="w-full min-w-[640px] text-sm">
            <thead><tr className="border-b text-right">
              <th scope="col" className="px-3 py-3 font-medium">مشتری</th><th scope="col" className="px-3 py-3 font-medium">منبع</th><th scope="col" className="px-3 py-3 font-medium">شناسه</th>
              <th scope="col" className="px-3 py-3 font-medium">وضعیت پیشنهادی</th><th scope="col" className="px-3 py-3 font-medium">درخواست‌کننده</th>
              <th scope="col" className="px-3 py-3 font-medium">زمان ثبت</th><th scope="col" className="px-3 py-3 font-medium">عملیات</th>
            </tr></thead><tbody>{items.map(item => <tr key={item.id} className="border-b last:border-0">
              <td className="px-3 py-3"><bdi>{item.customerName ?? '—'}</bdi></td><td className="px-3 py-3">{resourceLabels[item.resourceType] ?? item.resourceType}</td>
              <td className="px-3 py-3 font-mono text-xs" dir="ltr" title={item.resourceId}>{item.resourceId.slice(0, 8)}</td>
              <td className="px-3 py-3">{targetLabel(item)}</td>
              <td className="px-3 py-3 font-mono text-xs" dir="ltr" title={item.requestedByUserId}>{item.requestedByUserId.slice(0, 8)}</td>
              <td className="px-3 py-3" dir="ltr">{new Date(item.requestedAtUtc).toLocaleString('fa-IR')}</td>
              <td className="px-3 py-3"><div className="flex gap-2">
                {item.resourceType === 'licenseAmendment' ? <>
                  <Button type="button" size="sm" variant="outline" disabled={Boolean(busy)} onClick={() => openPreview(item)} aria-label={`پیش‌نمایش Amendment ${item.id}`}>پیش‌نمایش</Button>
                  {preview?.resourceId === item.resourceId && <>
                    <Button type="button" size="sm" disabled={!canReview || Boolean(busy) || !canIssueLicense || previewInvalid} onClick={() => setConfirming({ item, decision: 'Approved' })} aria-label={`تأیید درخواست ${item.id}`}>تأیید</Button>
                    <Button type="button" size="sm" variant="outline" disabled={!canReview || Boolean(busy) || !canIssueLicense} onClick={() => setConfirming({ item, decision: 'Rejected' })} aria-label={`رد درخواست ${item.id}`}>رد</Button>
                  </>}
                </> : <>
                  <Button type="button" size="sm" disabled={!canReview || Boolean(busy) || (needsIssuePermission(item) && !canIssueLicense)} onClick={() => void decide(item, 'Approved')} aria-label={`تأیید درخواست ${item.id}`}>تأیید</Button>
                  <Button type="button" size="sm" variant="outline" disabled={!canReview || Boolean(busy) || (needsIssuePermission(item) && !canIssueLicense)} onClick={() => void decide(item, 'Rejected')} aria-label={`رد درخواست ${item.id}`}>رد</Button>
                </>}
              </div></td>
            </tr>)}</tbody></table></div>}
        {totalPages > 1 && <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t pt-4">
          <label className="flex items-center gap-2 text-sm text-muted-foreground">تعداد در صفحه
            <select className="h-9 rounded-md border border-input bg-background px-2 text-foreground" value={pageSize} onChange={event => { setPageSize(Number(event.target.value)); setPage(1); }} disabled={loading || Boolean(busy)} aria-label="تعداد درخواست در صفحه">
              <option value={25}>۲۵</option><option value={50}>۵۰</option><option value={100}>۱۰۰</option>
            </select>
          </label>
          <div className="flex items-center gap-2">
            <span className="text-sm text-muted-foreground">صفحه {new Intl.NumberFormat('fa-IR').format(page)} از {new Intl.NumberFormat('fa-IR').format(totalPages)}</span>
            <Button type="button" variant="outline" size="sm" disabled={page <= 1 || loading || Boolean(busy)} onClick={() => setPage(current => Math.max(1, current - 1))}>قبلی</Button>
            <Button type="button" variant="outline" size="sm" disabled={page >= totalPages || loading || Boolean(busy)} onClick={() => setPage(current => Math.min(totalPages, current + 1))}>بعدی</Button>
          </div>
        </div>}
        {!canReview && canRead && <p className="mt-3 text-sm text-muted-foreground">مجوز بررسی درخواست‌ها برای حساب شما فعال نیست.</p>}
      </CardContent>
    </Card>
  </section>;
}


function AmendmentPreview({ item, busy, canReview, canIssue, confirming, onDecide, onCancel, onClose }: {
  item: Approval; busy: boolean; canReview: boolean; canIssue: boolean;
  confirming: { item: Approval; decision: 'Approved' | 'Rejected' } | null;
  onDecide: (item: Approval, decision: 'Approved' | 'Rejected') => Promise<void>;
  onCancel: () => void; onClose: () => void;
}) {
  const { snapshot, invalid } = readSnapshot(item.requestedEntitlementsJson);
  const subjects = snapshot?.draft?.subjects ?? [];
  const companies = snapshot?.draft?.companies ?? [];
  const deployment = snapshot?.deploymentModel === 'cloud' ? 'Cloud' : snapshot?.deploymentModel === 'dedicated' ? 'Dedicated' : 'نامشخص';
  return <Card dir="rtl"><CardHeader><CardTitle>پیش‌نمایش کامل Amendment</CardTitle>
    <CardDescription>این نمایش از Snapshot ثبت‌شده درخواست است؛ صدور نهایی با Envelope معتبر دوباره اعتبارسنجی می‌شود.</CardDescription></CardHeader>
    <CardContent className="space-y-4 text-sm">
      <dl className="grid gap-3 sm:grid-cols-2">
        <div><dt className="text-muted-foreground">BaseSequence</dt><dd className="font-mono" dir="ltr">{item.baseSequence ?? '—'}</dd></div>
        <div><dt className="text-muted-foreground">مدل استقرار</dt><dd>{deployment}</dd></div>
        <div><dt className="text-muted-foreground">MaxCompanies</dt><dd>{snapshot?.maxCompanies ?? item.requestedMaxCompanies ?? '—'}</dd></div>
        <div><dt className="text-muted-foreground">پایان قرارداد</dt><dd dir="ltr">{snapshot?.validUntilUtc ?? '—'}</dd></div>
        <div><dt className="text-muted-foreground">پشتیبانی درخواستی</dt><dd dir="ltr">{item.requestedSupportUntilUtc ?? '—'}</dd></div>
        <div><dt className="text-muted-foreground">Updates درخواستی</dt><dd dir="ltr">{item.requestedUpdatesUntilUtc ?? '—'}</dd></div>
        <div className="sm:col-span-2"><dt className="text-muted-foreground">دلیل تغییر</dt><dd>{item.reason || 'ثبت نشده'}</dd></div>
      </dl>
      {!snapshot && !invalid && <p className="text-muted-foreground">
        Snapshot این درخواست در دسترس نیست.
      </p>}
      {invalid ? <p role="alert" className="text-destructive">Snapshot ثبت‌شده معتبر نیست؛ این درخواست قابل صدور نیست.</p> : <>
        <div><h3 className="font-medium">Subjectها و ماژول‌های خریداری‌شده</h3>
          {subjects.length === 0 ? <p>Subjectی ثبت نشده است.</p> : <ul className="mt-2 space-y-3">
            {subjects.map(subject => <li key={subject.subjectReference} className="rounded-md border p-3">
              <p>{subject.subjectKind === 'legal' ? 'حقوقی' : 'حقیقی'} — {subject.descriptor || subject.subjectReference} <span className="font-mono text-xs" dir="ltr">{subject.subjectReference}</span></p>
              <p>ماژول‌ها: {subject.modules?.join('، ') || 'بدون ماژول'}</p>
              <p>قابلیت‌ها: {subject.features?.map(featureLabel).join('، ') || 'بدون قابلیت'}</p>
              <ul className="mt-2 space-y-1 text-xs text-muted-foreground">
                {(subject.moduleTerms ?? []).map(term => <li key={term.code} dir="ltr">{term.code}: access={term.accessUntilUtc ?? '—'}; support={term.supportUntilUtc ?? '—'}; updates={term.updatesUntilUtc ?? '—'}</li>)}
              </ul>
            </li>)}
          </ul>}
        </div>
        <div><h3 className="font-medium">تخصیص Companyها</h3>
          {companies.length === 0 ? <p>Companyای تخصیص نیافته است.</p> : <ul className="mt-2 space-y-2">
            {companies.map((company, index) => <li key={company.companyReference ?? `new-${index}`} className="rounded-md border p-3">
              <p>{company.descriptor || `Company ${index + 1}`} — مالک: <span className="font-mono text-xs" dir="ltr">{company.subjectReference}</span></p>
              <p>ماژول‌ها: {company.modules?.join('، ') || 'بدون ماژول'}; MaxUsers: {company.maxUsers ?? '—'}</p>
              <p>قابلیت‌های تخصیص: {company.features?.map(featureLabel).join('، ') || 'بدون قابلیت'}</p>
            </li>)}
          </ul>}
        </div>
      </>}
      {snapshot && <p className="rounded-md border border-destructive/40 p-3 text-destructive">صدور واقعی v3 تا آماده‌سازی Customer Runtime با customer_enforcement_not_ready مسدود است.</p>}
      {confirming?.item.id === item.id ? <div role="alertdialog" aria-label="تأیید تصمیم Amendment" className="space-y-3 rounded-md border p-3">
        <p>قرار است این Amendment «{confirming.decision === 'Approved' ? 'تأیید و صدور' : 'رد'}» شود. ادامه می‌دهید؟</p>
        <div className="flex gap-2"><Button type="button" disabled={busy || !canReview || !canIssue} onClick={onCancel}>انصراف</Button>
          <Button type="button" disabled={busy || !canReview || !canIssue || (invalid && confirming.decision === 'Approved')} onClick={() => { if (confirming) void onDecide(confirming.item, confirming.decision); }}>{busy ? 'در حال ارسال…' : 'تأیید نهایی'}</Button></div>
      </div> : null}
      <Button type="button" variant="outline" onClick={onClose}>بستن پیش‌نمایش</Button>
    </CardContent></Card>;
}
