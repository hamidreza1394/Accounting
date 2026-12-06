import { useEffect, useState, type FormEvent } from 'react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { ManagedSelect, type SelectOption } from '@/components/forms/managed-select';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { todayUtcIso, utcInstantToIsoDate } from '@/lib/jalali';
import { savedRecordFrom, type SavedRecord } from '@/lib/vendorApi';
import { SUBSYSTEM_CATALOG } from '@/lib/subsystemCatalog';
import {
  CompanyEntitlementsEditor, CompanyEntitlementsReadOnly, buildCompanyPayload, companiesFromResponse,
  type CompanyDraft, type CompanyEntitlementResponse,
} from './CompanyEntitlementsEditor';

export type LicenseDraft = {
  id?: string;
  customerId: string;
  contractId: string | null;
  installationId: string | null;
  licenseNumber: string;
  productCode: string;
  licenseKind?: string;
  maxCompanies?: number | null;
  /** License-level user limit seeded from the product plan; changes need a dedicated permission. */
  maxUsers?: number | null;
  subsystems?: string[];
  /** null/undefined means a legacy v1 license. */
  companies?: CompanyEntitlementResponse[] | null;
  graceDays?: number;
  lastIssuedSequence?: number;
  internalNotes?: string | null;
  validFromUtc: string;
  validUntilUtc: string;
  status?: string;
  rowVersion?: string;
};

type ProductCatalogEntry = {
  code: string;
  title: string;
  includedSubsystems: string[];
  defaultMaxCompanies: number;
  maxCompaniesCeiling: number;
  defaultMaxUsers: number;
  maxUsersCeiling: number;
  isDefault: boolean;
  companyModuleCode: string | null;
};

type LicenseFormProps = {
  initial?: LicenseDraft;
  canReadCustomers: boolean;
  canReadContracts: boolean;
  canReadInstallations: boolean;
  onCancel: () => void;
  /** Receives `{ id, rowVersion }` from the server response when available. */
  onSaved: (saved?: SavedRecord) => void;
  /** Creates the license for this known customer without loading the customer list (setup wizard). */
  fixedCustomer?: { id: string; label: string };
  /** Pre-selected optional references for a new license (setup wizard). */
  initialContractId?: string | null;
  initialInstallationId?: string | null;
  createLabel?: string;
  /**
   * Whether the operator may change the plan limits (company capacity / user limit). The server
   * re-checks the permission and the mandatory reason on every submission; this only shapes the UI.
   */
  canManageLimits?: boolean;
  /** Restores an unsaved create draft (setup wizard step navigation, Phase 2). */
  initialDraft?: LicenseFormDraft;
  /** Publishes every create-field change so the wizard can restore the draft later. */
  onDraftChange?: (draft: LicenseFormDraft) => void;
};

/**
 * Unsaved step-3 create state kept by the setup wizard: the form remounts on every step change, so
 * the wizard feeds this back as `initialDraft` to keep the operator's selections across all steps.
 * Edit flows never use it: an existing license is loaded from the server.
 */
export type LicenseFormDraft = {
  contractId: string | null;
  installationId: string | null;
  productCode: string;
  licenseKind: string;
  maxCompanies: string;
  maxUsers: string;
  subsystems: string[];
  companyScoped: boolean;
  companies: CompanyDraft[];
  graceDays: string;
  internalNotes: string;
  validFromUtc: string;
  validUntilUtc: string;
};

type Customer = { id: string; customerNumber: string; displayName: string };
type Contract = { id: string; customerId: string; contractNumber: string; status: string };
type Installation = { id: string; customerId: string; installationCode: string; name: string; status: string };
type PageResponse<T> = {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
};
type ApiError = { error?: string; message?: string };

const noContract: SelectOption = { value: '', label: 'بدون قرارداد' };
const noInstallation: SelectOption = { value: '', label: 'بدون نصب مشخص' };

/**
 * The six commercial subsystems; selections are always explicit (nothing pre-selected).
 * The legacy `finance` code is shown only when an existing license still carries it and stays
 * read-only; the server-side catalog re-validates every submitted code.
 */
const purchaseSubsystemOptions = SUBSYSTEM_CATALOG.filter(entry => !entry.legacy && entry.code !== 'TRADE_IMPORT')
  .map(entry => ({ code: entry.code, label: entry.label, description: entry.description }));
