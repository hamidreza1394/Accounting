import { useEffect, useRef, useState, type FormEvent } from 'react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { ManagedSelect, type SelectOption } from '@/components/forms/managed-select';
import { useSubmitLock } from '@/components/forms/submit-lock';
import { useUnsavedChanges } from '@/lib/unsavedChanges';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { todayUtcIso, utcInstantToIsoDate } from '@/lib/jalali';
import { savedRecordFrom, type SavedRecord } from '@/lib/vendorApi';
import { LICENSE_SUBSYSTEM_OPTIONS, LicenseSubsystemSelector } from './LicenseSubsystemSelector';
import {
  CompanyEntitlementsEditor, CompanyEntitlementsReadOnly, buildCompanyPayload, companiesFromResponse,
  type CompanyDraft, type CompanyEntitlementResponse,
} from './CompanyEntitlementsEditor';
import {
  SubjectEntitlementsEditor, buildSubjectPayload, subjectsFromResponse, validateSubjectCompanyCardinality,
  type SubjectDraft, type SubjectResponse,
} from './SubjectEntitlementsEditor';

export type LicenseDraft = {
  id?: string;
  customerId: string;
  contractId: string | null;
  installationId: string | null;
  licenseNumber: string;
  productCode: string;
  licenseKind?: string;
  maxCompanies?: number | null;
  subsystems?: string[];
  /** null/undefined means a legacy v1 license. */
  companies?: CompanyEntitlementResponse[] | null;
  formatVersion?: number;
  subjects?: SubjectResponse[] | null;
  deploymentModel?: 'dedicated' | 'cloud' | null;
  graceDays?: number;
  lastIssuedSequence?: number;
  validFromUtc: string;
  validUntilUtc: string;
  status?: string;
  rowVersion?: string;
  /** Plan the license was issued under (server-owned; ceiling governance). */
  planCode?: string | null;
};

/**
 * Unsaved step-3 state kept by the setup wizard: the form remounts on every step change, so the
 * wizard feeds this back as `initialDraft` to keep the operator's selections across all steps.
 */
export type LicenseFormDraft = {
  contractId: string | null;
  installationId: string | null;
  /** True when the operator set/cleared the reference in this form; false = inherited from the setup. */
  contractTouched?: boolean;
  installationTouched?: boolean;
  licenseNumber: string;
  productCode: string;
  licenseKind: string;
  maxCompanies: string;
  subsystems: string[];
  companyScoped: boolean;
  subjectScoped?: boolean;
  companies: CompanyDraft[];
  subjects?: SubjectDraft[];
  graceDays: string;
  validFromUtc: string;
  validUntilUtc: string;
  /** True once the operator edited anything; drives the unsaved-changes guard (PR-C). */
  touched?: boolean;
};

type LicenseFormProps = {
  initial?: LicenseDraft;
  canReadCustomers: boolean;
  canReadContracts: boolean;
  canReadInstallations: boolean;
  onCancel: () => void;
  /** Set by the setup wizard: the server refuses the edit if that setup no longer selects the chosen installation. */
  setupId?: string;
  /** Receives `{ id, rowVersion }` from the server response when available. */
  onSaved: (saved?: SavedRecord) => void;
  /** Creates the license for this known customer without loading the customer list (setup wizard). */
  fixedCustomer?: { id: string; label: string };
  /** Pre-selected optional references for a new license (setup wizard). */
  initialContractId?: string | null;
  initialInstallationId?: string | null;
  createLabel?: string;
  /** Restores an unsaved create draft (setup wizard step navigation). */
  initialDraft?: LicenseFormDraft;
  /** Publishes every field change so the wizard can restore the draft later. */
  onDraftChange?: (draft: LicenseFormDraft) => void;
};

type Customer = { id: string; customerNumber: string; displayName: string };
type Contract = { id: string; customerId: string; contractNumber: string; status: string };
type Installation = { id: string; customerId: string; installationCode: string; name: string; status: string; deploymentType?: string | null };
type PageResponse<T> = {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
};
type ApiError = { error?: string; message?: string; errorCode?: string; userMessage?: string };

const noContract: SelectOption = { value: '', label: 'بدون قرارداد' };
const noInstallation: SelectOption = { value: '', label: 'بدون نصب مشخص' };

/**
 * Exactly the six commercial subsystems (D-045 / SUBSYSTEM_CATALOG). The wire code of the
 * accounting subsystem stays `finance` (OD-02) while the UI shows Accounting. Nothing is
 * pre-selected; Trade is offered but the installation-level (v1) path rejects it server-side
 * because it is a company-level entitlement (D-059 and the v2/v3 license contracts — not the
 * D-094 Trade migration policy): it is granted to a purchasing Company in v2 (companies[].modules)
 * or by Subject purchase with explicit Company allocation in v3.
 */

/**
 * Accurate explanation of the Trade company-level rule. The basis is D-059 + the v2/v3 license
 * contracts; D-094 is only the Trade migration execution policy and never an entitlement rule.
 */
const TRADE_COMPANY_SCOPE_MESSAGE =
  'واردات و بازرگانی خارجی (Trade) entitlement سطح شرکت خریدار است (D-059 و قرارداد v2/v3) و در سطح نصب قابل اعطا نیست؛ ' +
  'آن را در مدل شرکت‌محور (v2) به‌ازای شرکت خریدار یا در مدل Subjectمحور (v3) با خرید Subject و تخصیص به شرکت ثبت کنید.';

type LicensePlanInfo = {
  code: string;
  label: string;
  defaultMaxCompanies: number;
  maxCompaniesCeiling: number;
  defaultMaxUsers: number;
  maxUsersCeiling: number;
};

type LicenseDefaultsResponse = {
  products: { code: string; name: string }[];
  resolvedProductCode: string | null;
  resolutionSource: string | null;
  plan: LicensePlanInfo;
  plans: LicensePlanInfo[];
};

/** Opaque create key: one logical submit = one key; replay-safe against double submission. */
function newIdempotencyKey() {
  return typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function'
    ? crypto.randomUUID()
    : `idem-${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 12)}`;
}

function isValidDateOnly(value: string) {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(value)) return false;
  const parsed = new Date(`${value}T00:00:00.000Z`);
  return !Number.isNaN(parsed.getTime()) && parsed.toISOString().slice(0, 10) === value;
}

function asUtcDate(value: string) {
  return new Date(`${value}T00:00:00.000Z`).toISOString();
}

