import { useEffect, useMemo, useRef, useState, type ChangeEvent, type FormEvent } from 'react';
import { useUnsavedChanges } from '@/lib/unsavedChanges';
import { AlertCircle, Building2, CalendarRange, Check, ClipboardCheck, LoaderCircle, Pencil, RefreshCw, ShieldCheck } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { FormField, InlineAlert, TextInput } from '@/components/ui/form-primitives';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { SelectField, type SelectOption } from '@/components/ui/SelectField';
import '@/components/provisioning/provisioning.css';
import { FormSection, ProvisioningSteps, type SectionStatus, type SectionSummary } from '@/components/provisioning/FormSection';
import { SubsystemPicker, type SubsystemPickerState } from '@/components/provisioning/SubsystemPicker';
import { computeFiscalPeriodEnd, defaultFiscalPeriodStart, fiscalPeriodLengthDays, suggestFiscalPeriodTitle } from '@/lib/fiscalPeriod';
import { toPersianDigits } from '@/lib/persian';
import { addDaysIso, formatDateTime, formatJalaliLong } from '@/lib/jalali';
import {
  PROVISIONING_FIELD_LABELS,
  orderedErrorFields,
  validateProvisioningDraft,
  type ProvisioningField,
  isProvisioningDraftDirty,
} from '@/lib/provisioningValidation';
import { isProvisioningPackage } from '@/lib/signedFiles';
import { reconcileSubsystemSelection, selectableSubsystemCodes, subsystemLabel, subsystemsRequestValue } from '@/lib/subsystemCatalog';

type Installation = {
  id: string;
  installationCode: string;
  name: string;
  status: string;
};
type EligibleLicense = {
  licenseId: string;
  licenseNumber: string;
  productCode: string;
  sequence: number;
  subsystems: string[];
};
type BlockedEligibleLicense = {
  licenseNumber: string;
  productCode: string;
  reason: 'company_reference_mapping_required';
};
type EligibleParent = {
  requestId: string;
  companyName: string;
  companyType: 'parent' | 'subsidiary';
  confirmedAtUtc?: string | null;
};
type ProvisioningRequest = {
  id: string;
  requestId: string;
  status: string;
  createdAtUtc: string;
  updatedAtUtc: string;
  confirmedAtUtc?: string | null;
  acknowledgementResult?: string | null;
  acknowledgedAtUtc?: string | null;
  failureCode?: string | null;
  payloadSha256: string;
  rowVersion: string;
  approvalStatus?: string | null;
  pendingApprovalId?: string | null;
  pendingApprovalRowVersion?: string | null;
};
type PageResponse<T> = { items: T[] };
type Props = {
  customerId: string;
  customerName: string;
  onCancel: () => void;
  onSaved: () => void;
  canRequestApproval?: boolean;
  canExportPackage?: boolean;
  /** Opens another Vendor section (installations or licenses) so the user can fix a missing prerequisite. */
  onNavigateSection?: (section: 'installations' | 'licenses') => void;
};
type ApiError = { error?: string; message?: string; errorCode?: string; userMessage?: string };
type CustomerProvisioningPackageFile = { formatVersion: number; keyId: string; algorithm: string; payloadJson: string; signatureBase64: string };

const MAX_ACKNOWLEDGEMENT_FILE_BYTES = 64 * 1024;

const acknowledgementErrorMessages: Record<string, string> = {
  provisioning_acknowledgement_envelope_invalid: 'ساختار فایل پاسخ مشتری معتبر نیست.',
  provisioning_acknowledgement_signature_invalid: 'امضای فایل پاسخ معتبر نیست؛ فایل دست‌کاری یا با کلید نامعتبر امضا شده است.',
  provisioning_acknowledgement_payload_invalid: 'محتوای فایل پاسخ مشتری معتبر نیست.',
  provisioning_acknowledgement_binding_mismatch: 'فایل پاسخ به این درخواست راه‌اندازی تعلق ندارد.',
  provisioning_acknowledgement_trusted_key_invalid: 'پیکربندی کلید مورد اعتماد پاسخ مشتری معتبر نیست.',
  provisioning_acknowledgement_conflict: 'برای این درخواست پاسخ دیگری قبلاً ثبت شده و قابل جایگزینی نیست.',
  provisioning_request_not_delivered: 'ابتدا بستهٔ امضاشده باید صادر و تحویل داده شود.',
};

function acknowledgementUploadError(status: number, code: string): string {
  if (status === 401) return 'کلید امضای فایل پاسخ در فهرست کلیدهای مورد اعتماد Vendor نیست.';
  if (status === 404) return 'درخواست راه‌اندازی یافت نشد.';
  if (status === 429) return 'تعداد تلاش‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  return acknowledgementErrorMessages[code] ?? 'ثبت فایل پاسخ مشتری ناموفق بود.';
}

function isAcknowledgementEnvelope(value: unknown): boolean {
  if (typeof value !== 'object' || value === null) return false;
  const envelope = value as Record<string, unknown>;
  return typeof envelope.formatVersion === 'number'
    && ['keyId', 'algorithm', 'acknowledgementJson', 'signatureBase64'].every(key => typeof envelope[key] === 'string');
}

function isBlockedEligibleLicense(value: unknown): value is BlockedEligibleLicense {
  if (typeof value !== 'object' || value === null) return false;
  const license = value as Record<string, unknown>;
  return typeof license.licenseNumber === 'string' && license.licenseNumber.length > 0
    && typeof license.productCode === 'string' && license.productCode.length > 0
    && license.reason === 'company_reference_mapping_required';
}

const acknowledgementResultLabels: Record<string, string> = {
  Applied: 'راه‌اندازی توسط مشتری اعمال شد',
  AlreadyApplied: 'راه‌اندازی قبلاً اعمال شده بود',
  Rejected: 'درخواست توسط مشتری رد شد',
};

const statusLabels: Record<string, string> = {
  AwaitingSigner: 'در انتظار پیکربندی امن امضا',
  PendingDelivery: 'آماده تحویل؛ هنوز تأیید مشتری ثبت نشده',
  Confirmed: 'تأییدشده توسط مصرف‌کننده مشتری',
  Failed: 'ناموفق؛ نیازمند بررسی و تلاش مجدد',
};