const legacyFinanceCode = 'finance';
const allowedSubsystemCodes = new Set<string>([
  ...purchaseSubsystemOptions.map(option => option.code),
  legacyFinanceCode,
]);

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
  if (status === 403) return 'حساب شما مجوز لازم برای این عملیات را ندارد؛ تغییر سقف شرکت/کاربر به مجوز جداگانه‌ای نیاز دارد.';
  if (status === 400 && code === 'invalid_license') return 'کد محصول، نوع لایسنس یا بازه اعتبار معتبر نیست.';
  if (status === 400 && code === 'customer_not_found') return 'مشتری انتخاب‌شده وجود ندارد یا در دسترس نیست.';
  if (status === 400 && code === 'contract_customer_mismatch') return 'قرارداد انتخاب‌شده متعلق به مشتری انتخاب‌شده نیست.';
  if (status === 400 && code === 'installation_customer_mismatch') return 'نصب انتخاب‌شده متعلق به مشتری انتخاب‌شده نیست.';
  if (status === 400 && code === 'invalid_row_version') return 'نسخه اطلاعات برای ویرایش معتبر نیست؛ فهرست را تازه‌سازی کنید.';
  if (status === 400 && code === 'invalid_company_entitlements') return 'مجوزهای شرکت‌ها معتبر نیست؛ شناسه توصیفی، ماژول‌ها، حداکثر کاربر و قابلیت‌ها را بررسی کنید.';
  if (status === 400 && code === 'product_code_unknown') return 'کد محصول باید یکی از محصولات واقعی کاتالوگ باشد؛ از فهرست محصول انتخاب کنید.';
  if (status === 400 && code === 'plan_limit_exceeded') return 'سقف درخواستی از سیاست پلن محصول بیشتر است؛ مقدار را در چارچوب سقف مجاز وارد کنید.';
  if (status === 400 && code === 'limits_change_reason_required') return 'برای تغییر سقف شرکت یا کاربران، ثبت دلیل تغییر الزامی است.';
  if (status === 400 && code === 'limits_change_reason_too_long') return 'دلیل تغییر سقف‌ها حداکثر ۲۰۰ نویسه است.';
  if (status === 400 && code === 'company_entitlements_too_large') return 'حجم مجوزهای شرکت‌ها بیش از حد مجاز است؛ تعداد شرکت‌ها یا قابلیت‌ها را کم کنید.';
  if (status === 400 && code === 'company_reference_not_assignable') return 'شناسه مرجع یکی از شرکت‌ها معتبر یا قابل‌انتساب نیست؛ فهرست را تازه‌سازی کنید.';
  if (status === 400 && code === 'company_entitlements_required') return 'این لایسنس شرکت‌محور است و باید فهرست شرکت‌ها را بفرستید.';
  if (status === 400 && code === 'subsystems_not_allowed_for_company_license') return 'در لایسنس شرکت‌محور زیرسیستم‌های سطح نصب مجاز نیست.';
  if (status === 409 && code === 'number_sequence_exhausted') return 'ظرفیت شماره‌گذاری خودکار تمام شده است؛ بعداً دوباره تلاش کنید یا با پشتیبانی تماس بگیرید.';
  if (status === 409 && code === 'license_number_exists') return 'این شماره لایسنس قبلاً ثبت شده است.';
  if (status === 409 && code === 'stale_row_version') return 'لایسنس تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.';
  if (status === 409 && code === 'license_not_editable_after_draft') return 'لایسنس از وضعیت پیش‌نویس خارج شده و دیگر قابل ویرایش نیست.';
  if (status === 429) return 'تعداد درخواست‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  if (status >= 500) return 'خطای داخلی سامانه رخ داد. جزئیات حساس نمایش داده نمی‌شود.';
  return 'ذخیره اطلاعات لایسنس ناموفق بود؛ دوباره تلاش کنید.';
}

function responseError(status: number, code: string) {
  return new Error(errorMessage(status, code));
}