function errorMessage(status: number, code: string): string {
  if (status === 401) return 'نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.';
  if (status === 403) return 'حساب شما مجوز لازم برای این عملیات را ندارد.';
  if (status === 400 && code === 'invalid_license') return 'شماره لایسنس، کد محصول، سقف شرکت یا بازه اعتبار معتبر نیست.';
  if (status === 400 && code === 'customer_not_found') return 'مشتری انتخاب‌شده وجود ندارد یا در دسترس نیست.';
  if (status === 400 && code === 'contract_customer_mismatch') return 'قرارداد انتخاب‌شده متعلق به مشتری انتخاب‌شده نیست.';
  if (status === 400 && code === 'installation_customer_mismatch') return 'نصب انتخاب‌شده متعلق به مشتری انتخاب‌شده نیست.';
  if (status === 400 && code === 'invalid_row_version') return 'نسخه اطلاعات برای ویرایش معتبر نیست؛ فهرست را تازه‌سازی کنید.';
  if (status === 400 && code === 'invalid_company_entitlements') return 'مجوزهای شرکت‌ها معتبر نیست؛ شناسه توصیفی، ماژول‌ها، حداکثر کاربر و قابلیت‌ها را بررسی کنید.';
  if (status === 400 && code === 'company_entitlements_too_large') return 'حجم مجوزهای شرکت‌ها بیش از حد مجاز است؛ تعداد شرکت‌ها یا قابلیت‌ها را کم کنید.';
  if (status === 400 && code === 'company_reference_not_assignable') return 'شناسه مرجع یکی از شرکت‌ها معتبر یا قابل‌انتساب نیست؛ فهرست را تازه‌سازی کنید.';
  if (status === 400 && code === 'company_entitlements_required') return 'این لایسنس شرکت‌محور است و باید فهرست شرکت‌ها را بفرستید.';
  if (status === 400 && code === 'subsystems_not_allowed_for_company_license') return 'در لایسنس شرکت‌محور زیرسیستم‌های سطح نصب مجاز نیست.';
  if (status === 400 && code === 'invalid_v3_license_draft') return 'اطلاعات مجوز Subjectمحور v3 کامل یا معتبر نیست؛ Subjectها، شرکت‌ها و نصب را بررسی کنید.';
  if (status === 400 && code === 'invalid_v3_subject') return 'یکی از Subjectها معتبر یا متعلق به مشتری انتخاب‌شده نیست.';
  if (status === 400 && code === 'installation_deployment_type_required') return 'نصب انتخاب‌شده باید DeploymentType معتبر Dedicated یا Cloud داشته باشد.';
  if (status === 409 && code === 'customer_enforcement_not_ready') return 'صدور v3 تا آماده‌شدن Enforcement مشتری مسدود است؛ این لایسنس صادر نمی‌شود.';
  if (status === 400 && code === 'invalid_product') return 'کد محصول در کاتالوگ محصولات فروشنده وجود ندارد؛ فقط محصولات واقعی سیستم پذیرفته می‌شوند.';
  if (status === 400 && code === 'invalid_plan') return 'پلن لایسنس انتخاب‌شده معتبر نیست؛ با مدیر سامانه تماس بگیرید.';
  if (status === 400 && code === 'limit_above_plan_ceiling') return 'سقف شرکت بیشتر از مجاز پلن است؛ مقدار را کم کنید یا پلن مجوز را ارتقا دهید.';
  if (status === 400 && code === 'limit_change_reason_required') return 'برای تغییر سقف شرکت‌ها یا سقف کاربران، دلیل تغییر الزامی است.';
  if (status === 400 && code === 'invalid_v3_scope_allocation') return 'تخصیص سقف کاربران با زیرسیستم‌های انتخاب‌شده هم‌خوان نیست؛ برای زیرسیستم‌های غیر از بازرگانی، شرکت و سقف کاربران آن را تعریف کنید.';
  if (status === 400 && code === 'trade_requires_company_scope') return TRADE_COMPANY_SCOPE_MESSAGE;
  if (status === 409 && code === 'number_sequence_exhausted') return 'ظرفیت شماره‌گذاری خودکار تمام شده است؛ شماره را دستی وارد کنید.';
  if (status === 409 && code === 'installation_license_exists') return 'برای این نصب قبلاً لایسنس تعریف شده است؛ لایسنس فقط در وضعیت پیش‌نویس قابل ویرایش است — در غیر این صورت نصب دیگری انتخاب کنید.';
  if (status === 400 && code === 'invalid_antiforgery_token') return 'نشانهٔ امنیتی صفحه منقضی شده است؛ صفحه را تازه‌سازی کنید.';
  if (status === 409 && code === 'license_number_exists') return 'این شماره لایسنس قبلاً ثبت شده است.';
  if (status === 409 && code === 'idempotency_key_mismatch') return 'درخواست تکراری با اطلاعات متفاوت دریافت شد؛ فرم را بررسی و دوباره ثبت کنید.';
  if (status === 409 && code === 'stale_row_version') return 'لایسنس تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.';
  if (status === 409 && code === 'setup_selection_changed') return 'نصب انتخاب‌شده با انتخاب فعلی این راه‌اندازی یکی نیست؛ فرم را ببندید و دوباره باز کنید.';
  if (status === 409 && code === 'installation_inactive') return 'نصب انتخاب‌شده غیرفعال است؛ آن را فعال کنید یا نصب دیگری انتخاب کنید.';
  if (status === 409 && code === 'license_not_editable_after_draft') return 'لایسنس از وضعیت پیش‌نویس خارج شده و دیگر قابل ویرایش نیست.';
  if (status === 429) return 'تعداد درخواست‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  if (status >= 500) return 'خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.';
  return 'ذخیره اطلاعات لایسنس ناموفق بود؛ دوباره تلاش کنید. اگر تکرار شد، با پشتیبانی تماس بگیرید.';
}

function responseError(status: number, code: string) {
  return new Error(errorMessage(status, code));
}