function publicError(status: number, code: string): string {
  if (status === 400 && code === 'invalid_antiforgery_token') return 'توکن امنیتی معتبر نیست؛ فرم را تازه‌سازی کنید.';
  if (status === 400 && code === 'invalid_provisioning_subsystems') return 'زیرسیستم‌های انتخابی معتبر نیستند یا گزینهٔ تکراری دارند.';
  if (status === 400 && code === 'payroll_provisioning_not_available') return 'حقوق و دستمزد (payroll) هنوز فعال‌سازی سمت مشتری ندارد و در بستهٔ Provisioning پذیرفته نمی‌شود.';
  if (status === 404 && code === 'provisioning_license_not_found') return 'لایسنس انتخاب‌شده به این مشتری یا نصب تعلق ندارد.';
  if (status === 409 && code === 'provisioning_license_inactive') return 'لایسنس یا نصب مقصد فعال نیست.';
  if (status === 409 && code === 'provisioning_license_outside_validity') return 'بازهٔ اعتبار لایسنس آغاز نشده یا پایان یافته است.';
  if (status === 409 && code === 'provisioning_license_envelope_missing') return 'برای این لایسنس نسخهٔ امضاشده‌ای وجود ندارد.';
  if (status === 409 && code === 'provisioning_license_sequence_stale') return 'نسخهٔ لایسنس تغییر کرده است؛ فهرست لایسنس‌ها را تازه‌سازی کنید.';
  if (status === 409 && code === 'provisioning_subsystem_not_entitled') return 'یکی از زیرسیستم‌های انتخابی در لایسنس امضاشده وجود ندارد.';
  if (status === 503 && code === 'provisioning_license_signing_key_untrusted') return 'کلید عمومی لایسنس در فهرست کلیدهای مورد اعتماد Vendor پیکربندی نشده است.';
  if (status === 400 && code === 'invalid_provisioning_configuration') return 'نام شرکت، نوع شرکت یا نام کاربری مدیر اولیه معتبر نیست.';
  if (status === 400 && code === 'invalid_provisioning_admin_email') return 'نشانی ایمیل مدیر اولیه را به‌درستی وارد کنید.';
  if (status === 400 && code === 'invalid_provisioning_fiscal_period') return 'عنوان و بازه دوره مالی را بررسی کنید؛ تاریخ پایان باید بعد از تاریخ شروع باشد.';
  if (status === 400 && code === 'invalid_provisioning_parent_company_reference') return 'برای شرکت تابعه باید یک شرکت مادر معتبر انتخاب کنید.';
  if (status === 409 && code === 'provisioning_parent_reference_invalid') return 'شرکت مادر انتخاب‌شده در همین مشتری و نصب، اعمال و تأیید نشده یا دیگر واجد شرایط نیست. فهرست را تازه‌سازی کنید.';
  if (status === 400 && code === 'invalid_provisioning_request_id') return 'شناسه درخواست معتبر نیست؛ دوباره تلاش کنید.';
  if (status === 401) return 'نشست شما پایان یافته است؛ دوباره وارد شوید.';
  if (status === 403) return 'حساب شما مجوز ثبت درخواست راه‌اندازی را ندارد.';
  if (status === 404) return 'مشتری یا نصب انتخاب‌شده پیدا نشد یا به این مشتری تعلق ندارد.';
  if (status === 409 && code === 'provisioning_request_id_conflict') return 'شناسه درخواست با تنظیمات دیگری استفاده شده است؛ یک درخواست تازه بسازید.';
  if (status === 429) return 'درخواست‌های زیادی ثبت شده است؛ کمی بعد دوباره تلاش کنید.';
  if (status >= 500) return 'خطای داخلی رخ داد. اطلاعات حساس نمایش داده نمی‌شود.';
  return 'ثبت درخواست ناموفق بود؛ وضعیت درخواست را بررسی و دوباره تلاش کنید.';
}

function newRequestId(): string {
  return globalThis.crypto.randomUUID();
}

/** Default fiscal period: the current Jalali year (no year is hardcoded). */
function initialFiscalPeriod() {
  const start = defaultFiscalPeriodStart();
  const end = computeFiscalPeriodEnd(start) ?? '';
  return { start, end, title: suggestFiscalPeriodTitle(start, end) };
}

const FIELD_ELEMENT_IDS: Record<ProvisioningField, string> = {
  installationId: 'provisioning-installation',
  licenseId: 'provisioning-license',
  subsystems: 'provisioning-subsystems-title',
  companyName: 'provisioning-company-name',
  companyType: 'provisioning-company-type',
  parentCompanyReference: 'provisioning-parent-company-reference',
  fiscalPeriodTitle: 'provisioning-fiscal-period-title',
  fiscalPeriodStartDate: 'provisioning-fiscal-period-start',
  fiscalPeriodEndDate: 'provisioning-fiscal-period-end',
  adminUserName: 'provisioning-admin-username',
  adminEmail: 'provisioning-admin-email',
};

const REVIEW_CONFIRM_DELAY_MS = 400;

type SectionId = 'destination' | 'company' | 'fiscal' | 'admin';
const SECTION_ORDER: readonly SectionId[] = ['destination', 'company', 'fiscal', 'admin'];
const SECTION_TITLES: Record<SectionId, string> = {
  destination: 'مقصد و مجوز',
  company: 'اطلاعات شرکت',
  fiscal: 'دوره مالی',
  admin: 'مدیر اولیه',
};
const SECTION_ELEMENT_IDS: Record<SectionId, string> = {
  destination: 'provisioning-section-destination',
  company: 'provisioning-section-company',
  fiscal: 'provisioning-section-fiscal',
  admin: 'provisioning-section-admin',
};
const SECTION_FIELDS: Record<SectionId, readonly ProvisioningField[]> = {
  destination: ['installationId', 'licenseId', 'subsystems'],
  company: ['companyName', 'companyType', 'parentCompanyReference'],
  fiscal: ['fiscalPeriodStartDate', 'fiscalPeriodEndDate', 'fiscalPeriodTitle'],
  admin: ['adminUserName', 'adminEmail'],
};
const COMPANY_TYPE_LABELS: Record<string, string> = { independent: 'مستقل', parent: 'مادر', subsidiary: 'تابعه' };
const COMPANY_TYPE_OPTIONS: readonly SelectOption[] = [
  { value: 'independent', label: 'مستقل', description: 'بدون رابطهٔ گروهی' },
  { value: 'parent', label: 'مادر', description: 'سرگروه شرکت‌های تابعه' },
  { value: 'subsidiary', label: 'تابعه', description: 'زیرمجموعهٔ یک شرکت مادر راه‌اندازی‌شده' },
];