export function LicenseForm({
  initial, canReadCustomers, canReadContracts, canReadInstallations, onCancel, onSaved,
  fixedCustomer, initialContractId, initialInstallationId, createLabel, canManageLimits = true,
  initialDraft, onDraftChange,
}: LicenseFormProps) {
  const { hasInvalidDate, bind: dateValidity } = useDateFieldValidity();
  const editing = Boolean(initial?.id);
  const fixed = !editing && Boolean(fixedCustomer);
  const editable = !editing || initial?.status === 'Draft';
  const [customerId, setCustomerId] = useState(initial?.customerId ?? fixedCustomer?.id ?? '');
  const [customerOptions, setCustomerOptions] = useState<SelectOption[]>([]);
  const [selectedCustomerOption, setSelectedCustomerOption] = useState<SelectOption | null>(null);
  const [customerPage, setCustomerPage] = useState(1);
  const [customerPages, setCustomerPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [customerLoading, setCustomerLoading] = useState(false);
  const [customerError, setCustomerError] = useState('');
  const [customerLabel, setCustomerLabel] = useState('');

  const [contractId, setContractId] = useState(initial?.contractId ?? (editing ? '' : initialContractId ?? ''));
  const [contractOptions, setContractOptions] = useState<SelectOption[]>([noContract]);
  const [selectedContractOption, setSelectedContractOption] = useState<SelectOption | null>(
    initial?.contractId ? { value: initial.contractId, label: `قرارداد فعلی (${initial.contractId})` } : null,
  );
  const [contractPage, setContractPage] = useState(1);
  const [contractPages, setContractPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [contractLoading, setContractLoading] = useState(false);
  const [contractError, setContractError] = useState('');

  const [installationId, setInstallationId] = useState(initial?.installationId ?? (editing ? '' : initialInstallationId ?? ''));
  const [installationOptions, setInstallationOptions] = useState<SelectOption[]>([noInstallation]);
  const [selectedInstallationOption, setSelectedInstallationOption] = useState<SelectOption | null>(
    initial?.installationId ? { value: initial.installationId, label: `نصب فعلی (${initial.installationId})` } : null,
  );
  const [installationPage, setInstallationPage] = useState(1);
  const [installationPages, setInstallationPages] = useState({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
  const [installationLoading, setInstallationLoading] = useState(false);
  const [installationError, setInstallationError] = useState('');

  // The license number is always generated by the backend (LIC-#### with unique-index arbitration).
  // Create sends no number at all; edit keeps the stored value read-only.
  const [licenseNumber] = useState(initial?.licenseNumber ?? '');
  const [productCode, setProductCode] = useState(initial?.productCode ?? initialDraft?.productCode ?? '');
  const [productCatalog, setProductCatalog] = useState<ProductCatalogEntry[] | null>(null);
  const [productCatalogError, setProductCatalogError] = useState('');
  const [licenseKind, setLicenseKind] = useState(initial?.licenseKind ?? initialDraft?.licenseKind ?? 'term');
  const [maxCompanies, setMaxCompanies] = useState(initial?.maxCompanies == null
    ? (initialDraft?.maxCompanies ?? '') : String(initial.maxCompanies));
  const [maxUsers, setMaxUsers] = useState(initial?.maxUsers == null
    ? (initialDraft?.maxUsers ?? '') : String(initial.maxUsers));
  const [limitsChangeReason, setLimitsChangeReason] = useState('');
  const [internalNotes, setInternalNotes] = useState(initial?.internalNotes ?? initialDraft?.internalNotes ?? '');
  const [subsystems, setSubsystems] = useState<string[]>([...(initial?.subsystems ?? initialDraft?.subsystems ?? [])]);
  const companyScopedLocked = Boolean(initial?.companies);
  const [companyScoped, setCompanyScoped] = useState(
    companyScopedLocked || (!editing && Boolean(initialDraft?.companyScoped)));
  const [companies, setCompanies] = useState<CompanyDraft[]>(() => initial?.companies
    ? companiesFromResponse(initial.companies, (() => { let i = 0; return () => `saved-company-${++i}`; })())
    : (!editing && initialDraft ? initialDraft.companies : []));
  const [graceDays, setGraceDays] = useState(String(initial?.graceDays ?? initialDraft?.graceDays ?? 30));
  const [validFromUtc, setValidFromUtc] = useState(
    initial?.validFromUtc ? utcInstantToIsoDate(initial.validFromUtc) : initialDraft?.validFromUtc ?? todayUtcIso());
  const [validUntilUtc, setValidUntilUtc] = useState(
    initial?.validUntilUtc ? utcInstantToIsoDate(initial.validUntilUtc) : initialDraft?.validUntilUtc ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  // Server-owned product catalog + plan policy: the form never invents a product code and seeds the
  // plan defaults (company capacity / user limit) from the chosen product. An empty catalog means no
  // valid product exists — the precise error is shown and nothing is fabricated.
  useEffect(() => {
    if (!editable) return;
    let active = true;
    setProductCatalogError('');
    fetch('/api/vendor/licenses/product-catalog', {
      credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw responseError(response.status, '');
      const body = await response.json() as { products?: ProductCatalogEntry[] };
      const products = Array.isArray(body.products) ? body.products
        .filter(item => item && typeof item.code === 'string' && typeof item.defaultMaxCompanies === 'number') : [];
      if (!active) return;
      if (products.length === 0) {
        setProductCatalogError('کاتالوگ محصول خالی است؛ بدون محصول معتبر امکان ثبت لایسنس نیست. با مدیر سامانه تماس بگیرید.');
        setProductCatalog([]);
        return;
      }
      setProductCatalog(products);
      if (!editing) {
        const fallback = products.find(item => item.isDefault) ?? products[0]!;
        setProductCode(current => current || fallback.code);
        setMaxCompanies(current => current || String(fallback.defaultMaxCompanies));
        setMaxUsers(current => current || String(fallback.defaultMaxUsers));
      }
    }).catch(reason => {
      if (active) {
        setProductCatalog([]);
        setProductCatalogError(reason instanceof Error ? reason.message : 'دریافت کاتالوگ محصول ناموفق بود؛ بدون کاتالوگ ثبت لایسنس ممکن نیست.');
      }
    });
    return () => { active = false; };
  }, [editing, editable]);

  const selectedProduct = productCatalog?.find(item => item.code === productCode) ?? null;
  // True when an operator with the limits permission is about to change a protected plan value; the
  // reason field then becomes mandatory (mirrored server-side on every submission).
  const limitsChangedFromInitial =
    (maxCompanies.trim() ? Number(maxCompanies) : null) !== (initial?.maxCompanies ?? null) ||
    (maxUsers.trim() ? Number(maxUsers) : null) !== (initial?.maxUsers ?? null);

  function changeProduct(nextCode: string) {
    setProductCode(nextCode);
    setError('');
    // A product switch re-seeds the plan defaults; a later operator edit always wins.
    const product = productCatalog?.find(item => item.code === nextCode);
    if (product && !editing) {
      setMaxCompanies(String(product.defaultMaxCompanies));
      setMaxUsers(String(product.defaultMaxUsers));
    }
  }

  // Publish the unsaved create draft so the setup wizard can restore it across step changes.
  useEffect(() => {
    if (editing || !onDraftChange) return;
    onDraftChange({
      contractId: contractId || null,
      installationId: installationId || null,
      productCode, licenseKind, maxCompanies, maxUsers,
      subsystems: [...subsystems], companyScoped, companies,
      graceDays, internalNotes, validFromUtc, validUntilUtc,
    });
  }, [editing, onDraftChange, contractId, installationId, productCode, licenseKind, maxCompanies,
    maxUsers, subsystems, companyScoped, companies, graceDays, internalNotes, validFromUtc, validUntilUtc]);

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
      setInstallationOptions([noInstallation, ...page.items.filter(item => item.customerId === customerId)
        .map(item => ({ value: item.id, label: `${item.installationCode} — ${item.name} (${item.status})` }))]);
      setInstallationPages({ hasPreviousPage: page.hasPreviousPage, hasNextPage: page.hasNextPage, totalCount: page.totalCount });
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
      if (active) setSelectedInstallationOption({
        value: installation.id, label: `${installation.installationCode} — ${installation.name} (${installation.status})`,
      });
    }).catch(() => {
      if (active) setSelectedInstallationOption({ value: initial.installationId!, label: `نصب فعلی (${initial.installationId})` });
    });
    return () => { active = false; };
  }, [canReadInstallations, editing, initial?.customerId, initial?.installationId]);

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
    setSelectedInstallationOption(null);
    setInstallationPage(1);
    setInstallationPages({ hasPreviousPage: false, hasNextPage: false, totalCount: 0 });
    setError('');
  }

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy || !editable || hasInvalidDate) return;
    setBusy(true);
    setError('');
    let saved: SavedRecord | undefined;
    let succeeded = false;
    try {
      const product = productCode.trim();
      if (!editing && !fixed && (!canReadCustomers || !customerId)) {
        throw new Error('برای ثبت لایسنس باید مجوز مشاهده مشتریان و یک مشتری معتبر داشته باشید.');
      }
      if (!editing && !product) {
        throw new Error('کد محصول به‌صورت خودکار از کاتالوگ قرار می‌گیرد؛ تا بارگذاری کاتالوگ امکان ثبت نیست.');
      }
      const parsedMaxCompanies = maxCompanies.trim() ? Number(maxCompanies) : null;
      const parsedMaxUsers = maxUsers.trim() ? Number(maxUsers) : null;
      const parsedGraceDays = Number(graceDays);
      if (!editing && parsedMaxCompanies === null) {
        throw new Error('حداکثر شرکت از پلن محصول پر می‌شود؛ مقدار معتبر لازم است (حداقل ۱).');
      }
      if (parsedMaxUsers !== null && (!Number.isInteger(parsedMaxUsers) || parsedMaxUsers < 1)) {
        throw new Error('حداکثر کاربران باید عدد صحیح مثبت باشد.');
      }
      // A protected limit change needs the dedicated permission (UI hint) and a mandatory reason;
      // the server re-validates both on every submission.
      const limitsChanged = (parsedMaxCompanies !== null && parsedMaxCompanies !== initial?.maxCompanies) ||
        (parsedMaxUsers !== null && parsedMaxUsers !== (initial?.maxUsers ?? null));
      const reasonTrimmed = limitsChangeReason.trim();
      if (editing && limitsChanged) {
        if (!canManageLimits) {
          throw new Error('تغییر سقف شرکت/کاربر به مجوز جداگانه‌ای («مدیریت سقف‌های لایسنس») نیاز دارد.');
        }
        if (!reasonTrimmed) {
          throw new Error('برای تغییر سقف شرکت یا کاربران، ثبت دلیل تغییر الزامی است.');
        }
        if (reasonTrimmed.length > 200) {
          throw new Error('دلیل تغییر سقف‌ها حداکثر ۲۰۰ نویسه است.');
        }
      }
      if ((editing && !licenseNumber) || licenseNumber.length > 64 || !product || product.length > 64 ||
          !['term', 'perpetual'].includes(licenseKind) ||
          !isValidDateOnly(validFromUtc) ||
          (licenseKind === 'term' && (!validUntilUtc || !isValidDateOnly(validUntilUtc))) ||
          (licenseKind === 'perpetual' && Boolean(validUntilUtc)) ||
          (validUntilUtc && validUntilUtc < validFromUtc) ||
          (parsedMaxCompanies !== null && (!Number.isInteger(parsedMaxCompanies) || parsedMaxCompanies < 1)) ||
          !Number.isInteger(parsedGraceDays) || parsedGraceDays < 0 || parsedGraceDays > 90 ||
          (!companyScoped && (subsystems.length === 0 || new Set(subsystems).size !== subsystems.length ||
            subsystems.some(code => !allowedSubsystemCodes.has(code))))) {
        throw new Error('نوع لایسنس، سقف شرکت، زیرسیستم‌ها یا بازه اعتبار معتبر نیست.');
      }
      let companyPayload: ReturnType<typeof buildCompanyPayload> | null = null;
      if (companyScoped) {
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
        ...(!editing ? { customerId } : {}),
        contractId: canReadContracts ? (contractId || null) : (initial?.contractId ?? null),
        installationId: canReadInstallations ? (installationId || null) : (initial?.installationId ?? null),
        // Create sends no license number: the backend generates a unique LIC-#### value. Edit keeps
        // the stored, server-owned number untouched.
        ...(editing ? { licenseNumber: licenseNumber } : {}),
        productCode: product,
        licenseKind,
        maxCompanies: parsedMaxCompanies,
        maxUsers: parsedMaxUsers,
        ...(editing && limitsChanged ? { limitsChangeReason: reasonTrimmed } : {}),
        ...(companyPayload && 'companies' in companyPayload ? { companies: companyPayload.companies } : { subsystems }),
        graceDays: parsedGraceDays,
        internalNotes: internalNotes.trim() ? internalNotes.trim() : null,
        validFromUtc: asUtcDate(validFromUtc),
        validUntilUtc: validUntilUtc ? asUtcDate(validUntilUtc) : null,
        ...(editing ? { rowVersion: initial?.rowVersion ?? '' } : {}),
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
          code = body.error ?? body.message ?? '';
        } catch {
          // Keep the public error generic when the response is not JSON.
        }
        throw responseError(response.status, code);
      }
      saved = await savedRecordFrom(response);
      succeeded = true;
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'ذخیره اطلاعات لایسنس ناموفق بود.');
    } finally {
      setBusy(false);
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
      <form className="space-y-4" onSubmit={submit}>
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
            <span className="text-sm font-medium">شماره لایسنس</span>
            <p id="license-number" className="rounded-md border border-input bg-muted/40 px-3 py-2 text-sm" dir="ltr">
              {editing ? (licenseNumber || '—') : 'پس از ذخیره به‌صورت خودکار اختصاص می‌یابد'}
            </p>
            <p id="license-number-hint" className="text-xs leading-6 text-muted-foreground">
              این مقدار فقط توسط سرور و به‌صورت خودکار تولید می‌شود (الگوی LIC-0001، یکتا و مقاوم به ثبت هم‌زمان)؛ ورود دستی شماره وجود ندارد.
            </p>
          </div>
          <div className="space-y-2">
            {editing && productCatalog && !productCatalog.some(item => item.code === productCode) ? (
              <>
                <span className="text-sm font-medium vw-required">محصول</span>
                <p className="rounded-md border border-input bg-muted/40 px-3 py-2 text-sm" dir="ltr">{productCode}</p>
                <p className="text-xs leading-6 text-muted-foreground">
                  این کد محصول در کاتالوگ فعلی نیست؛ برای حفظ سازگاری داده‌های قدیمی بدون تغییر نگه داشته می‌شود.
                </p>
              </>
            ) : (
              <ManagedSelect name="license-product" label="محصول" options={productCatalog?.map(item => ({ value: item.code, label: `${item.title} (${item.code})` })) ?? []}
                value={productCode} onValueChange={changeProduct} required
                disabled={busy || !editable || !productCatalog}
                hint={selectedProduct
                  ? `سقف پلن: تا ${selectedProduct.maxCompaniesCeiling.toLocaleString('fa-IR')} شرکت و ${selectedProduct.maxUsersCeiling.toLocaleString('fa-IR')} کاربر`
                  : 'کد محصول از کاتالوگ واقعی سرور انتخاب می‌شود؛ ثبت کد ساختگی امکان‌پذیر نیست.'}
                {...(productCatalogError ? { error: productCatalogError } : {})} />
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
              disabled={busy || !editable}
              className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50">
              <option value="term">مدت‌دار</option>
              <option value="perpetual">دائمی</option>
            </select>
            <p id="license-kind-hint" className="text-xs leading-6 text-muted-foreground">
              دائمی: بدون تاریخ پایان؛ پشتیبانی جداگانه و به‌ازای نصب تعریف می‌شود. مدت‌دار: تاریخ پایان اعتبار الزامی است و پس از آن مهلت ارفاق اعمال می‌شود.
            </p>
          </div>
          <div className="space-y-2">
            <label htmlFor="license-max-companies" className={'text-sm font-medium' + (editing ? '' : ' vw-required')}>حداکثر شرکت</label>
            <input id="license-max-companies" type="number" min={1} step={1} inputMode="numeric" required={!editing}
              aria-describedby="license-max-companies-hint"
              className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
              value={maxCompanies} onChange={event => setMaxCompanies(event.target.value)}
              disabled={busy || !editable || !canManageLimits} />
            <p id="license-max-companies-hint" className="text-xs leading-6 text-muted-foreground">
              {canManageLimits
                ? `مقدار اولیه از پلن محصول است؛ تغییر آن با مجوز «مدیریت سقف‌های لایسنس» و ثبت دلیل انجام می‌شود و در Audit ثبت می‌گردد${selectedProduct ? ` (سقف مجاز: ${selectedProduct.maxCompaniesCeiling.toLocaleString('fa-IR')})` : ''}.`
                : 'تغییر این مقدار به مجوز جداگانهٔ «مدیریت سقف‌های لایسنس» نیاز دارد؛ مقدار فعلی فقط نمایش داده می‌شود.'}
            </p>
          </div>
          <div className="space-y-2">
            <label htmlFor="license-max-users" className="text-sm font-medium">حداکثر کاربران</label>
            <input id="license-max-users" type="number" min={1} step={1} inputMode="numeric"
              aria-describedby="license-max-users-hint"
              className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
              value={maxUsers} onChange={event => setMaxUsers(event.target.value)}
              disabled={busy || !editable || !canManageLimits} />
            <p id="license-max-users-hint" className="text-xs leading-6 text-muted-foreground">
              {canManageLimits
                ? `مقدار اولیه از پلن محصول است؛ در مدل شرکت‌محور، سقف پیش‌فرض هر شرکت همین مقدار است${selectedProduct ? ` (سقف مجاز: ${selectedProduct.maxUsersCeiling.toLocaleString('fa-IR')})` : ''}.`
                : 'تغییر این مقدار به مجوز جداگانهٔ «مدیریت سقف‌های لایسنس» نیاز دارد؛ مقدار فعلی فقط نمایش داده می‌شود.'}
            </p>
          </div>
          {editing && canManageLimits && limitsChangedFromInitial ? (
            <div className="space-y-2 md:col-span-2">
              <label htmlFor="license-limits-reason" className="text-sm font-medium vw-required">دلیل تغییر سقف‌ها</label>
              <input id="license-limits-reason" maxLength={200} autoComplete="off"
                aria-describedby="license-limits-reason-hint"
                className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
                value={limitsChangeReason} onChange={event => setLimitsChangeReason(event.target.value)} disabled={busy || !editable} />
              <p id="license-limits-reason-hint" className="text-xs leading-6 text-muted-foreground">
                چون سقف شرکت یا کاربر نسبت به مقدار ذخیره‌شده تغییر کرده است، ثبت دلیل (حداکثر ۲۰۰ نویسه) الزامی است؛ مقدار قبلی و جدید در Audit ثبت می‌شود.
              </p>
            </div>
          ) : null}
          <div className="space-y-2">
            <label htmlFor="license-grace-days" className="text-sm font-medium">مهلت ارفاق (روز، حداکثر ۹۰)</label>
            <input id="license-grace-days" type="number" min={0} max={90} step={1} inputMode="numeric"
              className="h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
              value={graceDays} onChange={event => setGraceDays(event.target.value)} disabled={busy || !editable} />
          </div>
          <fieldset className="space-y-2 rounded-md border border-input p-3 md:col-span-2">
            <legend className="px-1 text-sm font-medium">مدل مجوزدهی</legend>
            <div className="flex flex-wrap gap-4 text-sm">
              <label className="flex items-center gap-2">
                <input type="radio" name="license-scope" checked={!companyScoped}
                  onChange={() => setCompanyScoped(false)} disabled={busy || !editable || companyScopedLocked} />
                <span>سطح نصب (زیرسیستم‌ها، نسخه قدیمی)</span>
              </label>
              <label className="flex items-center gap-2">
                <input type="radio" name="license-scope" checked={companyScoped}
                  onChange={() => setCompanyScoped(true)} disabled={busy || !editable || companyScopedLocked} />
                <span>شرکت‌محور (v2)</span>
              </label>
            </div>
            {companyScopedLocked && <p className="text-xs text-muted-foreground">این لایسنس شرکت‌محور است و به مدل قدیمی برنمی‌گردد.</p>}
          </fieldset>
          {!editable && initial?.companies ? <div className="md:col-span-2"><CompanyEntitlementsReadOnly companies={initial.companies} /></div>
          : companyScoped ? <CompanyEntitlementsEditor companies={companies} onChange={setCompanies}
              disabled={busy || !editable} maxCompanies={maxCompanies.trim() && Number.isInteger(Number(maxCompanies)) ? Number(maxCompanies) : null} />
          : <fieldset className="space-y-2 rounded-md border border-input p-3 md:col-span-2">
            <legend className="px-1 text-sm font-medium">زیرسیستم‌های خریداری‌شده</legend>
            <p className="text-xs text-muted-foreground">برای جلوگیری از اعطای مجوز ناخواسته، هیچ زیرسیستمی به‌صورت پیش‌فرض انتخاب نشده است. زیرسیستم «بازرگانی خارجی» در مدل شرکت‌محور (v2) مجوزدهی می‌شود.</p>
            {subsystems.includes(legacyFinanceCode) && (
              <p className="text-xs leading-6 text-muted-foreground" role="note">
                این لایسنس کد قدیمی «finance» دارد؛ پس از ذخیره به کد رسمی «accounting» تبدیل می‌شود.
              </p>
            )}
            <div className="grid gap-3 sm:grid-cols-2">
              {purchaseSubsystemOptions.map(option => (
                <label key={option.code} className="flex items-center gap-2 text-sm">
                  <input type="checkbox" value={option.code}
                    checked={subsystems.includes(option.code)}
                    onChange={event => setSubsystems(current => event.target.checked
                      ? [...current, option.code]
                      : current.filter(code => code !== option.code))}
                    disabled={busy || !editable} />
                  <span>{option.label}</span>
                </label>
              ))}
            </div>
          </fieldset>}
          <div className="space-y-2">
            <label htmlFor="license-valid-from" className="text-sm font-medium vw-required">تاریخ شروع اعتبار</label>
            <JalaliDateField id="license-valid-from" required
              value={validFromUtc} onChange={setValidFromUtc} onValidityChange={dateValidity('from')} disabled={busy || !editable} />
          </div>
          <div className="space-y-2">
            <label htmlFor="license-valid-until" className="text-sm font-medium">
              {licenseKind === 'term' ? 'تاریخ پایان اعتبار (الزامی)' : 'تاریخ پایان اعتبار (برای لایسنس دائمی استفاده نمی‌شود)'}
            </label>
            <JalaliDateField id="license-valid-until" min={validFromUtc || undefined} required={licenseKind === 'term'}
              value={validUntilUtc} onChange={setValidUntilUtc} onValidityChange={dateValidity('until')}
              disabled={busy || !editable || licenseKind === 'perpetual'} />
          </div>
          <div className="space-y-2">
            <ManagedSelect name="license-contract" label="قرارداد مرتبط (اختیاری)" options={contractSelectOptions} value={contractId}
              onValueChange={value => { setContractId(value); setSelectedContractOption(contractSelectOptions.find(option => option.value === value) ?? null); }}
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
            <ManagedSelect name="license-installation" label="نصب مرتبط (اختیاری)" options={installationSelectOptions} value={installationId}
              onValueChange={value => { setInstallationId(value); setSelectedInstallationOption(installationSelectOptions.find(option => option.value === value) ?? null); }}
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

        <div className="space-y-2">
          <label htmlFor="license-internal-notes" className="text-sm font-medium">توضیحات داخلی (اختیاری)</label>
          <textarea id="license-internal-notes" rows={3} maxLength={1000}
            aria-describedby="license-internal-notes-hint"
            className="w-full rounded-md border border-input bg-background px-3 py-2 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
            value={internalNotes} onChange={event => setInternalNotes(event.target.value)} disabled={busy || !editable} />
          <p id="license-internal-notes-hint" className="text-xs leading-6 text-muted-foreground">
            این یادداشت فقط در همین پنل فروشنده دیده می‌شود؛ وارد پاکت امضاشده، فایل فعال‌سازی یا پاسخ‌های مشتری نمی‌شود.
          </p>
        </div>

        {currentRelationsCannotBeChanged && <p className="text-xs leading-6 text-muted-foreground">به‌دلیل نبود مجوز مشاهده یکی از فهرست‌های مرتبط، شناسه رابطه موجود در درخواست حفظ می‌شود و قابل تغییر نیست.</p>}
        {error && <p role="alert" className="text-sm leading-6 text-destructive">{error}</p>}
        <div className="flex flex-wrap gap-2">
          <Button type="submit" disabled={busy || !editable || hasInvalidDate || (editing && !licenseNumber.trim()) || !productCode.trim() ||
            !isValidDateOnly(validFromUtc) || Boolean(validUntilUtc && (!isValidDateOnly(validUntilUtc) || validUntilUtc < validFromUtc)) ||
            (!editing && !fixed && (!customerId || !canReadCustomers || customerLoading || Boolean(customerError)))}>
            {busy ? 'در حال ذخیره…' : editing ? 'ذخیره تغییرات' : (createLabel ?? 'ثبت لایسنس پیش‌نویس')}
          </Button>
          <Button type="button" variant="outline" onClick={onCancel} disabled={busy}>انصراف</Button>
        </div>
      </form>
    </CardContent>
  </Card>;
}