export function LicenseForm({
  initial, canReadCustomers, canReadContracts, canReadInstallations, onCancel, onSaved,
  fixedCustomer, initialContractId, initialInstallationId, createLabel, initialDraft, onDraftChange, setupId,
}: LicenseFormProps) {
  const { hasInvalidDate, bind: dateValidity } = useDateFieldValidity();
  const editing = Boolean(initial?.id);
  const fixed = !editing && Boolean(fixedCustomer);
  const editable = !editing || initial?.status === 'Draft';
  const idempotencyKeyRef = useRef(newIdempotencyKey());
  const [customerId, setCustomerId] = useState(initial?.customerId ?? fixedCustomer?.id ?? '');
  const [customerOptions, setCustomerOptions] = useState<SelectOption[]>([]);
  const [selectedCustomerOption, setSelectedCustomerOption] = useState<SelectOption | null>(null);
  const [customerPage, setCustomerPage] = useState(1);
  const [customerPages, setCustomerPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [customerLoading, setCustomerLoading] = useState(false);
  const [customerError, setCustomerError] = useState('');
  const [customerLabel, setCustomerLabel] = useState('');

  // A present draft is authoritative — including its explicit null (operator cleared the field);
  // only the absence of a draft falls back to the setup's inherited reference.
  const [contractId, setContractId] = useState(
    initial?.contractId ?? (editing ? '' : initialDraft ? initialDraft.contractId ?? '' : initialContractId ?? ''));
  const [contractOptions, setContractOptions] = useState<SelectOption[]>([noContract]);
  const [selectedContractOption, setSelectedContractOption] = useState<SelectOption | null>(
    initial?.contractId ? { value: initial.contractId, label: `قرارداد فعلی (${initial.contractId})` } : null,
  );
  const [contractPage, setContractPage] = useState(1);
  const [contractPages, setContractPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [contractLoading, setContractLoading] = useState(false);
  const [contractError, setContractError] = useState('');

  const [installationId, setInstallationId] = useState(
    initial?.installationId ?? (editing ? '' : initialDraft ? initialDraft.installationId ?? '' : initialInstallationId ?? ''));
  // Provenance of the reference selections: only an untouched (inherited) value may follow a
  // later setup re-link; an explicit operator choice — including an explicit clear — is kept.
  const [contractTouched, setContractTouched] = useState(initialDraft?.contractTouched === true);
  // Set by the automatic choice and by any operator choice, an explicit clear included; reset per customer.
  const installationDecided = useRef(false);
  const [installationTouched, setInstallationTouched] = useState(initialDraft?.installationTouched === true);
  const [installationOptions, setInstallationOptions] = useState<SelectOption[]>([noInstallation]);
  const [installationRecords, setInstallationRecords] = useState<Installation[]>([]);
  const [selectedInstallationOption, setSelectedInstallationOption] = useState<SelectOption | null>(
    initial?.installationId ? { value: initial.installationId, label: `نصب فعلی (${initial.installationId})` } : null,
  );
  const [installationPage, setInstallationPage] = useState(1);
  const [installationPages, setInstallationPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [installationLoading, setInstallationLoading] = useState(false);
  const [installationError, setInstallationError] = useState('');

  // Server-owned after creation: the field is a read-only echo (no setter exists on purpose).
  const [licenseNumber] = useState(initial?.licenseNumber ?? initialDraft?.licenseNumber ?? '');
  const [productCode, setProductCode] = useState(initial?.productCode ?? initialDraft?.productCode ?? '');
  const [licenseKind, setLicenseKind] = useState(initial?.licenseKind ?? initialDraft?.licenseKind ?? 'term');
  const [maxCompanies, setMaxCompanies] = useState(
    initial?.maxCompanies == null ? (initialDraft?.maxCompanies ?? '') : String(initial.maxCompanies));
  const [subsystems, setSubsystems] = useState<string[]>([...(initial?.subsystems ?? initialDraft?.subsystems ?? [])]);
  const subjectScopedLocked = initial?.formatVersion === 3;
  const companyScopedLocked = Boolean(initial?.companies) && !subjectScopedLocked;
  const [subjectScoped, setSubjectScoped] = useState(
    subjectScopedLocked || (!editing && initialDraft?.subjectScoped === true));
  const [companyScoped, setCompanyScoped] = useState(
    !subjectScopedLocked && (Boolean(initial?.companies) || (!editing && Boolean(initialDraft?.companyScoped))));
  const [companies, setCompanies] = useState<CompanyDraft[]>(() => initial?.companies
    ? companiesFromResponse(initial.companies, (() => { let i = 0; return () => `saved-company-${++i}`; })())
    : (!editing && initialDraft ? initialDraft.companies : []));
  const [subjects, setSubjects] = useState<SubjectDraft[]>(() => initial?.subjects
    ? subjectsFromResponse(initial.subjects, (() => { let i = 0; return () => `saved-subject-${++i}`; })())
    : (!editing && initialDraft?.subjects ? initialDraft.subjects : []));
  const [graceDays, setGraceDays] = useState(String(
    subjectScopedLocked ? 0 : (initial?.graceDays ?? initialDraft?.graceDays ?? 30)));
  const [validFromUtc, setValidFromUtc] = useState(
    initial?.validFromUtc ? utcInstantToIsoDate(initial.validFromUtc) : initialDraft?.validFromUtc ?? todayUtcIso());
  const [validUntilUtc, setValidUntilUtc] = useState(
    initial?.validUntilUtc ? utcInstantToIsoDate(initial.validUntilUtc) : initialDraft?.validUntilUtc ?? '');
  const [limitChangeReason, setLimitChangeReason] = useState('');
  const [licenseDefaults, setLicenseDefaults] = useState<LicenseDefaultsResponse | null>(null);
  const [defaultsError, setDefaultsError] = useState('');
  const [touched, setTouched] = useState(initialDraft?.touched === true);
  const { busy, acquire, release } = useSubmitLock();
  const [error, setError] = useState('');
  useUnsavedChanges(touched);

  const selectedDeploymentType = installationRecords.find(item => item.id === installationId)?.deploymentType ??
    (initial?.formatVersion === 3 && installationId && installationId === initial.installationId
      ? initial.deploymentModel : null);
  const deploymentModel: 'dedicated' | 'cloud' | null = subjectScoped
    ? selectedDeploymentType === 'Dedicated' || selectedDeploymentType === 'dedicated' ? 'dedicated'
      : selectedDeploymentType === 'Cloud' || selectedDeploymentType === 'cloud' ? 'cloud' : null
    : null;

  // v3 derives the commercial kind from the signed deployment model and never uses grace days.
  useEffect(() => {
    if (!subjectScoped || !deploymentModel) return;
    setGraceDays('0');
    if (deploymentModel === 'dedicated') {
      setLicenseKind('perpetual');
      setValidUntilUtc('');
    } else {
      setLicenseKind('term');
    }
  }, [subjectScoped, deploymentModel]);

  // Product catalog + plan defaults: fetched only while creating (the product must resolve from
  // server history, never from a free-text field). Edits keep the stored product read-only and the
  // backend still enforces the plan ceiling with the stored plan code. A restored draft keeps the
  // operator's explicit product/limit choices: resolved defaults never overwrite them (the ref is
  // mount-stable so draft publishes during typing do not refetch the defaults).
  const restoredDraftRef = useRef(initialDraft);
  useEffect(() => {
    // Fetched for creates AND edits: edits need the catalog to offer a repair path when the
    // stored product code has left the catalog. Clearing the previous payload first means a
    // customer/contract switch can never submit another selection's defaults or product.
    if (!customerId) return;
    let active = true;
    const restoredFromDraft = restoredDraftRef.current != null;
    const params = new URLSearchParams({ customerId });
    if (contractId) params.set('contractId', contractId);
    setDefaultsError('');
    setLicenseDefaults(null);
    fetch(`/api/vendor/license-defaults?${params.toString()}`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error('license-defaults unavailable');
      const data = await response.json() as LicenseDefaultsResponse;
      if (!Array.isArray(data.products) || !data.plan || typeof data.plan.maxCompaniesCeiling !== 'number') {
        throw new Error('license-defaults shape');
      }
      if (!active) return;
      setLicenseDefaults(data);
      if (!editing && !restoredFromDraft) {
        setProductCode(data.resolvedProductCode ?? '');
        setMaxCompanies(current => current === '' && typeof data.plan.defaultMaxCompanies === 'number'
          ? String(data.plan.defaultMaxCompanies) : current);
      }
      if (!data.resolvedProductCode) {
        setDefaultsError('محصول معتبری در سیستم یافت نشد؛ ثبت لایسنس تا زمان افزودن محصول به کاتالوگ ممکن نیست.');
      }
    }).catch(() => {
      if (!active) return;
      setLicenseDefaults(null);
      setDefaultsError('کاتالوگ محصولات در دسترس نیست؛ تا زمان دریافت کاتالوگ معتبر ثبت لایسنس ممکن نیست.');
    });
    return () => { active = false; };
  }, [editing, customerId, contractId]);

  // Publish the unsaved create draft so the setup wizard can restore it across step changes.
  useEffect(() => {
    if (editing || !onDraftChange) return;
    onDraftChange({
      contractId: contractId || null,
      installationId: installationId || null,
      contractTouched, installationTouched,
      licenseNumber, productCode, licenseKind, maxCompanies,
      subsystems: [...subsystems], companyScoped, subjectScoped, companies, subjects,
      graceDays, validFromUtc, validUntilUtc, touched,
    });
  }, [editing, onDraftChange, contractId, installationId, contractTouched, installationTouched,
    licenseNumber, productCode, licenseKind,
    maxCompanies, subsystems, companyScoped, subjectScoped, companies, subjects,
    graceDays, validFromUtc, validUntilUtc, touched]);

  useEffect(() => {
    if (editing || fixed || !canReadCustomers) return;
    let active = true;
    setCustomerLoading(true);
    setCustomerError('');
    fetch(`/api/vendor/customers/?page=${customerPage}&pageSize=100`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw responseError(response.status, '');
      const page = await response.json() as PageResponse<Customer>;
      if (!Array.isArray(page.items) || typeof page.hasNextPage !== 'boolean' ||
          typeof page.hasPreviousPage !== 'boolean' || typeof page.totalCount !== 'number') {
        throw new Error('پاسخ فهرست مشتریان با قرارداد صفحه‌بندی سازگار نیست.');
      }
      if (!active) return;
      const options = page.items.filter(item => typeof item.id === 'string')
        .map(item => ({ value: item.id, label: `${item.customerNumber} — ${item.displayName}` }));
      setCustomerOptions(options);
      setCustomerPages({ hasPreviousPage: page.hasPreviousPage, hasNextPage: page.hasNextPage, totalCount: page.totalCount });
      setCustomerId(current => current || options[0]?.value || '');
      setSelectedCustomerOption(current => current ?? options[0] ?? null);
    }).catch(reason => {
      if (active) {
        setCustomerOptions([]);
        setCustomerError(reason instanceof Error ? reason.message : 'دریافت فهرست مشتریان ناموفق بود.');
      }
    }).finally(() => { if (active) setCustomerLoading(false); });
    return () => { active = false; };
  }, [canReadCustomers, customerPage, editing, fixed]);

  useEffect(() => {
    if (!editing || !initial?.customerId || !canReadCustomers) {
      if (editing && initial?.customerId) setCustomerLabel(`شناسه مشتری: ${initial.customerId}`);
      return;
    }
    let active = true;
    fetch(`/api/vendor/customers/${initial.customerId}`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error('نام مشتری مرتبط قابل دریافت نیست.');
      const customer = await response.json() as { customerNumber?: string; displayName?: string };
      if (active) setCustomerLabel([customer.customerNumber, customer.displayName].filter(Boolean).join(' — ') || initial.customerId);
    }).catch(() => { if (active) setCustomerLabel(`شناسه مشتری: ${initial.customerId}`); });
    return () => { active = false; };
  }, [canReadCustomers, editing, initial?.customerId]);

  useEffect(() => {
    if (!customerId) {
      setContractOptions([noContract]);
      setContractPages({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
      return;
    }
    if (!canReadContracts) {
      setContractOptions(editing && initial?.contractId
        ? [{ value: initial.contractId, label: `قرارداد فعلی (${initial.contractId})` }]
        : [noContract]);
      setContractPages({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
      setContractError('');
      return;
    }
    let active = true;
    setContractLoading(true);
    setContractError('');
    fetch(`/api/vendor/contracts/?customerId=${encodeURIComponent(customerId)}&page=${contractPage}&pageSize=100`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw responseError(response.status, '');
      const page = await response.json() as PageResponse<Contract>;
      if (!Array.isArray(page.items) || typeof page.hasNextPage !== 'boolean' ||
          typeof page.hasPreviousPage !== 'boolean' || typeof page.totalCount !== 'number') {
        throw new Error('پاسخ فهرست قراردادها با قرارداد صفحه‌بندی سازگار نیست.');
      }
      if (!active) return;
      setContractOptions([noContract, ...page.items.filter(item => item.customerId === customerId)
        .map(item => ({ value: item.id, label: `${item.contractNumber} — ${item.status}` }))]);
      setContractPages({ hasPreviousPage: page.hasPreviousPage, hasNextPage: page.hasNextPage, totalCount: page.totalCount });
    }).catch(reason => {
      if (active) {
        setContractOptions([noContract]);
        setContractError(reason instanceof Error ? reason.message : 'دریافت قراردادهای مشتری ناموفق بود.');
      }
    }).finally(() => { if (active) setContractLoading(false); });
    return () => { active = false; };
  }, [canReadContracts, contractPage, customerId, editing, initial?.contractId]);

  useEffect(() => {
    if (!editing || !initial?.contractId) {
      setSelectedContractOption(null);
      return;
    }
    if (!canReadContracts) {
      setSelectedContractOption({ value: initial.contractId, label: `قرارداد فعلی (${initial.contractId})` });
      return;
    }
    let active = true;
    fetch(`/api/vendor/contracts/${initial.contractId}`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error('قرارداد مرتبط قابل دریافت نیست.');
      const contract = await response.json() as Contract;
      if (contract.customerId !== initial.customerId) throw new Error('مشتری قرارداد با لایسنس هم‌خوان نیست.');
      if (active) setSelectedContractOption({ value: contract.id, label: `${contract.contractNumber} — ${contract.status}` });
    }).catch(() => {
      if (active) setSelectedContractOption({ value: initial.contractId!, label: `قرارداد فعلی (${initial.contractId})` });
    });
    return () => { active = false; };
  }, [canReadContracts, editing, initial?.contractId, initial?.customerId]);

  useEffect(() => {
    if (!customerId) {
      setInstallationOptions([noInstallation]);
      setInstallationPages({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
      return;
    }
    if (!canReadInstallations) {
      setInstallationOptions(editing && initial?.installationId
        ? [{ value: initial.installationId, label: `نصب فعلی (${initial.installationId})` }]
        : [noInstallation]);
      setInstallationPages({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
      setInstallationError('');
      return;
    }
    let active = true;
    setInstallationLoading(true);
    setInstallationError('');
    fetch(`/api/vendor/installations/?customerId=${encodeURIComponent(customerId)}&page=${installationPage}&pageSize=100`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw responseError(response.status, '');
      const page = await response.json() as PageResponse<Installation>;
      if (!Array.isArray(page.items) || typeof page.hasNextPage !== 'boolean' ||
          typeof page.hasPreviousPage !== 'boolean' || typeof page.totalCount !== 'number') {
        throw new Error('پاسخ فهرست نصب‌ها با قرارداد صفحه‌بندی سازگار نیست.');
      }
      if (!active) return;
      const owned = page.items.filter(item => item.customerId === customerId);
      // The current page is only a view of the catalog. Keep records seen on earlier pages so a
      // selected Installation retains its deployment model when the operator pages the list.
      setInstallationRecords(current => [...current.filter(item => !owned.some(fresh => fresh.id === item.id)), ...owned]);
      setInstallationOptions(current => {
        const merged = [...current.filter(option => option.value === noInstallation.value ||
          !owned.some(fresh => fresh.id === option.value)), ...owned.map(item => ({
            value: item.id, label: `${item.installationCode} — ${item.name} (${item.status})`,
          }))];
        return [noInstallation, ...merged.filter(option => option.value !== noInstallation.value)];
      });
      setInstallationPages({ hasPreviousPage: page.hasPreviousPage, hasNextPage: page.hasNextPage, totalCount: page.totalCount });
      // A new license is attached to the customer's only active installation without asking. Inactive
      // ones do not count; the whole list must be on this page to know that it is the only one.
      const activeOwned = owned.filter(item => item.status === 'Active');
      if (!editing && !initialDraft && !installationDecided.current &&
          page.totalCount === owned.length && activeOwned.length === 1) {
        installationDecided.current = true;
        setInstallationId(current => current || activeOwned[0]!.id);
      }
    }).catch(reason => {
      if (active) {
        setInstallationOptions([noInstallation]);
        setInstallationError(reason instanceof Error ? reason.message : 'دریافت نصب‌های مشتری ناموفق بود.');
      }
    }).finally(() => { if (active) setInstallationLoading(false); });
    return () => { active = false; };
  }, [canReadInstallations, customerId, editing, initial?.installationId, installationPage]);

  useEffect(() => {
    if (!editing || !initial?.installationId) {
      setSelectedInstallationOption(null);
      return;
    }
    if (!canReadInstallations) {
      setSelectedInstallationOption({ value: initial.installationId, label: `نصب فعلی (${initial.installationId})` });
      return;
    }
    let active = true;
    fetch(`/api/vendor/installations/${initial.installationId}`, {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error('نصب مرتبط قابل دریافت نیست.');
      const installation = await response.json() as Installation;
      if (installation.customerId !== initial.customerId) throw new Error('مشتری نصب با لایسنس هم‌خوان نیست.');
      if (active) {
        setInstallationRecords(current => [...current.filter(item => item.id !== installation.id), installation]);
        setSelectedInstallationOption({
          value: installation.id, label: `${installation.installationCode} — ${installation.name} (${installation.status})`,
        });
      }
    }).catch(() => {
      if (active) setSelectedInstallationOption({ value: initial.installationId!, label: `نصب فعلی (${initial.installationId})` });
    });
    return () => { active = false; };
  }, [canReadInstallations, editing, initial?.customerId, initial?.installationId]);

  // A change of maxCompanies or of a surviving company's maxUsers requires a mandatory reason on
  // edit; the backend rejects the same change without `limitChangeReason` and audits from/to plus
  // the reason keyed by the stable company reference. Exact mirror of the backend comparison: only
  // a company present on BOTH sides (keyed by companyReference) with a changed maxUsers counts —
  // additions/removals stay structural and list order never matters.
  const parsedMaxCompaniesNow = maxCompanies.trim() === '' ? null : Number(maxCompanies);
  const maxCompaniesChanged = editing && parsedMaxCompaniesNow !== (initial?.maxCompanies ?? null);
  const companyUsersChanged = editing && Boolean(initial?.companies) &&
    (initial?.companies ?? []).some(saved => saved.companyReference &&
      companies.some(draft => draft.companyReference === saved.companyReference &&
        Number(draft.maxUsers == null || draft.maxUsers === '' ? 0 : draft.maxUsers) !== (saved.maxUsers ?? 0)));
  const limitReasonNeeded = editable && (maxCompaniesChanged || companyUsersChanged);
  const activePlan = licenseDefaults?.plan;
  const productSelectOptions = (licenseDefaults?.products ?? [])
    .map(product => ({ value: product.code, label: `${product.code} — ${product.name}` }));

  const customerSelectOptions = selectedCustomerOption &&
    !customerOptions.some(option => option.value === selectedCustomerOption.value)
    ? [selectedCustomerOption, ...customerOptions] : customerOptions;
  const contractSelectOptions = selectedContractOption?.value &&
    !contractOptions.some(option => option.value === selectedContractOption.value)
    ? [selectedContractOption, ...contractOptions] : contractOptions;
  const installationSelectOptions = selectedInstallationOption?.value &&
    !installationOptions.some(option => option.value === selectedInstallationOption.value)
    ? [selectedInstallationOption, ...installationOptions] : installationOptions;

  function changeCustomer(nextCustomerId: string) {
    setCustomerId(nextCustomerId);
    setSelectedCustomerOption(customerSelectOptions.find(option => option.value === nextCustomerId) ?? null);
    setContractId('');
    setSelectedContractOption(null);
    setContractPage(1);
    setContractPages({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
    setInstallationId('');
    installationDecided.current = false;
    setInstallationRecords([]);
    // Subject/Company references are customer-owned. Never carry a selection into another customer.
    setSubjects([]);
    setCompanies([]);
    setSelectedInstallationOption(null);
    setInstallationPage(1);
    setInstallationPages({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
    setError('');
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!editable || hasInvalidDate || !acquire()) return;
    setError('');
    let saved: SavedRecord | undefined;
    let succeeded = false;
    let failureCode = '';
    try {
      const number = licenseNumber.trim();
      const product = productCode.trim();
      if (!editing && !fixed && (!canReadCustomers || !customerId)) {
        throw new Error('برای ثبت لایسنس باید مجوز مشاهده مشتریان و یک مشتری معتبر داشته باشید.');
      }
      if (!editing && !licenseDefaults) {
        throw new Error(defaultsError || 'کاتالوگ محصولات در دسترس نیست؛ تا زمان دریافت کاتالوگ معتبر ثبت لایسنس ممکن نیست.');
      }
      const parsedMaxCompanies = maxCompanies.trim() ? Number(maxCompanies) : null;
      const parsedGraceDays = Number(graceDays);
      if ((!editing || subjectScoped) && parsedMaxCompanies === null) {
        throw new Error('حداکثر شرکت برای لایسنس جدید و لایسنس Subjectمحور الزامی است (حداقل ۱).');
      }
      // The edit ceiling belongs to the license's stored plan, which may differ from the
      // currently selected/default plan. Do not apply a new plan's ceiling to an existing draft.
      if (!editing && activePlan && parsedMaxCompanies !== null && parsedMaxCompanies > activePlan.maxCompaniesCeiling) {
        throw new Error(`سقف شرکت بیشتر از مجاز پلن «${activePlan.label}» (${activePlan.maxCompaniesCeiling} شرکت) است.`);
      }
      if (limitReasonNeeded && !limitChangeReason.trim()) {
        throw new Error('برای تغییر سقف شرکت‌ها یا سقف کاربران، دلیل تغییر الزامی است.');
      }
      const allowedSubsystems = new Set<string>(LICENSE_SUBSYSTEM_OPTIONS.map(option => option.code));
      if ((editing && !number) || number.length > 64 || !product || product.length > 64 ||
          !['term', 'perpetual'].includes(licenseKind) ||
          !isValidDateOnly(validFromUtc) ||
          (licenseKind === 'term' && (!validUntilUtc || !isValidDateOnly(validUntilUtc))) ||
          (licenseKind === 'perpetual' && Boolean(validUntilUtc)) ||
          (validUntilUtc && validUntilUtc < validFromUtc) ||
          (parsedMaxCompanies !== null && (!Number.isInteger(parsedMaxCompanies) || parsedMaxCompanies < 1)) ||
          !Number.isInteger(parsedGraceDays) || parsedGraceDays < 0 || parsedGraceDays > 90 ||
          (!companyScoped && !subjectScoped && (subsystems.length === 0 || new Set(subsystems).size !== subsystems.length ||
            subsystems.some(code => !allowedSubsystems.has(code))))) {
        throw new Error('نوع لایسنس، سقف شرکت، زیرسیستم‌ها یا بازه اعتبار معتبر نیست.');
      }
      // Trade is a company-level entitlement (D-059 and the v2/v3 license contracts — not the
      // D-094 migration policy); the installation-level path is rejected by the backend with
      // trade_requires_company_scope — surface it before the round-trip for faster feedback.
      if (!companyScoped && !subjectScoped && subsystems.includes('TRADE_IMPORT')) {
        throw new Error(TRADE_COMPANY_SCOPE_MESSAGE);
      }
      let companyPayload: ReturnType<typeof buildCompanyPayload> | null = null;
      let subjectPayload: ReturnType<typeof buildSubjectPayload> | null = null;
      if (subjectScoped) {
        if (!installationId || !deploymentModel) {
          throw new Error('برای مجوز Subjectمحور، نصب دارای DeploymentType معتبر انتخاب کنید.');
        }
        if (deploymentModel === 'dedicated' && licenseKind !== 'perpetual' ||
            deploymentModel === 'cloud' && licenseKind !== 'term') {
          throw new Error('نوع لایسنس v3 باید با DeploymentModel نصب هم‌خوان باشد.');
        }
        subjectPayload = buildSubjectPayload(subjects, deploymentModel);
        if ('error' in subjectPayload) throw new Error(subjectPayload.error);
        companyPayload = buildCompanyPayload(companies, true, subjects);
        if ('error' in companyPayload) throw new Error(companyPayload.error);
        const cardinalityError = validateSubjectCompanyCardinality(subjects, companies);
        if (cardinalityError) throw new Error(cardinalityError);
      } else if (companyScoped) {
        companyPayload = buildCompanyPayload(companies);
        if ('error' in companyPayload) throw new Error(companyPayload.error);
      }
      const tokenResponse = await fetch('/api/auth/antiforgery', {
        credentials: 'same-origin', cache: 'no-store',
      });
      if (!tokenResponse.ok) throw responseError(tokenResponse.status, '');
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');

      const payload = {
        ...(!editing ? { customerId, idempotencyKey: idempotencyKeyRef.current } : {}),
        contractId: canReadContracts ? (contractId || null) : (initial?.contractId ?? null),
        installationId: canReadInstallations ? (installationId || null) : (initial?.installationId ?? null),
        licenseNumber: number,
        productCode: product,
        licenseKind,
        maxCompanies: parsedMaxCompanies,
        ...(subjectPayload && 'subjects' in subjectPayload
          ? { formatVersion: 3, subjects: subjectPayload.subjects, companies: companyPayload && 'companies' in companyPayload ? companyPayload.companies : [] }
          : companyPayload && 'companies' in companyPayload ? { companies: companyPayload.companies } : { subsystems }),
        graceDays: subjectScoped ? 0 : parsedGraceDays,
        validFromUtc: asUtcDate(validFromUtc),
        validUntilUtc: validUntilUtc ? asUtcDate(validUntilUtc) : null,
        ...(editing && limitChangeReason.trim() ? { limitChangeReason: limitChangeReason.trim() } : {}),
        ...(editing ? { rowVersion: initial?.rowVersion ?? '' } : {}),
        ...(editing && setupId ? { setupId } : {}),
      };
      const response = await fetch(editing ? `/api/vendor/licenses/${initial!.id}` : '/api/vendor/licenses/', {
        method: editing ? 'PUT' : 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': tokenBody.requestToken },
        body: JSON.stringify(payload),
      });
      if (!response.ok) {
        let code = '';
        try {
          const body = await response.json() as ApiError;
          code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        } catch {
          // Keep the public error generic when the response is not JSON.
        }
        failureCode = code;
        throw responseError(response.status, code);
      }
      saved = await savedRecordFrom(response);
      succeeded = true;
    } catch (reason) {
      // A key reused with a diverged payload must not poison the next attempt: mint a fresh key.
      if (failureCode === 'idempotency_key_mismatch') idempotencyKeyRef.current = newIdempotencyKey();
      setError(reason instanceof Error ? reason.message : 'ذخیره اطلاعات لایسنس ناموفق بود.');
    } finally {
      release();
    }
    if (succeeded) onSaved(saved);
  }

  const currentRelationsCannotBeChanged = editing && ((!canReadContracts && Boolean(initial?.contractId)) || (!canReadInstallations && Boolean(initial?.installationId)));
  return <Card aria-labelledby="license-form-title" dir="rtl">
    <CardHeader className="border-b">
      <CardTitle id="license-form-title">{editing ? 'ویرایش لایسنس پیش‌نویس' : 'ثبت لایسنس جدید'}</CardTitle>
      <CardDescription>
        این فرم فقط metadata لایسنس را ثبت می‌کند و به‌معنی صدور فایل امضاشده یا فعال‌سازی در برنامه مشتری نیست.
        {editing ? ' فقط پیش‌نویس قابل ویرایش است.' : ' لایسنس جدید در وضعیت پیش‌نویس ثبت می‌شود.'}
      </CardDescription>
    </CardHeader>
    <CardContent className="pt-4">
      <form className="space-y-4" onSubmit={submit}
        onInput={() => setTouched(true)} onChange={() => setTouched(true)}>
        {!editable && <p role="alert" className="text-sm text-destructive">فقط لایسنس پیش‌نویس قابل ویرایش است؛ برای تغییر این رکورد از گردش‌کار مجاز استفاده کنید.</p>}
        {editing || fixed ? (
          <div className="grid gap-2">
            <span className="text-sm font-semibold">مشتری مرتبط</span>
            <p className="rounded-md border border-input bg-muted/40 px-3 py-2 text-sm" dir="auto">{fixed ? fixedCustomer?.label : (customerLabel || `شناسه مشتری: ${initial?.customerId}`)}</p>
          </div>
        ) : (
          <div className="space-y-2">
            <ManagedSelect name="license-customer" label="مشتری تجاری" options={customerSelectOptions} value={customerId}
              onValueChange={changeCustomer} required disabled={busy || customerLoading || !canReadCustomers || !editable}
              hint={customerLoading ? 'در حال دریافت مشتریان…' : `مجموع مشتریان: ${customerPages.totalCount}`}
              {...(!canReadCustomers ? { error: 'برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.' } : customerError ? { error: customerError } : {})} />
            {canReadCustomers && (customerPages.hasPreviousPage || customerPages.hasNextPage) && (
              <div className="flex flex-wrap items-center gap-2">
                <Button type="button" size="sm" variant="outline" disabled={busy || customerLoading || !customerPages.hasPreviousPage}
                  onClick={() => { setSelectedCustomerOption(customerSelectOptions.find(option => option.value === customerId) ?? null); setCustomerPage(page => Math.max(1, page - 1)); }}>مشتریان قبلی</Button>
                <span className="text-xs text-muted-foreground">صفحه {customerPage}</span>
                <Button type="button" size="sm" variant="outline" disabled={busy || customerLoading || !customerPages.hasNextPage}
                  onClick={() => { setSelectedCustomerOption(customerSelectOptions.find(option => option.value === customerId) ?? null); setCustomerPage(page => page + 1); }}>مشتریان بعدی</Button>
              </div>
            )}
          </div>
        )}

        <div className="grid gap-4 md:grid-cols-2">
          <div className="space-y-2">
            <label htmlFor="license-number" className="text-sm font-medium">شماره لایسنس</label>
            <input id="license-number" maxLength={64} autoComplete="off" dir="ltr"
              aria-describedby={!editing ? 'license-number-hint' : 'license-number-fixed-hint'}
              className="h-10 w-full rounded-md border border-input bg-background px-3 text-left outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
              value={licenseNumber} disabled />
            {!editing
              ? <p id="license-number-hint" className="text-xs leading-6 text-muted-foreground">
                  به‌صورت خودکار، یکتا و مقاوم در برابر تداخل (Collision) ساخته می‌شود؛ مثلاً LIC-0001. شماره در مراحل بعدی ثابت می‌ماند.
                </p>
              : <p id="license-number-fixed-hint" className="text-xs leading-6 text-muted-foreground">
                  شماره لایسنس پس از ثبت توسط سرور تعیین می‌شود و در این فرم فقط‌خواندنی است.
                </p>}
          </div>
          <div className="space-y-2">
            {editing ? (
              // Known products stay read-only; a stored code that has left the catalog gets a
              // repair path — the operator picks a catalog replacement, which PUT then submits.
              licenseDefaults && !licenseDefaults.products.some(item => item.code === initial?.productCode) ? (
                <ManagedSelect name="license-product" label="کد محصول" options={productSelectOptions}
                  value={productCode} onValueChange={setProductCode} required disabled={busy || !editable}
                  error="کد محصول ذخیره‌شده دیگر در کاتالوگ محصولات نیست؛ برای ذخیره تغییرات، یک محصول معتبر جایگزین انتخاب کنید." />
              ) : (
                <>
                  <label htmlFor="license-product" className="text-sm font-medium">کد محصول</label>
                  <p id="license-product" dir="ltr"
                    className="rounded-md border border-input bg-muted/40 px-3 py-2 text-left text-sm">{initial?.productCode}</p>
                  <p className="text-xs leading-6 text-muted-foreground">کد محصول پس از ثبت تغییر نمی‌کند و فقط از کاتالوگ محصولات سیستم پذیرفته می‌شود.</p>
                </>
              )
            ) : (
              <ManagedSelect name="license-product" label="کد محصول" options={productSelectOptions} value={productCode}
                onValueChange={setProductCode} required disabled={busy || !editable || !licenseDefaults}
                {...(defaultsError
                  ? { error: defaultsError }
                  : { hint: licenseDefaults
                      ? 'به‌صورت خودکار از تاریخچه مشتری/قرارداد و کاتالوگ محصولات استخراج شد.'
                      : 'در حال دریافت کاتالوگ محصولات…' })} />
            )}
          </div>
          <div className="space-y-2">
            <label htmlFor="license-kind" className="text-sm font-medium vw-required">نوع لایسنس</label>
            <select id="license-kind" value={licenseKind} aria-describedby="license-kind-hint"
              onChange={event => {
                const nextKind = event.target.value;
                setLicenseKind(nextKind);
                if (nextKind === 'perpetual') setValidUntilUtc('');
              }}
              disabled={busy || !editable || subjectScoped}
              className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50">
              <option value="term">مدت‌دار</option>
              <option value="perpetual">دائمی</option>
            </select>
            <p id="license-kind-hint" className="text-xs leading-6 text-muted-foreground">
              {subjectScoped ? 'در v3 نوع لایسنس از DeploymentModel نصب تعیین می‌شود: Dedicated دائمی و Cloud مدت‌دار است.' :
                'دائمی: بدون تاریخ پایان؛ پشتیبانی جداگانه و به‌ازای نصب تعریف می‌شود. مدت‌دار: تاریخ پایان اعتبار الزامی است و پس از آن مهلت ارفاق اعمال می‌شود.'}
            </p>
          </div>
          <div className="space-y-2">
            <label htmlFor="license-max-companies" className={'text-sm font-medium' + (editing ? '' : ' vw-required')}>{editing ? 'حداکثر شرکت (اختیاری)' : 'حداکثر شرکت'}</label>
            <input id="license-max-companies" type="number" min={1}
              max={editing ? undefined : activePlan?.maxCompaniesCeiling}
              step={1} inputMode="numeric" required={!editing || subjectScoped}
              aria-describedby={!editing && activePlan ? 'license-max-companies-plan' : undefined}
              className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
              value={maxCompanies} onChange={event => setMaxCompanies(event.target.value)} disabled={busy || !editable} />
            {!editing && activePlan && <p id="license-max-companies-plan" className="text-xs leading-6 text-muted-foreground">
              مقدار اولیه از پلن «{activePlan.label}» ({activePlan.defaultMaxCompanies}) آمده است؛ سقف مجاز {activePlan.maxCompaniesCeiling} شرکت است.
            </p>}
          </div>
          <div className="space-y-2">
            <label htmlFor="license-grace-days" className="text-sm font-medium">مهلت ارفاق (روز، حداکثر ۹۰)</label>
            <input id="license-grace-days" type="number" min={0} max={90} step={1} inputMode="numeric"
              className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
              value={graceDays} onChange={event => setGraceDays(event.target.value)} disabled={busy || !editable || subjectScoped} />
          </div>
          <fieldset className="space-y-2 rounded-md border border-input p-3 md:col-span-2">
            <legend className="px-1 text-sm font-medium">مدل مجوزدهی</legend>
            <div className="flex flex-wrap gap-4 text-sm">
              <label className="flex items-center gap-2">
                <input type="radio" name="license-scope" checked={!companyScoped && !subjectScoped}
                  onChange={() => { setCompanyScoped(false); setSubjectScoped(false); }}
                  disabled={busy || !editable || companyScopedLocked || subjectScopedLocked} />
                <span>سطح نصب (زیرسیستم‌ها، نسخه قدیمی)</span>
              </label>
              <label className="flex items-center gap-2">
                <input type="radio" name="license-scope" checked={companyScoped}
                  onChange={() => { setCompanyScoped(true); setSubjectScoped(false); }}
                  disabled={busy || !editable || companyScopedLocked || subjectScopedLocked} />
                <span>شرکت‌محور (v2)</span>
              </label>
              <label className="flex items-center gap-2">
                <input type="radio" name="license-scope" checked={subjectScoped}
                  onChange={() => { setSubjectScoped(true); setCompanyScoped(false); }}
                  disabled={busy || !editable || companyScopedLocked || subjectScopedLocked} />
                <span>Subjectمحور (v3)</span>
              </label>
            </div>
            {companyScopedLocked && <p className="text-xs text-muted-foreground">این لایسنس شرکت‌محور است و به مدل قدیمی برنمی‌گردد.</p>}
            {subjectScopedLocked && <p className="text-xs text-muted-foreground">این لایسنس Subjectمحور v3 است و مدل آن تغییرناپذیر است.</p>}
            {subjectScoped && <p className="text-xs leading-6 text-muted-foreground">صدور v3 تا تأیید آماده‌بودن Enforcement مشتری با کد customer_enforcement_not_ready مسدود است.</p>}
          </fieldset>
          {limitReasonNeeded && (
            <div className="space-y-2 md:col-span-2">
              <label htmlFor="limit-change-reason" className="text-sm font-medium vw-required">دلیل تغییر سقف (الزامی)</label>
              <input id="limit-change-reason" required maxLength={200} autoComplete="off"
                aria-describedby="limit-change-reason-hint"
                className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
                value={limitChangeReason} onChange={event => setLimitChangeReason(event.target.value)}
                disabled={busy || !editable} />
              <p id="limit-change-reason-hint" className="text-xs leading-6 text-muted-foreground">
                تغییر حداکثر شرکت یا سقف کاربران شرکت‌ها بدون دلیل پذیرفته نمی‌شود؛ دلیل به‌همراه مقدار قبلی و جدید در Audit ثبت می‌شود.
              </p>
            </div>
          )}
          {!editable && initial?.companies && !subjectScoped ? <div className="md:col-span-2"><CompanyEntitlementsReadOnly companies={initial.companies} /></div>
          : subjectScoped ? <SubjectEntitlementsEditor customerId={customerId} subjects={subjects} companies={companies}
              onSubjectsChange={next => { setTouched(true); setSubjects(next); }}
              onCompaniesChange={next => { setTouched(true); setCompanies(next); }}
              deploymentModel={deploymentModel} disabled={busy || !editable}
              maxCompanies={maxCompanies.trim() && Number.isInteger(Number(maxCompanies)) ? Number(maxCompanies) : null}
              defaultMaxUsers={activePlan?.defaultMaxUsers ?? 1}
              onValidityChange={dateValidity('license-subject-dates')} />
          : companyScoped ? <CompanyEntitlementsEditor companies={companies} onChange={next => { setTouched(true); setCompanies(next); }}
              disabled={busy || !editable} maxCompanies={maxCompanies.trim() && Number.isInteger(Number(maxCompanies)) ? Number(maxCompanies) : null}
              defaultMaxUsers={activePlan?.defaultMaxUsers ?? 1}
              addDisabled={!editing && licenseDefaults === null} />
          : <div className="md:col-span-2 space-y-3">
            <LicenseSubsystemSelector selected={subsystems}
              onChange={next => { setTouched(true); setSubsystems(next); }}
              disabled={busy || !editable} />
            {subsystems.includes('TRADE_IMPORT') && (
              <p role="status" className="rounded-lg border border-amber-300/70 bg-amber-50 px-3 py-2 text-xs leading-6 text-amber-800">
                {TRADE_COMPANY_SCOPE_MESSAGE}
              </p>
            )}
          </div>}
          <div className="space-y-2">
            <label htmlFor="license-valid-from" className="text-sm font-medium vw-required">تاریخ شروع اعتبار</label>
            <JalaliDateField id="license-valid-from" required
              value={validFromUtc} onChange={value => { setTouched(true); setValidFromUtc(value); }} onValidityChange={dateValidity('from')} disabled={busy || !editable} />
          </div>
          <div className="space-y-2">
            <label htmlFor="license-valid-until" className="text-sm font-medium">
              {licenseKind === 'term' ? 'تاریخ پایان اعتبار (الزامی)' : 'تاریخ پایان اعتبار (برای لایسنس دائمی استفاده نمی‌شود)'}
            </label>
            <JalaliDateField id="license-valid-until" min={validFromUtc || undefined} required={licenseKind === 'term'}
              value={validUntilUtc} onChange={value => { setTouched(true); setValidUntilUtc(value); }} onValidityChange={dateValidity('until')}
              disabled={busy || !editable || licenseKind === 'perpetual'} />
          </div>
          <div className="space-y-2">
            <ManagedSelect name="license-contract" label="قرارداد مرتبط (اختیاری)" options={contractSelectOptions} value={contractId}
              onValueChange={value => {
                setContractId(value);
                setContractTouched(true);
                setSelectedContractOption(contractSelectOptions.find(option => option.value === value) ?? null);
              }}
              disabled={busy || !editable || contractLoading || !canReadContracts}
              hint={!canReadContracts ? 'مجوز مشاهده قراردادها ندارید؛ رابطه فعلی بدون تغییر حفظ می‌شود.' :
                contractLoading ? 'در حال دریافت قراردادهای این مشتری…' : `قراردادهای مشتری: ${contractPages.totalCount}`}
              {...(contractError ? { error: contractError } : {})} />
            {canReadContracts && (contractPages.hasPreviousPage || contractPages.hasNextPage) && (
              <div className="flex flex-wrap items-center gap-2">
                <Button type="button" size="sm" variant="outline" disabled={busy || contractLoading || !contractPages.hasPreviousPage}
                  onClick={() => { setSelectedContractOption(contractSelectOptions.find(option => option.value === contractId) ?? null); setContractPage(page => Math.max(1, page - 1)); }}>قراردادهای قبلی</Button>
                <span className="text-xs text-muted-foreground">صفحه {contractPage}</span>
                <Button type="button" size="sm" variant="outline" disabled={busy || contractLoading || !contractPages.hasNextPage}
                  onClick={() => { setSelectedContractOption(contractSelectOptions.find(option => option.value === contractId) ?? null); setContractPage(page => page + 1); }}>قراردادهای بعدی</Button>
              </div>
            )}
          </div>
          <div className="space-y-2">
            <ManagedSelect name="license-installation" label={subjectScoped ? 'نصب مرتبط (الزامی در v3)' : 'نصب مرتبط (اختیاری)'}
              options={installationSelectOptions} value={installationId} required={subjectScoped}
              onValueChange={value => {
                setInstallationId(value);
                installationDecided.current = true;
                setInstallationTouched(true);
                setSelectedInstallationOption(installationSelectOptions.find(option => option.value === value) ?? null);
              }}
              disabled={busy || !editable || installationLoading || !canReadInstallations}
              hint={!canReadInstallations ? 'مجوز مشاهده نصب‌ها ندارید؛ رابطه فعلی بدون تغییر حفظ می‌شود.' :
                installationLoading ? 'در حال دریافت نصب‌های این مشتری…' : `نصب‌های مشتری: ${installationPages.totalCount}`}
              {...(installationError ? { error: installationError } : {})} />
            {canReadInstallations && (installationPages.hasPreviousPage || installationPages.hasNextPage) && (
              <div className="flex flex-wrap items-center gap-2">
                <Button type="button" size="sm" variant="outline" disabled={busy || installationLoading || !installationPages.hasPreviousPage}
                  onClick={() => { setSelectedInstallationOption(installationSelectOptions.find(option => option.value === installationId) ?? null); setInstallationPage(page => Math.max(1, page - 1)); }}>نصب‌های قبلی</Button>
                <span className="text-xs text-muted-foreground">صفحه {installationPage}</span>
                <Button type="button" size="sm" variant="outline" disabled={busy || installationLoading || !installationPages.hasNextPage}
                  onClick={() => { setSelectedInstallationOption(installationSelectOptions.find(option => option.value === installationId) ?? null); setInstallationPage(page => page + 1); }}>نصب‌های بعدی</Button>
              </div>
            )}
          </div>
        </div>

        {currentRelationsCannotBeChanged && <p className="text-xs leading-6 text-muted-foreground">به‌دلیل نبود مجوز مشاهده یکی از فهرست‌های مرتبط، شناسه رابطه موجود در درخواست حفظ می‌شود و قابل تغییر نیست.</p>}
        {error && <p role="alert" className="text-sm leading-6 text-destructive">{error}</p>}
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={busy || !editable || hasInvalidDate || (editing && !licenseNumber.trim()) || !productCode.trim() ||
            !isValidDateOnly(validFromUtc) || Boolean(validUntilUtc && (!isValidDateOnly(validUntilUtc) || validUntilUtc < validFromUtc)) ||
            (!editing && (!licenseDefaults || Boolean(defaultsError))) ||
            (limitReasonNeeded && !limitChangeReason.trim()) ||
            (!editing && !fixed && (!customerId || !canReadCustomers || customerLoading || Boolean(customerError)))}>
            {busy ? 'در حال ذخیره…' : editing ? 'ذخیره تغییرات' : (createLabel ?? 'ثبت لایسنس پیش‌نویس')}
          </Button>
          <Button type="button" variant="outline" onClick={onCancel} disabled={busy}>انصراف</Button>
        </div>
      </form>
    </CardContent>
  </Card>;
}