export function ProvisioningForm({ customerId, customerName, onCancel, onSaved, canRequestApproval = false, canExportPackage = false, onNavigateSection }: Props) {
  const { hasInvalidDate, bind: dateValidity } = useDateFieldValidity();
  const [installations, setInstallations] = useState<Installation[]>([]);
  const [requests, setRequests] = useState<ProvisioningRequest[]>([]);
  const [eligibleLicenses, setEligibleLicenses] = useState<EligibleLicense[]>([]);
  const [blockedLicenses, setBlockedLicenses] = useState<BlockedEligibleLicense[]>([]);
  const [licenseLoading, setLicenseLoading] = useState(false);
  const [licenseError, setLicenseError] = useState('');
  const [licenseReloadKey, setLicenseReloadKey] = useState(0);
  const [loadError, setLoadError] = useState('');
  const [eligibleParents, setEligibleParents] = useState<EligibleParent[]>([]);
  const [parentsLoading, setParentsLoading] = useState(false);
  const [installationId, setInstallationId] = useState('');
  const [licenseId, setLicenseId] = useState('');
  // The company is named after the customer by default (a natural person gets one in their own name).
  // The name may still be loading, so the field follows it until the user types their own.
  const defaultCompanyName = customerName.slice(0, 200);
  const [editedCompanyName, setCompanyName] = useState<string | null>(null);
  const companyName = editedCompanyName ?? defaultCompanyName;
  const [companyType, setCompanyType] = useState('independent');
  const [initialFiscal] = useState(initialFiscalPeriod);
  const [fiscalPeriodTitle, setFiscalPeriodTitle] = useState(initialFiscal.title);
  const [fiscalPeriodStartDate, setFiscalPeriodStartDate] = useState(initialFiscal.start);
  const [fiscalPeriodEndDate, setFiscalPeriodEndDate] = useState(initialFiscal.end);
  // Once the user edits the title it is theirs; until then it follows the chosen dates.
  const [fiscalTitleEdited, setFiscalTitleEdited] = useState(false);
  const [parentCompanyReference, setParentCompanyReference] = useState('');
  const [adminUserName, setAdminUserName] = useState('');
  const [adminEmail, setAdminEmail] = useState('');
  // The selection is sent as `null` (all entitlements) when it covers the whole signed license.
  const [subsystems, setSubsystems] = useState<string[]>([]);
  const subsystemLicenseRef = useRef<string | null>(null);
  const [submitAttempted, setSubmitAttempted] = useState(false);
  const [touched, setTouched] = useState<Partial<Record<ProvisioningField, boolean>>>({});
  // Two-step submit: a valid form is first shown for review, then sent on the second confirmation.
  const [reviewing, setReviewing] = useState(false);
  // The final button is enabled shortly after the review appears, so a double click on
  // «بررسی پیش از ثبت» (same position) cannot fall through to the send.
  const [confirmReady, setConfirmReady] = useState(false);
  const [requestId, setRequestId] = useState(newRequestId);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [approvalBusyId, setApprovalBusyId] = useState<string | null>(null);
  const [exportBusyId, setExportBusyId] = useState<string | null>(null);
  const [acknowledgementBusyId, setAcknowledgementBusyId] = useState<string | null>(null);
  const [refreshKey, setRefreshKey] = useState(0);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const selectedLicense = eligibleLicenses.find(item => item.licenseId === licenseId);

  useEffect(() => {
    let cancelled = false;
    async function load() {
      setLoading(true);
      setLoadError('');
      try {
        const [installationResponse, requestResponse] = await Promise.all([
          fetch(`/api/vendor/installations/?customerId=${encodeURIComponent(customerId)}&page=1&pageSize=100`, {
            credentials: 'same-origin', cache: 'no-store',
          }),
          fetch(`/api/vendor/provisioning-requests?customerId=${encodeURIComponent(customerId)}&page=1&pageSize=10`, {
            credentials: 'same-origin', cache: 'no-store',
          }),
        ]);
        if (!installationResponse.ok) throw new Error(publicError(installationResponse.status, ''));
        if (!requestResponse.ok) throw new Error(publicError(requestResponse.status, ''));
        const installationBody = await installationResponse.json() as PageResponse<Installation>;
        const requestBody = await requestResponse.json() as PageResponse<ProvisioningRequest>;
        if (cancelled) return;
        const nextInstallations = Array.isArray(installationBody.items) ? installationBody.items : [];
        const activeInstallations = nextInstallations.filter(item => item.status === 'Active');
        setInstallations(activeInstallations);
        setRequests(Array.isArray(requestBody.items) ? requestBody.items : []);
        setInstallationId(current => activeInstallations.some(item => item.id === current)
          ? current
          : activeInstallations[0]?.id ?? '');
      } catch (reason) {
        if (!cancelled) setLoadError(reason instanceof Error ? reason.message : 'دریافت اطلاعات ناموفق بود.');
      } finally {
        if (!cancelled) setLoading(false);
      }
    }
    void load();
    return () => { cancelled = true; };
  }, [customerId, refreshKey]);

  useEffect(() => {
    let cancelled = false;
    async function loadEligibleLicenses() {
      if (!installationId) {
        setEligibleLicenses([]);
        setBlockedLicenses([]);
        setLicenseId('');
        setLicenseError('');
        subsystemLicenseRef.current = null;
        setSubsystems([]);
        setLicenseLoading(false);
        return;
      }

      setBlockedLicenses([]);
      setLicenseError('');
      setLicenseLoading(true);
      try {
        const response = await fetch(
          `/api/vendor/provisioning-requests/eligible-licenses?customerId=${encodeURIComponent(customerId)}&installationId=${encodeURIComponent(installationId)}`,
          { credentials: 'same-origin', cache: 'no-store' },
        );
        if (!response.ok) throw new Error(publicError(response.status, ''));
        const body = await response.json() as PageResponse<EligibleLicense> & { blockedItems?: unknown };
        if (cancelled) return;
        const next = Array.isArray(body.items) ? body.items : [];
        const blocked = Array.isArray(body.blockedItems)
          ? body.blockedItems.filter(isBlockedEligibleLicense)
          : [];
        setEligibleLicenses(next);
        setBlockedLicenses(blocked);
        setLicenseId(current => next.some(item => item.licenseId === current)
          ? current
          : next[0]?.licenseId ?? '');
      } catch (reason) {
        if (!cancelled) {
          setEligibleLicenses([]);
          setBlockedLicenses([]);
          // Preserve the selected license identity and subsystem choice for a retry of the same license.
          setLicenseError(reason instanceof Error ? reason.message : 'دریافت لایسنس‌های معتبر ناموفق بود.');
        }
      } finally {
        if (!cancelled) setLicenseLoading(false);
      }
    }

    void loadEligibleLicenses();
    return () => { cancelled = true; };
  }, [customerId, installationId, refreshKey, licenseReloadKey]);

  useEffect(() => {
    let cancelled = false;
    async function loadEligibleParents() {
      if (companyType !== 'subsidiary' || !installationId) {
        setEligibleParents([]);
        setParentCompanyReference('');
        setParentsLoading(false);
        return;
      }

      setParentsLoading(true);
      try {
        const response = await fetch(
          `/api/vendor/provisioning-requests/eligible-parents?customerId=${encodeURIComponent(customerId)}&installationId=${encodeURIComponent(installationId)}`,
          { credentials: 'same-origin', cache: 'no-store' },
        );
        if (!response.ok) throw new Error(publicError(response.status, ''));
        const body = await response.json() as PageResponse<EligibleParent>;
        if (cancelled) return;
        const items = Array.isArray(body.items) ? body.items : [];
        setEligibleParents(items);
        setParentCompanyReference(current => items.some(item => item.requestId === current) ? current : '');
      } catch (reason) {
        if (!cancelled) {
          setEligibleParents([]);
          setParentCompanyReference('');
          setError(reason instanceof Error ? reason.message : 'دریافت شرکت‌های مادر واجد شرایط ناموفق بود.');
        }
      } finally {
        if (!cancelled) setParentsLoading(false);
      }
    }

    void loadEligibleParents();
    return () => { cancelled = true; };
  }, [customerId, installationId, companyType]);

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || approvalBusyId !== null || hasInvalidDate) return;
    setSubmitAttempted(true);
    setNotice('');
    if (licenseLoading || parentsLoading || licenseError) {
      setError('');
      setNotice(licenseError
        ? 'فهرست لایسنس‌ها در دسترس نیست؛ وضعیت را تازه‌سازی و دوباره بررسی کنید.'
        : 'فهرست لایسنس‌ها یا شرکت‌های مادر در حال به‌روزرسانی است؛ پس از پایان بارگذاری دوباره ثبت کنید.');
      return;
    }
    const firstInvalid = orderedErrorFields(validationErrors)[0];
    if (firstInvalid) {
      setError('');
      setReviewing(false);
      document.getElementById(FIELD_ELEMENT_IDS[firstInvalid])?.focus();
      return;
    }
    if (!reviewing) {
      setError('');
      setReviewing(true);
      // Move focus to the review once it has rendered.
      requestAnimationFrame(() => document.getElementById('provisioning-review-title')?.focus());
      return;
    }
    if (!confirmReady) return;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      const tokenResponse = await fetch('/api/auth/antiforgery', {
        credentials: 'same-origin', cache: 'no-store',
      });
      if (!tokenResponse.ok) throw new Error(publicError(tokenResponse.status, ''));
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');

      const response = await fetch('/api/vendor/provisioning-requests/', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': tokenBody.requestToken },
        body: JSON.stringify({
          requestId,
          customerId,
          installationId,
          licenseId,
          companyName: companyName.trim(),
          companyType,
          initialAdminUserName: adminUserName.trim(),
          initialAdminEmail: adminEmail.trim(),
          subsystems: subsystemsRequestValue(subsystems, selectedLicense?.subsystems ?? []),
          fiscalPeriodTitle: fiscalPeriodTitle.trim(),
          fiscalPeriodStartDate,
          fiscalPeriodEndDate,
          parentCompanyReference: companyType === 'subsidiary' ? parentCompanyReference.trim() : null,
        }),
      });
      if (!response.ok) {
        let code = '';
        try {
          const body = await response.json() as ApiError;
          code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        } catch {
          // Keep errors generic if the API does not return JSON.
        }
        throw new Error(publicError(response.status, code));
      }
      const saved = await response.json().catch(() => null) as ProvisioningRequest | null;

      setNotice('تنظیمات در سامانه مرکزی ذخیره شد. هنوز بسته‌ای امضا یا به مشتری تحویل نشده و ایجاد شرکت/مدیر مشتری تأیید نشده است.');
      setRequestId(newRequestId());
      setCompanyName(null);
      setAdminUserName('');
      setAdminEmail('');
      setCompanyType('independent');
      const nextFiscal = initialFiscalPeriod();
      setFiscalPeriodTitle(nextFiscal.title);
      setFiscalPeriodStartDate(nextFiscal.start);
      setFiscalPeriodEndDate(nextFiscal.end);
      setFiscalTitleEdited(false);
      setParentCompanyReference('');
      setSubmitAttempted(false);
      setTouched({});
      setReviewing(false);
      // The license stays selected, so offer all of its allowed subsystems again.
      setSubsystems(selectableSubsystemCodes(selectedLicense?.subsystems ?? []));
      setRefreshKey(current => current + 1);
      // Approval is automatic. Callers may close this form in onSaved, so it runs only after the
      // decision; on failure the form stays open with the message and the manual action.
      if (!canRequestApproval) onSaved();
      else if (saved?.id && saved.rowVersion) await requestApproval(saved);
      else throw new Error('درخواست ثبت شد، اما پاسخ سرور کامل نبود و تأیید خودکار انجام نشد. از فهرست درخواست‌های همین فرم آن را تأیید کنید.');
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'ثبت درخواست ناموفق بود.');
    } finally {
      setBusy(false);
    }
  }

  async function requestApproval(item: ProvisioningRequest) {
    if (!canRequestApproval || approvalBusyId) return;
    setApprovalBusyId(item.id);
    setError('');
    setNotice('');
    try {
      let approval: { id: string; rowVersion: string };
      if (item.approvalStatus === 'Pending' && item.pendingApprovalId && item.pendingApprovalRowVersion) {
        // Resume the request created by this same operator; never create a duplicate Pending row.
        approval = { id: item.pendingApprovalId, rowVersion: item.pendingApprovalRowVersion };
      } else {
        const tokenResponse = await fetch('/api/auth/antiforgery', {
          credentials: 'same-origin', cache: 'no-store',
        });
        if (!tokenResponse.ok) throw new Error(publicError(tokenResponse.status, ''));
        const tokenBody = await tokenResponse.json() as { requestToken?: string };
        if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');

        const response = await fetch(`/api/vendor/provisioning-requests/${encodeURIComponent(item.id)}/approval-request`, {
          method: 'POST',
          credentials: 'same-origin',
          cache: 'no-store',
          headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': tokenBody.requestToken },
          body: JSON.stringify({ rowVersion: item.rowVersion }),
        });
        if (!response.ok) {
          let code = '';
          try {
            const body = await response.json() as ApiError;
            code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
          } catch {
            // Do not expose raw server errors.
          }
          throw new Error(response.status === 409 && code === 'approval_already_pending'
            ? 'برای این درخواست قبلاً تصمیم‌گیری آغاز شده است؛ فهرست را تازه‌سازی و تصمیم موجود را ادامه دهید.'
            : publicError(response.status, code));
        }

        const created = await response.json() as { id?: string; rowVersion?: string };
        if (!created.id || !created.rowVersion) {
          throw new Error('درخواست ثبت شد، اما شناسهٔ تصمیم سرور دریافت نشد؛ فهرست را تازه‌سازی کنید.');
        }
        approval = { id: created.id, rowVersion: created.rowVersion };
      }

      const decisionTokenResponse = await fetch('/api/auth/antiforgery', {
        credentials: 'same-origin', cache: 'no-store',
      });
      if (!decisionTokenResponse.ok) throw new Error(publicError(decisionTokenResponse.status, ''));
      const decisionTokenBody = await decisionTokenResponse.json() as { requestToken?: string };
      if (!decisionTokenBody.requestToken) throw new Error('توکن امنیتی تصمیم در پاسخ سرور وجود ندارد.');

      const decisionResponse = await fetch(`/api/vendor/approvals/${encodeURIComponent(approval.id)}/decision`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': decisionTokenBody.requestToken },
        body: JSON.stringify({
          decision: 'Approved',
          rowVersion: approval.rowVersion,
          comment: 'تأیید درخواست راه‌اندازی توسط همان اپراتور مجاز',
        }),
      });
      if (!decisionResponse.ok) {
        let code = '';
        try {
          const body = await decisionResponse.json() as ApiError;
          code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        } catch {
          // Do not expose raw server errors.
        }
        throw new Error(publicError(decisionResponse.status, code));
      }

      setNotice('درخواست توسط همین کاربر مجاز تأیید شد؛ بستهٔ امضاشده در سرور آمادهٔ تحویل است.');
      setRefreshKey(current => current + 1);
      onSaved();
    } catch (reason) {
      // The request itself is stored; a lost answer may even hide a completed approval.
      const detail = reason instanceof Error && !(reason instanceof TypeError) ? reason.message : 'پاسخ سرور نرسید.';
      setError(`${detail} درخواست در سامانه ثبت است؛ دوباره ثبت نکنید. وضعیت آن را در فهرست همین فرم ببینید و اگر تأیید نشده، همان‌جا تأیید کنید.`);
      // Reload the authoritative server state. If the decision committed but its response was lost,
      // the row will no longer be Pending; otherwise the same operator gets a resume action.
      setRefreshKey(current => current + 1);
    } finally {
      setApprovalBusyId(null);
    }
  }

  async function exportPackage(item: ProvisioningRequest) {
    if (!canExportPackage || exportBusyId) return;
    setExportBusyId(item.id);
    setError('');
    setNotice('');
    try {
      const tokenResponse = await fetch('/api/auth/antiforgery', {
        credentials: 'same-origin', cache: 'no-store',
      });
      if (!tokenResponse.ok) throw new Error(publicError(tokenResponse.status, ''));
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');

      const response = await fetch(`/api/vendor/provisioning-requests/${encodeURIComponent(item.id)}/package/export`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': tokenBody.requestToken },
        body: JSON.stringify({}),
      });
      if (!response.ok) {
        let code = '';
        try {
          const body = await response.json() as ApiError;
          code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        } catch {
          // Keep the public error generic.
        }
        throw new Error(publicError(response.status, code));
      }

      const packageBody = await response.json().catch(() => null) as CustomerProvisioningPackageFile | null;
      if (!isProvisioningPackage(packageBody)) {
        throw new Error('فایل راه‌اندازی ناقص یا ناخوانا دریافت شد؛ دوباره دانلود کنید.');
      }
      const blob = new Blob([JSON.stringify(packageBody, null, 2)], { type: 'application/json' });
      const url = URL.createObjectURL(blob);
      const anchor = document.createElement('a');
      anchor.href = url;
      anchor.download = `faranou-provisioning-${item.requestId}.json`;
      anchor.style.display = 'none';
      document.body.appendChild(anchor);
      anchor.click();
      anchor.remove();
      window.setTimeout(() => URL.revokeObjectURL(url), 1000);
      setNotice('بستهٔ امضاشده صادر و برای انتقال آفلاین دانلود شد؛ تأیید مشتری هنوز ثبت نشده است.');
      setRefreshKey(current => current + 1);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'دریافت بسته ناموفق بود.');
    } finally {
      setExportBusyId(null);
    }
  }

  async function submitAcknowledgementFile(item: ProvisioningRequest, event: ChangeEvent<HTMLInputElement>) {
    const input = event.target;
    const file = input.files?.[0];
    if (!file || acknowledgementBusyId) return;
    setAcknowledgementBusyId(item.id);
    setError('');
    setNotice('');
    try {
      if (file.size > MAX_ACKNOWLEDGEMENT_FILE_BYTES) throw new Error('حجم فایل پاسخ مشتری بیش از حد مجاز است.');
      let envelope: unknown;
      try {
        envelope = JSON.parse(await file.text());
      } catch {
        throw new Error('فایل پاسخ مشتری JSON معتبر نیست.');
      }
      if (!isAcknowledgementEnvelope(envelope)) throw new Error('ساختار فایل پاسخ مشتری معتبر نیست.');

      // Machine-to-machine route: the signature, verified against the Vendor trust store, is the proof.
      const response = await fetch(`/api/vendor/provisioning-requests/${encodeURIComponent(item.requestId)}/acknowledgement`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(envelope),
      });
      if (!response.ok) {
        let code = '';
        try {
          const body = await response.json() as ApiError;
          code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        } catch {
          // Keep the public error generic.
        }
        throw new Error(acknowledgementUploadError(response.status, code));
      }
      const body = await response.json().catch(() => ({})) as { repeated?: boolean };
      setNotice(body.repeated
        ? 'این فایل پاسخ قبلاً ثبت شده بود؛ وضعیت تغییری نکرد.'
        : 'فایل پاسخ مشتری با کلید مورد اعتماد تأیید و ثبت شد.');
      setRefreshKey(current => current + 1);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'ثبت فایل پاسخ مشتری ناموفق بود.');
    } finally {
      input.value = '';
      setAcknowledgementBusyId(null);
    }
  }

  // A new license starts with all of its allowed subsystems selected; a reload of the same license
  // (refresh, unrelated edits) keeps the user's choice and only drops codes that disappeared.
  useEffect(() => {
    const license = eligibleLicenses.find(item => item.licenseId === licenseId);
    if (!license) {
      if (!licenseLoading && !licenseError) {
        subsystemLicenseRef.current = null;
        setSubsystems([]);
      }
      return;
    }
    if (subsystemLicenseRef.current !== license.licenseId) {
      subsystemLicenseRef.current = license.licenseId;
      setSubsystems(selectableSubsystemCodes(license.subsystems));
    } else {
      setSubsystems(current => reconcileSubsystemSelection(current, license.subsystems));
    }
  }, [licenseId, eligibleLicenses, licenseLoading, licenseError]);

  function changeFiscalStart(value: string) {
    setFiscalPeriodStartDate(value);
    const end = value ? computeFiscalPeriodEnd(value) ?? '' : '';
    setFiscalPeriodEndDate(end);
    if (!fiscalTitleEdited && value) setFiscalPeriodTitle(suggestFiscalPeriodTitle(value, end));
    setTouched(current => ({ ...current, fiscalPeriodStartDate: true, fiscalPeriodEndDate: true }));
  }

  function changeFiscalEnd(value: string) {
    setFiscalPeriodEndDate(value);
    if (!fiscalTitleEdited && fiscalPeriodStartDate && value) setFiscalPeriodTitle(suggestFiscalPeriodTitle(fiscalPeriodStartDate, value));
    setTouched(current => ({ ...current, fiscalPeriodEndDate: true }));
  }

  /** A license or parent chosen for another installation must never travel with the new one. */
  function changeInstallation(value: string) {
    if (value !== installationId) {
      setLicenseId('');
      setParentCompanyReference('');
      setLicenseError('');
      subsystemLicenseRef.current = null;
      setSubsystems([]);
    }
    setInstallationId(value);
    markTouched('installationId');
  }

  function markTouched(field: ProvisioningField) {
    setTouched(current => current[field] ? current : { ...current, [field]: true });
  }

  const validationErrors = validateProvisioningDraft({
    installationId,
    licenseId,
    companyName,
    companyType,
    parentCompanyReference,
    fiscalPeriodTitle,
    fiscalPeriodStartDate,
    fiscalPeriodEndDate,
    adminUserName,
    adminEmail,
    subsystems,
  });
  // Any edit after the review was shown invalidates it; the user reviews the new values again.
  const draftKey = JSON.stringify([installationId, licenseId, subsystems, companyName, companyType, parentCompanyReference,
    fiscalPeriodTitle, fiscalPeriodStartDate, fiscalPeriodEndDate, adminUserName, adminEmail]);
  useEffect(() => { setReviewing(false); }, [draftKey]);
  // Unsaved Changes Guard (PR-C): this form is unmounted by a section change, so its typed draft must
  // be registered before the host may navigate away. The rule lives in `isProvisioningDraftDirty`.
  const draftDirty = useMemo(() => isProvisioningDraftDirty({
    touched, companyName: companyName === defaultCompanyName ? '' : companyName, adminUserName, adminEmail, parentCompanyReference, companyType, fiscalTitleEdited,
  }), [touched, companyName, defaultCompanyName, adminUserName, adminEmail, parentCompanyReference, companyType, fiscalTitleEdited]);
  useUnsavedChanges(draftDirty, `provisioning-draft-${customerId}`);
  useEffect(() => {
    setConfirmReady(false);
    if (!reviewing) return;
    const timer = window.setTimeout(() => setConfirmReady(true), REVIEW_CONFIRM_DELAY_MS);
    return () => window.clearTimeout(timer);
  }, [reviewing]);

  const fiscalLength = fiscalPeriodStartDate && fiscalPeriodEndDate
    ? fiscalPeriodLengthDays(fiscalPeriodStartDate, fiscalPeriodEndDate)
    : undefined;
  const fieldError = (field: ProvisioningField) => (submitAttempted || touched[field]) ? validationErrors[field] : undefined;
  const missingFields = submitAttempted ? orderedErrorFields(validationErrors) : [];

  const subsystemState: SubsystemPickerState = licenseLoading || loading
    ? { kind: 'loading' }
    : licenseError
      ? { kind: 'error', message: licenseError, onRetry: () => setLicenseReloadKey(current => current + 1) }
      : !installationId
        ? { kind: 'noLicense', message: 'پس از انتخاب نصب و لایسنس، زیرسیستم‌های مجاز اینجا نمایش داده می‌شوند.' }
        : !selectedLicense
          ? { kind: 'noLicense', message: 'برای نمایش زیرسیستم‌های مجاز، یک لایسنس معتبر برای این نصب لازم است.' }
          : { kind: 'ready', licensedCodes: selectedLicense.subsystems };

  const sectionStatus = (id: SectionId): SectionStatus => {
    const fields = SECTION_FIELDS[id];
    if (fields.some(field => fieldError(field))) return 'error';
    return fields.some(field => validationErrors[field]) ? 'incomplete' : 'complete';
  };
  const sections: SectionSummary[] = SECTION_ORDER.map(id => ({ id: SECTION_ELEMENT_IDS[id], title: SECTION_TITLES[id], status: sectionStatus(id) }));

  const installationOptions: SelectOption[] = installations.map(item => ({ value: item.id, label: item.name, description: item.installationCode }));
  const licenseOptions: SelectOption[] = eligibleLicenses.map(item => ({
    value: item.licenseId,
    label: item.licenseNumber,
    description: `${item.productCode} · نسخه ${toPersianDigits(item.sequence)}`,
  }));
  const parentOptions: SelectOption[] = eligibleParents.map(item => ({
    value: item.requestId,
    label: item.companyName,
    description: `${item.companyType === 'parent' ? 'مادر' : 'تابعه'} · ${item.requestId}`,
  }));
  const selectedInstallation = installations.find(item => item.id === installationId);
  const selectedParent = eligibleParents.find(item => item.requestId === parentCompanyReference);
  const noActiveInstallation = !loading && !loadError && installations.length === 0;
  const noEligibleLicense = Boolean(installationId) && !licenseLoading && !licenseError
    && eligibleLicenses.length === 0 && blockedLicenses.length === 0;

  return <Card dir="rtl" aria-labelledby="provisioning-form-title" className="fn-provisioning overflow-visible">
    <CardHeader className="border-b">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div className="min-w-0 space-y-1">
          <CardTitle id="provisioning-form-title">تنظیم راه‌اندازی مشتری</CardTitle>
          <CardDescription>درخواست فقط در دیتابیس مستقل Vendor ثبت می‌شود و به دیتابیس حسابداری مشتری وصل نمی‌شود.</CardDescription>
        </div>
        <span className="fn-customer-chip"><Building2 className="size-4" aria-hidden="true" /> مشتری: {customerName}</span>
      </div>
    </CardHeader>
    <CardContent className="space-y-5 pt-4">
      <div className="fn-security-note">
        <ShieldCheck size={18} className="mt-0.5 shrink-0" aria-hidden="true" />
        <p>رمز عبور مدیر مشتری در این فرم دریافت یا ذخیره نمی‌شود. تأیید درخواست توسط همان اپراتور مجاز انجام می‌شود؛ امضای رمزنگاری‌شدهٔ بسته را سرویس امضای سرور انجام می‌دهد و سپس بسته برای تحویل آماده می‌شود.</p>
      </div>

      {loadError && <InlineAlert variant="error" title="دریافت اطلاعات مشتری ناموفق بود"
        action={<Button type="button" size="sm" variant="outline" onClick={() => setRefreshKey(current => current + 1)}><RefreshCw size={14}/> تلاش دوباره</Button>}>
        {loadError}
      </InlineAlert>}

      <ProvisioningSteps sections={sections} />

      {/* Native constraint validation stays on; when the browser blocks a submit, the same attempt
          also reveals the inline errors and the summary below. */}
      <form className="space-y-4" onSubmit={submit} onInvalidCapture={() => setSubmitAttempted(true)}>
        {missingFields.length > 0 && <InlineAlert variant="warning" title="پیش از ثبت، این موارد را کامل یا اصلاح کنید">
          <ul className="list-disc space-y-1 pr-5">
            {missingFields.map(field => <li key={field}>
              <a href={`#${FIELD_ELEMENT_IDS[field]}`} className="underline underline-offset-4"
                onClick={event => { event.preventDefault(); document.getElementById(FIELD_ELEMENT_IDS[field])?.focus(); }}>
                {PROVISIONING_FIELD_LABELS[field]}
              </a>: {validationErrors[field]}
            </li>)}
          </ul>
        </InlineAlert>}

        <FormSection id={SECTION_ELEMENT_IDS.destination} step={1} title={SECTION_TITLES.destination}
          description="نصبی که شرکت روی آن ساخته می‌شود و لایسنسی که زیرسیستم‌ها از آن خوانده می‌شوند." status={sectionStatus('destination')}>
          <div className="grid gap-4 md:grid-cols-2">
            <FormField id="provisioning-installation" label="نصب مقصد" required error={fieldError('installationId')}
              hint={noActiveInstallation ? undefined : 'اولین نصب فعال پیش‌فرض است؛ نام و کد نصب را بررسی کنید.'}>
              <SelectField id="provisioning-installation" labelId="provisioning-installation-label" value={installationId} options={installationOptions}
                onChange={changeInstallation} onBlur={() => markTouched('installationId')} required
                placeholder={loading ? 'در حال دریافت نصب‌ها…' : 'انتخاب نصب'}
                disabled={loading || busy || installations.length === 0} />
            </FormField>
            <FormField id="provisioning-license" label="لایسنس صادرشده" required error={fieldError('licenseId')}
              hint={licenseLoading ? 'در حال بررسی امضای لایسنس‌ها…'
                : !installationId ? 'پس از انتخاب نصب، لایسنس‌های معتبر همان نصب نمایش داده می‌شوند.'
                : eligibleLicenses.length > 0 ? 'اعتبار و زیرسیستم‌ها هنگام ثبت در سرور دوباره بررسی می‌شوند.'
                : undefined}>
              <SelectField id="provisioning-license" labelId="provisioning-license-label" value={licenseId} options={licenseOptions}
                onChange={value => { setLicenseId(value); markTouched('licenseId'); }} onBlur={() => markTouched('licenseId')} required
                placeholder={licenseLoading ? 'در حال بررسی…' : 'انتخاب لایسنس'}
                disabled={busy || licenseLoading || eligibleLicenses.length === 0} />
            </FormField>
          </div>

          {noActiveInstallation && <InlineAlert variant="warning" title="این مشتری هنوز نصب فعالی ندارد."
            action={onNavigateSection && <Button type="button" size="sm" variant="outline" onClick={() => onNavigateSection('installations')}>رفتن به مدیریت نصب‌ها</Button>}>
            راه‌اندازی فقط روی نصب فعال ممکن است. ابتدا در بخش «نصب‌ها» نصبی ثبت یا فعال کنید و برای آن لایسنس صادر کنید.
          </InlineAlert>}
          {noEligibleLicense && <InlineAlert variant="warning" title="برای این نصب لایسنس معتبری پیدا نشد."
            action={onNavigateSection && <Button type="button" size="sm" variant="outline" onClick={() => onNavigateSection('licenses')}>رفتن به مجوزها و لایسنس‌ها</Button>}>
            لایسنس باید صادر و امضا شده، فعال و در بازهٔ اعتبار باشد؛ لایسنس منقضی، باطل یا امضانشده نمایش داده نمی‌شود.
          </InlineAlert>}
          {blockedLicenses.length > 0 && <InlineAlert variant="info" title="لایسنس شرکت‌محور هنوز قابل انتخاب نیست">
            <p>این لایسنس‌ها امضاشده و معتبرند، اما entitlementهایشان در سطح شرکت تعریف شده است. تا تکمیل نگاشت مورداعتماد CompanyReference به شرکت محلی قابل انتخاب نیستند و هیچ ماژولی سراسری اعمال نمی‌شود.</p>
            <ul className="mt-1 list-disc space-y-1 pr-5">
              {blockedLicenses.map(item => <li key={item.licenseNumber + ':' + item.productCode}>
                <span className="font-medium">{item.licenseNumber}</span> — {item.productCode}
              </li>)}
            </ul>
          </InlineAlert>}

          <fieldset className="fn-subsystems">
            <legend id="provisioning-subsystems-title" tabIndex={-1} className="fn-label">زیرسیستم‌های مجاز در لایسنس انتخاب‌شده</legend>
            <SubsystemPicker state={subsystemState} selected={subsystems} labelledBy="provisioning-subsystems-title"
              onChange={next => { setSubsystems(next); markTouched('subsystems'); }}
              disabled={busy} error={fieldError('subsystems')} />
          </fieldset>
        </FormSection>

        <FormSection id={SECTION_ELEMENT_IDS.company} step={2} title={SECTION_TITLES.company}
          description="شرکت حسابداری که در نصب مشتری ساخته می‌شود." status={sectionStatus('company')}>
          <div className="grid gap-4 md:grid-cols-2">
            <FormField id="provisioning-company-name" label="نام شرکت حسابداری" required error={fieldError('companyName')}>
              <TextInput required maxLength={200} autoComplete="organization"
                value={companyName} onChange={event => setCompanyName(event.target.value)} onBlur={() => markTouched('companyName')} disabled={busy}/>
            </FormField>
            <FormField id="provisioning-company-type" label="نوع شرکت" error={fieldError('companyType')}
              hint="برای «تابعه»، شرکت مادرِ راه‌اندازی‌شده در همین نصب را انتخاب کنید.">
              <SelectField id="provisioning-company-type" labelId="provisioning-company-type-label" value={companyType} options={COMPANY_TYPE_OPTIONS}
                onChange={nextType => {
                  setCompanyType(nextType);
                  if (nextType !== 'subsidiary') setParentCompanyReference('');
                }}
                placeholder="انتخاب نوع شرکت" disabled={busy} />
            </FormField>
            {companyType === 'subsidiary' && <FormField id="provisioning-parent-company-reference" label="شرکت مادر تأییدشده در همین نصب"
              required error={fieldError('parentCompanyReference')} className="md:col-span-2"
              hint={'فقط شرکت‌های مادرِ راه‌اندازی و تأییدشده در همین مشتری و نصب نمایش داده می‌شوند.'
                + (eligibleParents.length === 0 && !parentsLoading ? ' هنوز گزینهٔ واجد شرایطی وجود ندارد.' : '')}>
              <SelectField id="provisioning-parent-company-reference" labelId="provisioning-parent-company-reference-label" value={parentCompanyReference} options={parentOptions}
                onChange={value => { setParentCompanyReference(value); markTouched('parentCompanyReference'); }}
                onBlur={() => markTouched('parentCompanyReference')} required
                placeholder={parentsLoading ? 'در حال دریافت فهرست…' : 'انتخاب شرکت مادر اعمال‌شده'}
                disabled={busy || parentsLoading || eligibleParents.length === 0} />
            </FormField>}
          </div>
        </FormSection>

        <FormSection id={SECTION_ELEMENT_IDS.fiscal} step={3} title={SECTION_TITLES.fiscal}
          description="با انتخاب تاریخ شروع، پایان و عنوان دوره خودکار پیشنهاد می‌شوند." status={sectionStatus('fiscal')}>
          <div className="grid gap-4 md:grid-cols-3">
            <FormField id="provisioning-fiscal-period-start" label="تاریخ شروع دوره مالی" required error={fieldError('fiscalPeriodStartDate')}>
              <JalaliDateField id="provisioning-fiscal-period-start" value={fiscalPeriodStartDate} onChange={changeFiscalStart} onValidityChange={dateValidity('fiscal-start')} disabled={busy} required />
            </FormField>
            <FormField id="provisioning-fiscal-period-end" label="تاریخ پایان دوره مالی" required error={fieldError('fiscalPeriodEndDate')}
              hint={fiscalPeriodStartDate ? 'یک سال پس از شروع، منهای یک روز؛ قابل ویرایش است.' : 'ابتدا تاریخ شروع را انتخاب کنید.'}>
              <JalaliDateField id="provisioning-fiscal-period-end" value={fiscalPeriodEndDate} onChange={changeFiscalEnd} onValidityChange={dateValidity('fiscal-end')} disabled={busy || !fiscalPeriodStartDate} required
                min={fiscalPeriodStartDate ? addDaysIso(fiscalPeriodStartDate, 1) ?? undefined : undefined} />
            </FormField>
            <FormField id="provisioning-fiscal-period-title" label="عنوان دوره مالی" required error={fieldError('fiscalPeriodTitle')}
              hint={fiscalTitleEdited ? 'عنوان دستی است و با تغییر تاریخ عوض نمی‌شود.' : 'از سال شمسی دوره ساخته می‌شود.'}>
              <TextInput required maxLength={100} value={fiscalPeriodTitle}
                onChange={event => { setFiscalPeriodTitle(event.target.value); setFiscalTitleEdited(true); }}
                onBlur={() => markTouched('fiscalPeriodTitle')} disabled={busy}/>
            </FormField>
          </div>
          {fiscalLength !== undefined && <p className="fn-fiscal-summary" aria-live="polite">
            <CalendarRange className="size-4 shrink-0" aria-hidden="true" />
            طول دوره: {toPersianDigits(fiscalLength)} روز
            {fiscalLength !== 365 && fiscalLength !== 366 ? ' (دورهٔ غیر یک‌ساله)' : ''}
          </p>}
        </FormSection>

        <FormSection id={SECTION_ELEMENT_IDS.admin} step={4} title={SECTION_TITLES.admin}
          description="رمز عبور در Vendor دریافت یا ذخیره نمی‌شود؛ مدیر مشتری هنگام فعال‌سازی رمز خود را تعیین می‌کند." status={sectionStatus('admin')}>
          <div className="grid gap-4 md:grid-cols-2">
            <FormField id="provisioning-admin-username" label="نام کاربری مدیر اولیه" required error={fieldError('adminUserName')}
              hint="بین ۳ تا ۶۴ نویسه.">
              <TextInput required minLength={3} maxLength={64} autoComplete="off" dir="ltr"
                value={adminUserName} onChange={event => setAdminUserName(event.target.value)} onBlur={() => markTouched('adminUserName')} disabled={busy}/>
            </FormField>
            <FormField id="provisioning-admin-email" label="ایمیل مدیر اولیه" required error={fieldError('adminEmail')}>
              <TextInput type="text" inputMode="email" required maxLength={254} autoComplete="email" autoCapitalize="none" dir="ltr"
                value={adminEmail} onChange={event => setAdminEmail(event.target.value)} onBlur={() => markTouched('adminEmail')} disabled={busy}/>
            </FormField>
          </div>
        </FormSection>

        {reviewing && <section aria-labelledby="provisioning-review-title" className="fn-review">
          <h3 id="provisioning-review-title" tabIndex={-1} className="fn-form-section-title flex items-center gap-2">
            <ClipboardCheck className="size-5 text-primary" aria-hidden="true" /> مرور پیش از ثبت نهایی
          </h3>
          <p className="fn-form-section-description">موارد زیر را بررسی کنید؛ با تغییر هر فیلد، مرور لغو می‌شود.</p>
          <dl className="fn-review-list">
            <div><dt>نصب مقصد</dt><dd>{selectedInstallation ? `${selectedInstallation.name} (${selectedInstallation.installationCode})` : '—'}</dd></div>
            <div><dt>لایسنس</dt><dd>{selectedLicense ? `${selectedLicense.licenseNumber} — ${selectedLicense.productCode}` : '—'}</dd></div>
            <div><dt>زیرسیستم‌ها</dt><dd>{subsystems.map(subsystemLabel).join('، ') || '—'}</dd></div>
            <div><dt>شرکت</dt><dd>{companyName.trim()} — {COMPANY_TYPE_LABELS[companyType] ?? companyType}</dd></div>
            {companyType === 'subsidiary' && <div><dt>شرکت مادر</dt><dd>{selectedParent?.companyName ?? '—'}</dd></div>}
            <div><dt>دوره مالی</dt><dd>{fiscalPeriodTitle.trim()}: {formatJalaliLong(fiscalPeriodStartDate)} تا {formatJalaliLong(fiscalPeriodEndDate)}</dd></div>
            <div><dt>مدیر اولیه</dt><dd dir="ltr" className="text-right">{adminUserName.trim()} · {adminEmail.trim()}</dd></div>
          </dl>
        </section>}

        <div className="fn-form-actions">
          {error && <div role="alert" className="flex w-full items-start gap-2 text-sm text-destructive"><AlertCircle size={18} className="mt-0.5 shrink-0"/><p>{error}</p></div>}
          {notice && <p role="status" className="w-full text-sm leading-6 text-muted-foreground">{notice}</p>}
          {missingFields.length > 0 && <p id="provisioning-submit-help" className="w-full text-xs text-muted-foreground">ثبت انجام نشد؛ موارد ناقص بالای فرم فهرست شده‌اند.</p>}
          <Button type="submit" size="lg" disabled={busy || approvalBusyId !== null || loading || hasInvalidDate || (reviewing && !confirmReady)} aria-describedby={missingFields.length > 0 ? 'provisioning-submit-help' : undefined}>
            {busy ? <><LoaderCircle size={16} className="animate-spin"/> در حال ثبت…</>
              : reviewing ? <><Check size={16}/> ثبت نهایی درخواست راه‌اندازی</>
              : 'بررسی پیش از ثبت'}
          </Button>
          {reviewing && <Button type="button" size="lg" variant="outline" onClick={() => setReviewing(false)} disabled={busy}>
            <Pencil size={16}/> بازگشت به ویرایش
          </Button>}
          <span className="flex-1" aria-hidden="true" />
          <Button type="button" variant="ghost" onClick={() => setRefreshKey(current => current + 1)} disabled={busy || loading}>
            <RefreshCw size={16}/> تازه‌سازی وضعیت
          </Button>
          <Button type="button" variant="ghost" onClick={onCancel} disabled={busy}>بستن</Button>
        </div>
      </form>

      <div className="space-y-3 border-t border-border pt-4">
        <div>
          <h3 className="font-semibold">وضعیت درخواست‌های راه‌اندازی</h3>
          <p className="mt-1 text-xs leading-5 text-muted-foreground">وضعیت «تأییدشده» فقط پس از دریافت تأیید از مصرف‌کننده مورد اعتماد مشتری معنا دارد.</p>
        </div>
        {loading ? <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground"><LoaderCircle size={16} className="animate-spin"/> در حال دریافت وضعیت…</p>
          : requests.length === 0 ? <p className="text-sm text-muted-foreground">هنوز درخواستی ثبت نشده است.</p>
          : <div className="overflow-x-auto">
            <table className="w-full min-w-[760px] text-right text-sm">
              <thead><tr>
                <th className="border-b px-3 py-2 font-semibold text-muted-foreground">وضعیت</th>
                <th className="border-b px-3 py-2 font-semibold text-muted-foreground">نتیجه پاسخ مشتری</th>
                <th className="border-b px-3 py-2 font-semibold text-muted-foreground">زمان ثبت</th>
                <th className="border-b px-3 py-2 font-semibold text-muted-foreground">زمان پاسخ مشتری</th>
                <th className="border-b px-3 py-2 font-semibold text-muted-foreground">شناسه درخواست</th>
                {(canRequestApproval || canExportPackage) && <th className="border-b px-3 py-2 font-semibold text-muted-foreground">عملیات</th>}
              </tr></thead>
              <tbody>{requests.map(item => <tr key={item.id}>
                <td className="border-b px-3 py-2">{statusLabels[item.status] ?? item.status}</td>
                <td className="border-b px-3 py-2">{item.acknowledgementResult
                  ? acknowledgementResultLabels[item.acknowledgementResult] ?? item.acknowledgementResult
                  : <span className="text-muted-foreground">—</span>}</td>
                <td className="border-b px-3 py-2 tabular-nums">{formatDateTime(item.createdAtUtc)}</td>
                <td className="border-b px-3 py-2 tabular-nums">{formatDateTime(item.acknowledgedAtUtc)}</td>
                <td className="border-b px-3 py-2 font-mono text-xs" dir="ltr">{item.requestId}</td>
                {(canRequestApproval || canExportPackage) && <td className="border-b px-3 py-2">
                  {canExportPackage && item.status === 'PendingDelivery'
                    ? <div className="flex flex-wrap items-center gap-2">
                      <Button type="button" size="sm" variant="outline" onClick={() => void exportPackage(item)}
                        disabled={busy || exportBusyId !== null || acknowledgementBusyId !== null}>
                        {exportBusyId === item.id ? <><LoaderCircle size={14} className="animate-spin"/> در حال دریافت…</> : 'دانلود بستهٔ امضاشده'}
                      </Button>
                      <label className="inline-flex h-8 cursor-pointer items-center gap-1 rounded-md border border-input bg-background px-3 text-xs font-medium hover:bg-muted">
                        {acknowledgementBusyId === item.id ? <><LoaderCircle size={14} className="animate-spin"/> در حال بررسی…</> : 'ثبت فایل پاسخ مشتری'}
                        <input type="file" accept=".json,application/json" className="sr-only"
                          aria-label={`ثبت فایل پاسخ مشتری برای ${item.requestId}`}
                          disabled={busy || exportBusyId !== null || acknowledgementBusyId !== null}
                          onChange={event => void submitAcknowledgementFile(item, event)}/>
                      </label>
                    </div>
                    : canRequestApproval && item.approvalStatus === 'Pending'
                      ? item.pendingApprovalId && item.pendingApprovalRowVersion
                        ? <Button type="button" size="sm" variant="outline"
                          onClick={() => void requestApproval(item)} disabled={busy || approvalBusyId !== null || exportBusyId !== null}>
                          {approvalBusyId === item.id ? <><LoaderCircle size={14} className="animate-spin"/> در حال ادامه…</> : 'ادامه تأیید و امضای بسته'}
                        </Button>
                        : <span className="text-xs text-muted-foreground">در انتظار تصمیم اپراتور ثبت‌کننده</span>
                      : canRequestApproval && item.status === 'AwaitingSigner' && <Button type="button" size="sm" variant="outline"
                        onClick={() => void requestApproval(item)} disabled={busy || approvalBusyId !== null || exportBusyId !== null || !item.rowVersion}>
                        {approvalBusyId === item.id ? <><LoaderCircle size={14} className="animate-spin"/> در حال تأیید…</> : 'تأیید و امضای بسته'}
                      </Button>}
                </td>}
              </tr>)}</tbody>
            </table>
          </div>}
      </div>
    </CardContent>
  </Card>;
}
