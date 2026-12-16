import { lazy, Suspense, useEffect, useMemo, useState } from 'react';
import { AlertCircle, ChevronLeft, ChevronRight, FolderOpen, LoaderCircle, Pencil, Plus, RefreshCw, Rocket, Search } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { CustomerStatusDialog, type CustomerStatusTarget } from '@/components/CustomerStatusDialog';
import { RowActionsMenu, type RowActionItem } from '@/components/RowActionsMenu';
import type { CustomerDraft } from './CustomerForm';
import type { InstallationDraft } from './InstallationForm';
import type { ContractDraft } from './ContractForm';
import type { LicenseDraft } from './LicenseForm';
import { subsystemLabel } from '@/lib/subsystemCatalog';
import { formatDateOnly, formatDateTime } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { customerTypeLabel } from '@/lib/customerProfile';
import {
  SETUP_STATUS_LABELS, SOFTWARE_STATUS_LABELS, labelOf, lastVerifiedStepOf, progressPercent,
  type SetupResponse,
} from '@/lib/customerSetup';
import { EMPTY_PROFILE, type CustomerProfileField } from '@/lib/customerProfile';
import { wireAmountFrom } from '@/lib/amount';

const CustomerForm = lazy(() => import('./CustomerForm').then(module => ({ default: module.CustomerForm })));
const InstallationForm = lazy(() => import('./InstallationForm').then(module => ({ default: module.InstallationForm })));
const ContractForm = lazy(() => import('./ContractForm').then(module => ({ default: module.ContractForm })));
const LicenseForm = lazy(() => import('./LicenseForm').then(module => ({ default: module.LicenseForm })));
const ProvisioningForm = lazy(() => import('./ProvisioningForm').then(module => ({ default: module.ProvisioningForm })));

export type BusinessSection = 'customers' | 'installations' | 'contracts' | 'licenses';

type PageResponse<T> = {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
};
type Row = Record<string, unknown>;
type Column = { key: string; label: string; kind?: 'date' | 'dateTime' | 'status' | 'environment' | 'licenseKind' | 'subsystems' | 'companies' | 'tenantView' };

const resources: Record<BusinessSection, { title: string; description: string; endpoint: string; columns: Column[] }> = {
  customers: {
    title: 'مشتریان تجاری',
    description: 'فهرست مشتریان ثبت‌شده در سامانه مرکزی فروشنده.',
    endpoint: '/api/vendor/customers/',
    columns: [
      { key: 'customerNumber', label: 'شماره مشتری' },
      { key: 'legalName', label: 'نام حقوقی' },
      { key: 'displayName', label: 'نام نمایشی' },
      { key: 'status', label: 'وضعیت', kind: 'status' },
      { key: 'tenantView', label: 'فضای کاری (مشتق از حساب مشتری)', kind: 'tenantView' },
      { key: 'createdAtUtc', label: 'تاریخ ثبت', kind: 'dateTime' },
    ],
  },
  installations: {
    title: 'نصب‌ها',
    description: 'نصب‌ها و محیط‌های ثبت‌شده برای مشتریان تجاری.',
    endpoint: '/api/vendor/installations/',
    columns: [
      { key: 'installationCode', label: 'کد نصب' },
      { key: 'name', label: 'نام نصب' },
      { key: 'environment', label: 'محیط', kind: 'environment' },
      { key: 'status', label: 'وضعیت', kind: 'status' },
      { key: 'lastSeenAtUtc', label: 'آخرین مشاهده', kind: 'dateTime' },
    ],
  },
  contracts: {
    title: 'قراردادها',
    description: 'قراردادهای تجاری و بازه اعتبار آن‌ها.',
    endpoint: '/api/vendor/contracts/',
    columns: [
      { key: 'contractNumber', label: 'شماره قرارداد' },
      { key: 'status', label: 'وضعیت', kind: 'status' },
      { key: 'startsAtUtc', label: 'شروع اعتبار', kind: 'date' },
      { key: 'endsAtUtc', label: 'پایان اعتبار', kind: 'date' },
      { key: 'currencyCode', label: 'ارز' },
    ],
  },
  licenses: {
    title: 'مجوزها و لایسنس‌ها',
    description: 'مجوزهای ثبت‌شده؛ وضعیت این فهرست به‌معنی صدور یا امضای رمزنگاری‌شده نیست.',
    endpoint: '/api/vendor/licenses/',
    columns: [
      { key: 'licenseNumber', label: 'شماره لایسنس' },
      { key: 'productCode', label: 'محصول' },
      { key: 'licenseKind', label: 'نوع', kind: 'licenseKind' },
      { key: 'subsystems', label: 'زیرسیستم‌های خریداری‌شده', kind: 'subsystems' },
      { key: 'companies', label: 'شرکت‌های لایسنس', kind: 'companies' },
      { key: 'maxCompanies', label: 'سقف شرکت' },
      { key: 'status', label: 'وضعیت', kind: 'status' },
      { key: 'validFromUtc', label: 'شروع اعتبار', kind: 'date' },
      { key: 'validUntilUtc', label: 'پایان اعتبار', kind: 'date' },
    ],
  },
};

const statusLabels: Record<string, string> = {
  Active: 'فعال',
  Draft: 'پیش‌نویس',
  Suspended: 'تعلیق‌شده',
  Expired: 'منقضی',
  Revoked: 'لغوشده',
};
const environmentLabels: Record<string, string> = {
  Production: 'عملیاتی',
  Staging: 'آزمایشی',
  Development: 'توسعه',
};
const licenseKindLabels: Record<string, string> = {
  term: 'مدت‌دار',
  perpetual: 'دائمی',
};

function formatValue(value: unknown, kind?: Column['kind']): string {
  if (value === null || value === undefined || value === '') return '—';
  const raw = String(value);
  if (kind === 'status') return statusLabels[raw] ?? raw;
  if (kind === 'environment') return environmentLabels[raw] ?? raw;
  if (kind === 'licenseKind') return licenseKindLabels[raw] ?? raw;
  if (kind === 'subsystems') {
    if (!Array.isArray(value)) return '—';
    const labels = value.filter((code): code is string => typeof code === 'string').map(subsystemLabel);
    return labels.length ? labels.join('، ') : 'بدون زیرسیستم';
  }
  if (kind === 'companies') {
    if (!Array.isArray(value)) return '—';
    const names = value.map(item => (item as { descriptor?: unknown } | null)?.descriptor)
      .filter((item): item is string => typeof item === 'string' && item.length > 0);
    return names.length ? `${names.length} شرکت: ${names.join('، ')}` : '—';
  }
  if (kind === 'tenantView') {
    // Read-only server derivation (D-103 V1): no independent tenant record is stored or managed.
    const view = value as { derivedFrom?: unknown; workspaceReference?: unknown; status?: unknown } | null;
    if (!view || typeof view !== 'object') return '—';
    if (view.derivedFrom !== 'customer-account') return '—';
    const reference = typeof view.workspaceReference === 'string' ? view.workspaceReference : '';
    const status = typeof view.status === 'string' ? (statusLabels[view.status] ?? view.status) : '';
    return `مشتق از حساب مشتری — مرجع: ${reference}${status ? ` — وضعیت: ${status}` : ''}`;
  }
  // Contract/license validity days are date-only (UTC midnight on the wire); created/seen are points in time.
  if (kind === 'date') return formatDateOnly(raw);
  if (kind === 'dateTime') return formatDateTime(raw);
  return raw;
}

function canReadCustomersFor(permissions: string[]) {
  return permissions.includes('vendor.customers.read');
}

function optionalString(value: unknown): string | null {
  return typeof value === 'string' ? value : null;
}

function errorFor(status: number): string {
  if (status === 401) return 'نشست شما معتبر نیست یا پایان یافته است؛ دوباره وارد شوید.';
  if (status === 403) return 'حساب شما مجوز مشاهده این بخش را ندارد.';
  if (status === 429) return 'تعداد درخواست‌ها زیاد است؛ کمی بعد دوباره تلاش کنید.';
  if (status >= 500) return 'خطای داخلی سامانه رخ داد. شناسه یا جزئیات حساس نمایش داده نمی‌شود.';
  return 'دریافت اطلاعات ناموفق بود. وضعیت درخواست را بررسی و دوباره تلاش کنید.';
}

type BusinessListsProps = {
  section: BusinessSection;
  permissions?: string[];
  onNavigateSection?: (section: BusinessSection) => void;
  /** Opens the customer profile (tabs + server summary). */
  onOpenCustomer?: (customerId: string) => void;
  /** Opens the setup wizard for an existing customer, or for a new customer when no id is given. */
  onStartSetup?: (customerId?: string) => void;
  /** Resumes an existing InProgress setup directly by id. */
  onResumeSetup?: (setupId: string, customerId: string) => void;
};

type SetupLookupState = 'idle' | 'loading' | 'loaded' | 'partial' | 'unavailable';
type CustomerSortKey = 'number' | 'name' | 'progress' | 'activity';

function statusBadgeClass(status: string): string {
  if (status === 'Active' || status === 'Completed' || status === 'Issued') return 'vw-badge vw-badge-success';
  if (status === 'Suspended' || status === 'InProgress' || status === 'AwaitingActivation' || status === 'Draft') return 'vw-badge vw-badge-warning';
  if (status === 'Revoked' || status === 'Expired' || status === 'Failed' || status === 'Cancelled') return 'vw-badge vw-badge-danger';
  return 'vw-badge vw-badge-info';
}

function pickPreferredSetup(current: SetupResponse | undefined, candidate: SetupResponse): SetupResponse {
  if (!current) return candidate;
  if (current.status === 'InProgress' && candidate.status !== 'InProgress') return current;
  if (candidate.status === 'InProgress' && current.status !== 'InProgress') return candidate;
  return Date.parse(candidate.updatedAtUtc) >= Date.parse(current.updatedAtUtc) ? candidate : current;
}

function activityTimestampOf(row: Row, setup?: SetupResponse): string | null {
  const updated = optionalString(row.updatedAtUtc);
  if (updated) return updated;
  if (setup?.updatedAtUtc) return setup.updatedAtUtc;
  return optionalString(row.createdAtUtc);
}

export function BusinessLists({ section, permissions = [], onNavigateSection, onOpenCustomer, onStartSetup, onResumeSetup }: BusinessListsProps) {
  const resource = resources[section];
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);
  const [data, setData] = useState<PageResponse<Row> | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [reloadKey, setReloadKey] = useState(0);
  const [setupMap, setSetupMap] = useState<Record<string, SetupResponse>>({});
  const [setupLookupState, setSetupLookupState] = useState<SetupLookupState>('idle');
  const [searchQuery, setSearchQuery] = useState('');
  const [customerStatusFilter, setCustomerStatusFilter] = useState<'all' | 'Active' | 'Suspended'>('all');
  const [setupFilter, setSetupFilter] = useState<'all' | 'none' | 'InProgress' | 'Completed' | 'Cancelled'>('all');
  const [sortBy, setSortBy] = useState<CustomerSortKey>('number');
  const [statusDialogCustomer, setStatusDialogCustomer] = useState<CustomerStatusTarget | null>(null);
  const [showCustomerForm, setShowCustomerForm] = useState(false);
  const [provisioningCustomer, setProvisioningCustomer] = useState<{ id: string; name: string } | null>(null);
  const [editingCustomer, setEditingCustomer] = useState<CustomerDraft | null>(null);
  const [showInstallationForm, setShowInstallationForm] = useState(false);
  const [editingInstallation, setEditingInstallation] = useState<InstallationDraft | null>(null);
  const [showContractForm, setShowContractForm] = useState(false);
  const [editingContract, setEditingContract] = useState<ContractDraft | null>(null);
  const [showLicenseForm, setShowLicenseForm] = useState(false);
  const [editingLicense, setEditingLicense] = useState<LicenseDraft | null>(null);
  const [statusBusyId, setStatusBusyId] = useState<string | null>(null);
  const [notice, setNotice] = useState('');
  const canManageCustomers = section === 'customers' && permissions.includes('vendor.customers.manage');
  const canManageInstallations = section === 'installations' && permissions.includes('vendor.installations.manage');
  const canRequestApprovals = permissions.includes('vendor.approvals.request');
  const canReviewApprovals = permissions.includes('vendor.approvals.review');
  const canManageContracts = section === 'contracts' && permissions.includes('vendor.contracts.manage');
  const canManageLicenses = section === 'licenses' && permissions.includes('vendor.licenses.manage');
  const canReadCustomers = permissions.includes('vendor.customers.read');
  const canReadContracts = permissions.includes('vendor.contracts.read');
  const canReadInstallations = permissions.includes('vendor.installations.read');
  const canOpenProfile = section === 'customers' && canReadCustomersFor(permissions) && Boolean(onOpenCustomer);
  const canProvisionCustomers = section === 'customers' && canManageCustomers && permissions.includes('vendor.installations.manage') && canReadCustomers && canReadInstallations;
  const canKeepProvisioningFormMounted = permissions.includes('vendor.customers.manage') && permissions.includes('vendor.installations.manage') && canReadCustomers && canReadInstallations;

  function openCreateCustomer() {
    setEditingCustomer(null);
    setShowCustomerForm(true);
    setNotice('');
  }

  function openEditCustomer(row: Row) {
    if (typeof row.id !== 'string' || typeof row.rowVersion !== 'string') {
      setError('نسخه اطلاعات مشتری موجود نیست؛ فهرست را تازه‌سازی کنید.');
      return;
    }
    const profile: Partial<Record<CustomerProfileField, string | null>> = {};
    for (const key of Object.keys(EMPTY_PROFILE) as CustomerProfileField[]) profile[key] = optionalString(row[key]);
    setEditingCustomer({
      id: row.id,
      rowVersion: row.rowVersion,
      customerNumber: String(row.customerNumber ?? ''),
      legalName: String(row.legalName ?? ''),
      displayName: String(row.displayName ?? ''),
      customerType: optionalString(row.customerType),
      ...profile,
    });
    setShowCustomerForm(true);
    setNotice('');
  }

  function openProvisioning(row: Row) {
    if (typeof row.id !== 'string' || !canProvisionCustomers) {
      setError('برای راه‌اندازی اولیه، شناسه مشتری و مجوزهای مشاهده/مدیریت مشتری و نصب لازم است.');
      return;
    }
    setProvisioningCustomer({ id: row.id, name: String(row.displayName ?? row.legalName ?? row.customerNumber ?? '') });
    setNotice('');
    setError('');
  }

  function closeProvisioningForm() {
    setProvisioningCustomer(null);
  }

  function provisioningSaved() {
    setNotice('درخواست تنظیمات در سامانه مرکزی ثبت شد؛ تا اتصال امضاکننده و تأیید مشتری، راه‌اندازی انجام‌شده محسوب نمی‌شود.');
    setPage(1);
    setData(null);
    setLoading(true);
    setReloadKey(current => current + 1);
  }
  function closeCustomerForm() {
    setShowCustomerForm(false);
    setEditingCustomer(null);
  }

  function customerSaved() {
    setShowCustomerForm(false);
    setEditingCustomer(null);
    setNotice(editingCustomer ? 'اطلاعات مشتری به‌روزرسانی شد.' : 'مشتری تجاری ثبت شد.');
    setPage(1);
    setData(null);
    setLoading(true);
    setReloadKey(current => current + 1);
  }

  function openCreateInstallation() {
    setEditingInstallation(null);
    setShowInstallationForm(true);
    setNotice('');
  }

  function openEditInstallation(row: Row) {
    if (typeof row.id !== 'string' || typeof row.customerId !== 'string' || typeof row.rowVersion !== 'string') {
      setError('شناسه مشتری یا نسخه اطلاعات نصب موجود نیست؛ فهرست را تازه‌سازی کنید.');
      return;
    }
    setEditingInstallation({
      id: row.id,
      customerId: row.customerId,
      rowVersion: row.rowVersion,
      installationCode: String(row.installationCode ?? ''),
      name: String(row.name ?? ''),
      environment: String(row.environment ?? 'Production'),
      status: String(row.status ?? ''),
      deploymentType: optionalString(row.deploymentType),
      domain: optionalString(row.domain),
      hostname: optionalString(row.hostname),
      operatingSystem: optionalString(row.operatingSystem),
      productVersion: optionalString(row.productVersion),
      edition: optionalString(row.edition),
      notes: optionalString(row.notes),
    });
    setShowInstallationForm(true);
    setNotice('');
  }

  function closeInstallationForm() {
    setShowInstallationForm(false);
    setEditingInstallation(null);
  }

  function installationSaved() {
    setShowInstallationForm(false);
    setEditingInstallation(null);
    setNotice(editingInstallation ? 'اطلاعات نصب به‌روزرسانی شد.' : 'نصب جدید ثبت شد.');
    setPage(1);
    setData(null);
    setLoading(true);
    setReloadKey(current => current + 1);
  }

  function openCreateContract() {
    setEditingContract(null);
    setShowContractForm(true);
    setNotice('');
  }

  function openEditContract(row: Row) {
    if (row.status !== 'Draft') {
      setError('فقط قرارداد پیش‌نویس قابل ویرایش است.');
      return;
    }
    if (typeof row.id !== 'string' || typeof row.customerId !== 'string' || typeof row.rowVersion !== 'string') {
      setError('شناسه مشتری یا نسخه اطلاعات قرارداد موجود نیست؛ فهرست را تازه‌سازی کنید.');
      return;
    }
    setEditingContract({
      id: row.id,
      customerId: row.customerId,
      rowVersion: row.rowVersion,
      contractNumber: String(row.contractNumber ?? ''),
      startsAtUtc: String(row.startsAtUtc ?? ''),
      endsAtUtc: String(row.endsAtUtc ?? ''),
      currencyCode: String(row.currencyCode ?? 'IRR'),
      status: String(row.status ?? ''),
      title: optionalString(row.title),
      contractType: optionalString(row.contractType),
      signedAtUtc: optionalString(row.signedAtUtc),
      amount: wireAmountFrom(row.amount),
      notes: optionalString(row.notes),
    });
    setShowContractForm(true);
    setNotice('');
  }

  function closeContractForm() {
    setShowContractForm(false);
    setEditingContract(null);
  }

  function contractSaved() {
    setShowContractForm(false);
    setEditingContract(null);
    setNotice(editingContract ? 'قرارداد پیش‌نویس به‌روزرسانی شد.' : 'قرارداد پیش‌نویس ثبت شد.');
    setPage(1);
    setData(null);
    setLoading(true);
    setReloadKey(current => current + 1);
  }

  function openCreateLicense() {
    setEditingLicense(null);
    setShowLicenseForm(true);
    setNotice('');
  }

  function openEditLicense(row: Row) {
    if (row.status !== 'Draft') {
      setError('فقط لایسنس پیش‌نویس قابل ویرایش است.');
      return;
    }
    if (typeof row.id !== 'string' || typeof row.customerId !== 'string' || typeof row.rowVersion !== 'string') {
      setError('شناسه مشتری یا نسخه اطلاعات لایسنس موجود نیست؛ فهرست را تازه‌سازی کنید.');
      return;
    }
    setEditingLicense({
      id: row.id,
      customerId: row.customerId,
      contractId: typeof row.contractId === 'string' ? row.contractId : null,
      installationId: typeof row.installationId === 'string' ? row.installationId : null,
      rowVersion: row.rowVersion,
      licenseNumber: String(row.licenseNumber ?? ''),
      productCode: String(row.productCode ?? ''),
      licenseKind: String(row.licenseKind ?? (row.validUntilUtc ? 'term' : 'perpetual')),
      maxCompanies: typeof row.maxCompanies === 'number' ? row.maxCompanies : null,
      subsystems: Array.isArray(row.subsystems) ? row.subsystems.filter((item): item is string => typeof item === 'string') : [],
      companies: Array.isArray(row.companies) ? row.companies as NonNullable<LicenseDraft['companies']> : null,
      ...(typeof row.formatVersion === 'number' ? { formatVersion: row.formatVersion } : {}),
      subjects: Array.isArray(row.subjects) ? row.subjects as NonNullable<LicenseDraft['subjects']> : null,
      deploymentModel: row.deploymentModel === 'dedicated' || row.deploymentModel === 'cloud' ? row.deploymentModel : null,
      planCode: optionalString(row.planCode),
      graceDays: typeof row.graceDays === 'number' ? row.graceDays : 30,
      lastIssuedSequence: typeof row.lastIssuedSequence === 'number' ? row.lastIssuedSequence : 0,
      validFromUtc: String(row.validFromUtc ?? ''),
      validUntilUtc: String(row.validUntilUtc ?? ''),
      status: String(row.status ?? ''),
    });
    setShowLicenseForm(true);
    setNotice('');
  }

  function closeLicenseForm() {
    setShowLicenseForm(false);
    setEditingLicense(null);
  }

  function licenseSaved() {
    setShowLicenseForm(false);
    setEditingLicense(null);
    setNotice(editingLicense ? 'اطلاعات لایسنس پیش‌نویس به‌روزرسانی شد.' : 'لایسنس پیش‌نویس ثبت شد.');
    setPage(1);
    setData(null);
    setLoading(true);
    setReloadKey(current => current + 1);
  }

  async function changeInstallationStatus(row: Row) {
    if (statusBusyId) return;
    if (typeof row.id !== 'string' || typeof row.rowVersion !== 'string') {
      setError('نسخه اطلاعات نصب موجود نیست؛ فهرست را تازه‌سازی کنید.');
      return;
    }
    const currentStatus = String(row.status ?? '');
    const nextStatus = currentStatus === 'Active' ? 'Suspended' : currentStatus === 'Suspended' ? 'Active' : '';
    if (!nextStatus) {
      setError('فقط نصب فعال یا تعلیق‌شده را می‌توان تغییر وضعیت داد.');
      return;
    }
    setStatusBusyId(row.id);
    setError('');
    setNotice('');
    try {
      const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
      if (!tokenResponse.ok) throw new Error(errorFor(tokenResponse.status));
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور وجود ندارد.');
      const response = await fetch('/api/vendor/approvals/status-change', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': tokenBody.requestToken },
        body: JSON.stringify({ resourceType: 'installation', resourceId: row.id, targetStatus: nextStatus, rowVersion: row.rowVersion }),
      });
      if (!response.ok) {
        let code = '';
        try {
          const body = await response.json() as { error?: string; message?: string; errorCode?: string; userMessage?: string };
          code = (typeof body.errorCode === 'string' && body.errorCode) || body.error || body.message || '';
        } catch {
          // Keep the public error generic when the response is not JSON.
        }
        if (response.status === 409 && code === 'stale_row_version') throw new Error('اطلاعات نصب تغییر کرده است؛ فهرست را تازه‌سازی کنید.');
        if (response.status === 409 && code === 'invalid_status_transition') throw new Error('این تغییر وضعیت مجاز نیست.');
        if (response.status === 409 && code === 'approval_already_pending') throw new Error('برای این نصب درخواست تأیید در انتظار وجود دارد.');
        if (response.status === 403) throw new Error('حساب شما مجوز تغییر وضعیت نصب را ندارد.');
        throw new Error(errorFor(response.status));
      }
      setNotice('درخواست تغییر وضعیت نصب ثبت شد و در بخش «درخواست‌های تأیید» قابل تصمیم‌گیری است.');
      setData(null);
      setLoading(true);
      setReloadKey(current => current + 1);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : 'تغییر وضعیت نصب ناموفق بود.');
    } finally {
      setStatusBusyId(null);
    }
  }

  useEffect(() => {
    let active = true;
    setLoading(true);
    setError('');
    fetch(`${resource.endpoint}?page=${page}&pageSize=${pageSize}`, {
      credentials: 'same-origin',
      cache: 'no-store',
      headers: { Accept: 'application/json' },
    }).then(async response => {
      if (!response.ok) throw new Error(errorFor(response.status));
      const result = await response.json() as PageResponse<Row>;
      if (!Array.isArray(result.items) || typeof result.totalCount !== 'number' ||
          typeof result.page !== 'number' || typeof result.pageSize !== 'number' ||
          typeof result.totalPages !== 'number' || typeof result.hasNextPage !== 'boolean' ||
          typeof result.hasPreviousPage !== 'boolean') {
        throw new Error('پاسخ سرور با قرارداد صفحه‌بندی مورد انتظار سازگار نیست.');
      }
      if (active) setData(result);
    }).catch(reason => {
      if (active) {
        setData(null);
        setError(reason instanceof Error ? reason.message : 'دریافت اطلاعات ناموفق بود.');
      }
    }).finally(() => { if (active) setLoading(false); });
    return () => { active = false; };
  }, [resource.endpoint, page, pageSize, reloadKey]);

  // Bounded bulk setup lookup for the customers table (1 request, plus at most 1 open-setups
  // request when more than 100 setups exist). Never issues per-row requests (no N+1).
  useEffect(() => {
    if (section !== 'customers' || !canReadCustomers) {
      setSetupMap({});
      setSetupLookupState('idle');
      return;
    }
    let active = true;
    setSetupLookupState('loading');
    (async () => {
      try {
        const res = await fetch('/api/vendor/customer-setups?page=1&pageSize=100', {
          credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
        });
        if (!res.ok) {
          if (active) { setSetupMap({}); setSetupLookupState('unavailable'); }
          return;
        }
        const firstPage = await res.json() as PageResponse<SetupResponse>;
        if (!Array.isArray(firstPage.items)) {
          if (active) { setSetupMap({}); setSetupLookupState('unavailable'); }
          return;
        }
        const nextMap: Record<string, SetupResponse> = {};
        for (const setupItem of firstPage.items) {
          if (setupItem && typeof setupItem.customerId === 'string' && Array.isArray(setupItem.verifiedSteps)) {
            nextMap[setupItem.customerId] = pickPreferredSetup(nextMap[setupItem.customerId], setupItem);
          }
        }
        let partial = Boolean(firstPage.hasNextPage);
        if (firstPage.hasNextPage) {
          try {
            const openRes = await fetch('/api/vendor/customer-setups?status=InProgress&page=1&pageSize=100', {
              credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' },
            });
            if (openRes.ok) {
              const openPage = await openRes.json() as PageResponse<SetupResponse>;
              if (Array.isArray(openPage.items)) {
                for (const setupItem of openPage.items) {
                  if (setupItem && typeof setupItem.customerId === 'string' && Array.isArray(setupItem.verifiedSteps)) {
                    nextMap[setupItem.customerId] = pickPreferredSetup(nextMap[setupItem.customerId], setupItem);
                  }
                }
                partial = Boolean(openPage.hasNextPage) || partial;
              }
            }
          } catch {
            partial = true;
          }
        }
        if (active) {
          setSetupMap(nextMap);
          setSetupLookupState(partial ? 'partial' : 'loaded');
        }
      } catch {
        if (active) { setSetupMap({}); setSetupLookupState('unavailable'); }
      }
    })();
    return () => { active = false; };
  }, [section, canReadCustomers, reloadKey]);

  const filteredCustomerRows = useMemo(() => {
    if (section !== 'customers' || !data) return [];
    const query = searchQuery.trim().toLocaleLowerCase();
    const rows = data.items.filter(row => {
      const status = String(row.status ?? '');
      if (customerStatusFilter !== 'all' && status !== customerStatusFilter) return false;
      const setup = typeof row.id === 'string' ? setupMap[row.id] : undefined;
      if (setupFilter !== 'all') {
        if (setupFilter === 'none' && setup) return false;
        if (setupFilter !== 'none' && setup?.status !== setupFilter) return false;
      }
      if (!query) return true;
      const haystack = [row.customerNumber, row.displayName, row.legalName]
        .filter(item => typeof item === 'string')
        .join(' ')
        .toLocaleLowerCase();
      return haystack.includes(query);
    });
    return [...rows].sort((a, b) => {
      if (sortBy === 'name') return String(a.displayName ?? '').localeCompare(String(b.displayName ?? ''), 'fa');
      if (sortBy === 'progress') {
        const setupA = typeof a.id === 'string' ? setupMap[a.id] : undefined;
        const setupB = typeof b.id === 'string' ? setupMap[b.id] : undefined;
        return (setupB ? progressPercent(setupB.verifiedSteps) : -1) - (setupA ? progressPercent(setupA.verifiedSteps) : -1);
      }
      if (sortBy === 'activity') {
        const timeA = Date.parse(activityTimestampOf(a, typeof a.id === 'string' ? setupMap[a.id] : undefined) ?? '') || 0;
        const timeB = Date.parse(activityTimestampOf(b, typeof b.id === 'string' ? setupMap[b.id] : undefined) ?? '') || 0;
        return timeB - timeA;
      }
      return String(a.customerNumber ?? '').localeCompare(String(b.customerNumber ?? ''), 'en');
    });
  }, [section, data, searchQuery, customerStatusFilter, setupFilter, sortBy, setupMap]);

  const hasActiveFilters = searchQuery.trim() !== '' || customerStatusFilter !== 'all' || setupFilter !== 'all';

  function openCustomerStatusDialog(row: Row) {
    if (typeof row.id !== 'string' || typeof row.rowVersion !== 'string') {
      setError('نسخه اطلاعات مشتری موجود نیست؛ فهرست را تازه‌سازی کنید.');
      return;
    }
    const status = String(row.status ?? '');
    if (status !== 'Active' && status !== 'Suspended') {
      setError('فقط مشتری فعال یا تعلیق‌شده قابل تغییر وضعیت است.');
      return;
    }
    setStatusDialogCustomer({
      id: row.id,
      displayName: String(row.displayName ?? row.legalName ?? row.customerNumber ?? 'مشتری'),
      customerNumber: String(row.customerNumber ?? ''),
      status,
      rowVersion: row.rowVersion,
    });
  }

  function buildCustomerMenuItems(row: Row): RowActionItem[] {
    const items: RowActionItem[] = [];
    const label = String(row.displayName ?? row.customerNumber ?? '');
    if (canManageCustomers) {
      items.push({ id: 'edit', label: `ویرایش مشتری ${label}`, onSelect: () => openEditCustomer(row) });
    }
    if (canProvisionCustomers) {
      items.push({ id: 'provisioning', label: `تنظیم راه‌اندازی مشتری ${label}`, onSelect: () => openProvisioning(row) });
    }
    if (canManageCustomers && canRequestApprovals && (row.status === 'Active' || row.status === 'Suspended')) {
      items.push({
        id: 'status',
        label: row.status === 'Active' ? 'تعلیق مشتری' : 'فعال‌سازی مجدد مشتری',
        destructive: row.status === 'Active',
        onSelect: () => openCustomerStatusDialog(row),
      });
    }
    return items;
  }

  function changePageSize(value: string) {
    const next = Number(value);
    if ([25, 50, 100].includes(next)) {
      setPageSize(next);
      setPage(1);
    }
  }

  return <section className="space-y-5" aria-labelledby="business-page-title" dir="rtl">
    <div className="flex flex-wrap items-start justify-between gap-3">
      <div>
        <span className="eyebrow">مدیریت تجاری</span>
        <h1 id="business-page-title" className="mt-1 text-2xl font-bold text-[#193b57]">{resource.title}</h1>
        <p className="mt-2 text-sm leading-7 text-muted-foreground">{resource.description}</p>
      </div>
      <div className="flex flex-wrap gap-2">
        {canManageCustomers && canReadCustomers && onStartSetup && <Button type="button" onClick={() => onStartSetup()}><Rocket size={16}/> راه‌اندازی مشتری جدید</Button>}
        {canManageCustomers && <Button type="button" variant={onStartSetup && canReadCustomers ? 'outline' : 'default'} onClick={openCreateCustomer}><Plus size={16}/> ثبت مشتری</Button>}
        {canManageInstallations && <Button type="button" onClick={openCreateInstallation} disabled={!canReadCustomers} {...(!canReadCustomers ? { title: 'برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.' } : {})}><Plus size={16}/> ثبت نصب</Button>}
        {canManageContracts && <Button type="button" onClick={openCreateContract} disabled={!canReadCustomers} {...(!canReadCustomers ? { title: 'برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.' } : {})}><Plus size={16}/> ثبت قرارداد</Button>}
        {canManageLicenses && <Button type="button" onClick={openCreateLicense} disabled={!canReadCustomers} {...(!canReadCustomers ? { title: 'برای انتخاب مشتری، مجوز مشاهده مشتریان لازم است.' } : {})}><Plus size={16}/> ثبت لایسنس</Button>}
        <Button type="button" variant="outline" onClick={() => { setLoading(true); setError(''); setData(null); setReloadKey(current => current + 1); }} disabled={loading}>
          <RefreshCw size={16}/> تازه‌سازی
        </Button>
      </div>
    </div>

    {notice && <p role="status" className="text-sm text-muted-foreground">{notice}</p>}
    <Suspense fallback={<p role="status" className="py-3 text-sm text-muted-foreground">در حال بارگذاری فرم…</p>}>
      {showCustomerForm && canManageCustomers && <CustomerForm {...(editingCustomer ? { initial: editingCustomer } : {})} onCancel={closeCustomerForm} onSaved={customerSaved} />}
      {provisioningCustomer && canKeepProvisioningFormMounted && <ProvisioningForm customerId={provisioningCustomer.id} customerName={provisioningCustomer.name} onCancel={closeProvisioningForm} onSaved={provisioningSaved} canRequestApproval={permissions.includes('vendor.approvals.request')} canExportPackage={permissions.includes('vendor.customers.read') && permissions.includes('vendor.installations.read')} {...(onNavigateSection ? { onNavigateSection } : {})} />}
      {showInstallationForm && canManageInstallations && <InstallationForm {...(editingInstallation ? { initial: editingInstallation } : {})} canReadCustomers={canReadCustomers} onCancel={closeInstallationForm} onSaved={installationSaved} />}
      {showContractForm && canManageContracts && <ContractForm {...(editingContract ? { initial: editingContract } : {})} canReadCustomers={canReadCustomers} onCancel={closeContractForm} onSaved={contractSaved} />}
      {showLicenseForm && canManageLicenses && <LicenseForm {...(editingLicense ? { initial: editingLicense } : {})}
        canReadCustomers={canReadCustomers} canReadContracts={canReadContracts} canReadInstallations={canReadInstallations}
        onCancel={closeLicenseForm} onSaved={licenseSaved} />}
    </Suspense>

    <Card>
      <CardHeader className="border-b">
        <CardTitle>{resource.title}</CardTitle>
        <CardDescription>اطلاعات از API سامانه خوانده می‌شود؛ دادهٔ نمونه یا ساختگی نمایش داده نمی‌شود.</CardDescription>
      </CardHeader>
      <CardContent className="pt-4">
        {section === 'customers' && !loading && !error && data && data.items.length > 0 && (
          <div className="mb-4 space-y-2.5">
            <div className="grid gap-2.5 md:grid-cols-12">
              <div className="relative md:col-span-5">
                <Search size={15} aria-hidden="true" className="pointer-events-none absolute top-1/2 start-3 -translate-y-1/2 text-muted-foreground" />
                <input
                  type="search"
                  aria-label="جست‌وجو در صفحه جاری مشتریان"
                  value={searchQuery}
                  onChange={event => setSearchQuery(event.target.value)}
                  placeholder="جست‌وجو بر اساس شماره مشتری، نام نمایشی یا نام حقوقی…"
                  className="h-9 w-full rounded-md border border-input bg-background ps-9 pe-3 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
                />
              </div>
              <label className="md:col-span-2">
                <span className="sr-only">فیلتر وضعیت مشتری</span>
                <select
                  aria-label="فیلتر وضعیت مشتری"
                  value={customerStatusFilter}
                  onChange={event => setCustomerStatusFilter(event.target.value as 'all' | 'Active' | 'Suspended')}
                  className="h-9 w-full rounded-md border border-input bg-background px-2 text-sm text-foreground"
                >
                  <option value="all">همه وضعیت‌های مشتری</option>
                  <option value="Active">فعال</option>
                  <option value="Suspended">تعلیق‌شده</option>
                </select>
              </label>
              <label className="md:col-span-3">
                <span className="sr-only">فیلتر وضعیت راه‌اندازی</span>
                <select
                  aria-label="فیلتر وضعیت راه‌اندازی"
                  value={setupFilter}
                  onChange={event => setSetupFilter(event.target.value as 'all' | 'none' | 'InProgress' | 'Completed' | 'Cancelled')}
                  className="h-9 w-full rounded-md border border-input bg-background px-2 text-sm text-foreground"
                >
                  <option value="all">همه وضعیت‌های راه‌اندازی</option>
                  <option value="InProgress">در حال راه‌اندازی</option>
                  <option value="Completed">راه‌اندازی تکمیل‌شده</option>
                  <option value="Cancelled">لغوشده</option>
                  <option value="none">بدون راه‌اندازی</option>
                </select>
              </label>
              <label className="md:col-span-2">
                <span className="sr-only">مرتب‌سازی مشتریان</span>
                <select
                  aria-label="مرتب‌سازی مشتریان"
                  value={sortBy}
                  onChange={event => setSortBy(event.target.value as CustomerSortKey)}
                  className="h-9 w-full rounded-md border border-input bg-background px-2 text-sm text-foreground"
                >
                  <option value="number">مرتب‌سازی: شماره مشتری</option>
                  <option value="name">مرتب‌سازی: نام نمایشی</option>
                  <option value="progress">مرتب‌سازی: پیشرفت</option>
                  <option value="activity">مرتب‌سازی: آخرین فعالیت</option>
                </select>
              </label>
            </div>
            {(data.totalCount > data.items.length || setupLookupState === 'partial') && (
              <p className="text-xs leading-5 text-muted-foreground">
                {data.totalCount > data.items.length
                  ? 'جست‌وجو، فیلتر و مرتب‌سازی روی رکوردهای صفحهٔ جاری اعمال می‌شود (API سرور فعلاً جست‌وجو یا فیلتر سراسری ندارد).'
                  : null}
                {data.totalCount > data.items.length && setupLookupState === 'partial' ? ' ' : null}
                {setupLookupState === 'partial'
                  ? 'فهرست راه‌اندازی‌ها بیش از ۱۰۰ مورد دارد؛ وضعیت‌های قدیمی‌تر از پروندهٔ مشتری خوانده می‌شوند.'
                  : null}
              </p>
            )}
          </div>
        )}
        {loading ? <div className="flex min-h-36 items-center justify-center gap-3 text-sm text-muted-foreground" role="status"><LoaderCircle className="animate-spin" size={20}/> در حال دریافت اطلاعات…</div>
        : error ? <div className="flex min-h-36 flex-col items-center justify-center gap-3 text-center" role="alert"><AlertCircle className="text-destructive" size={26}/><p className="max-w-xl text-sm leading-7 text-destructive">{error}</p><Button type="button" variant="outline" onClick={() => { setError(''); setLoading(true); setReloadKey(current => current + 1); }}>تلاش دوباره</Button></div>
        : !data || data.items.length === 0 ? <div className="flex min-h-36 flex-col items-center justify-center gap-2 text-center"><span className="text-sm font-semibold">رکوردی برای نمایش وجود ندارد</span><p className="text-sm text-muted-foreground">پس از ثبت اطلاعات، موارد در این فهرست نمایش داده می‌شوند.</p></div>
        : section === 'customers' ? (
          filteredCustomerRows.length === 0 ? (
            <div className="flex min-h-28 flex-col items-center justify-center gap-3 text-center">
              <p className="text-sm text-muted-foreground">هیچ مشتری‌ای در این صفحه با فیلتر یا عبارت جست‌وجو هم‌خوان نیست.</p>
              {hasActiveFilters && (
                <Button type="button" variant="outline" size="sm" onClick={() => { setSearchQuery(''); setCustomerStatusFilter('all'); setSetupFilter('all'); }}>
                  پاک کردن فیلترها
                </Button>
              )}
            </div>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full min-w-[820px] border-separate border-spacing-0 text-right text-sm">
                <thead>
                  <tr>
                    <th scope="col" className="border-b border-border bg-muted/60 px-3 py-3 font-semibold text-muted-foreground">مشتری</th>
                    <th scope="col" className="border-b border-border bg-muted/60 px-3 py-3 font-semibold text-muted-foreground">وضعیت مشتری</th>
                    <th scope="col" className="border-b border-border bg-muted/60 px-3 py-3 font-semibold text-muted-foreground">راه‌اندازی و پیشرفت</th>
                    <th scope="col" className="border-b border-border bg-muted/60 px-3 py-3 font-semibold text-muted-foreground">فضای کاری (مشتق از حساب مشتری)</th>
                    <th scope="col" className="border-b border-border bg-muted/60 px-3 py-3 font-semibold text-muted-foreground">آخرین فعالیت</th>
                    <th scope="col" className="border-b border-border bg-muted/60 px-3 py-3 font-semibold text-muted-foreground">عملیات</th>
                  </tr>
                </thead>
                <tbody>
                  {filteredCustomerRows.map((row, index) => {
                    const rowId = typeof row.id === 'string' ? row.id : null;
                    const displayName = String(row.displayName ?? row.legalName ?? row.customerNumber ?? 'مشتری');
                    const legalName = optionalString(row.legalName);
                    const customerNumber = String(row.customerNumber ?? '—');
                    const statusRaw = String(row.status ?? '');
                    const customerType = optionalString(row.customerType);
                    const setup = rowId ? setupMap[rowId] : undefined;
                    const percent = setup ? progressPercent(setup.verifiedSteps) : 0;
                    const lastStep = setup ? lastVerifiedStepOf(setup.verifiedSteps) : null;
                    const menuItems = buildCustomerMenuItems(row);
                    const activityAt = activityTimestampOf(row, setup);
                    const canContinueSetup = Boolean(setup && setup.status === 'InProgress' && rowId && (onResumeSetup || onStartSetup));
                    const canStartNewSetup = Boolean(!setup || setup.status !== 'InProgress') && statusRaw === 'Active' && canManageCustomers && canReadCustomers && rowId && Boolean(onStartSetup);

                    return (
                      <tr key={String(rowId ?? customerNumber ?? index)} className="hover:bg-muted/30">
                        <td className="border-b border-border px-3 py-3 align-top">
                          <div className="font-semibold text-foreground">{displayName}</div>
                          {legalName && legalName !== displayName && (
                            <div className="text-xs text-muted-foreground">{legalName}</div>
                          )}
                          <div className="mt-1 flex flex-wrap items-center gap-1.5 text-xs text-muted-foreground">
                            <span dir="ltr" className="font-mono">{customerNumber}</span>
                            {customerType && (
                              <span className="rounded bg-muted px-1.5 py-0.5 text-[11px]">{customerTypeLabel(customerType)}</span>
                            )}
                          </div>
                        </td>
                        <td className="border-b border-border px-3 py-3 align-top">
                          <span className={statusBadgeClass(statusRaw)}>
                            {statusLabels[statusRaw] ?? (statusRaw || 'نامشخص')}
                          </span>
                        </td>
                        <td className="border-b border-border px-3 py-3 align-top">
                          {setup ? (
                            <div className="min-w-[168px] space-y-1">
                              <div className="flex flex-wrap items-center gap-1.5">
                                <span className={statusBadgeClass(setup.status)}>
                                  {labelOf(SETUP_STATUS_LABELS, setup.status)}
                                </span>
                                {setup.softwareStatus && (
                                  <span className="text-[11px] text-muted-foreground">
                                    نرم‌افزار: {labelOf(SOFTWARE_STATUS_LABELS, setup.softwareStatus)}
                                  </span>
                                )}
                              </div>
                              <div className="flex items-center gap-2">
                                <div className="vw-mini-bar flex-1" role="progressbar" aria-label={`پیشرفت راه‌اندازی ${displayName}`} aria-valuemin={0} aria-valuemax={100} aria-valuenow={percent}>
                                  <div style={{ width: `${percent}%` }} />
                                </div>
                                <span className="text-xs font-semibold tabular-nums">{toPersianDigits(percent)}٪</span>
                              </div>
                              {lastStep && (
                                <div className="text-[11px] text-muted-foreground">
                                  آخرین تأییدشده: {toPersianDigits(lastStep.step)}. {lastStep.title}
                                </div>
                              )}
                            </div>
                          ) : setupLookupState === 'loading' ? (
                            <span className="text-xs text-muted-foreground">در حال بررسی…</span>
                          ) : setupLookupState === 'unavailable' ? (
                            <span className="text-xs text-muted-foreground">از پرونده بررسی کنید</span>
                          ) : (
                            <span className="text-xs text-muted-foreground">بدون راه‌اندازی ثبت‌شده</span>
                          )}
                        </td>
                        <td className="border-b border-border px-3 py-3 align-top text-xs leading-5 text-muted-foreground">
                          {formatValue(row.tenantView, 'tenantView')}
                        </td>
                        <td className="border-b border-border px-3 py-3 align-top text-xs text-muted-foreground">
                          {activityAt ? formatDateTime(activityAt) : '—'}
                        </td>
                        <td className="border-b border-border px-3 py-3 align-top">
                          <div className="flex flex-wrap items-center gap-1.5">
                            {canContinueSetup && setup && rowId ? (
                              <Button
                                type="button"
                                size="sm"
                                aria-label={`ادامه راه‌اندازی مشتری ${displayName}`}
                                onClick={() => onResumeSetup ? onResumeSetup(setup.id, rowId) : onStartSetup?.(rowId)}
                              >
                                <Rocket size={14} /> ادامه راه‌اندازی
                              </Button>
                            ) : canStartNewSetup && rowId ? (
                              <Button
                                type="button"
                                size="sm"
                                aria-label={`شروع راه‌اندازی مشتری ${displayName}`}
                                onClick={() => onStartSetup?.(rowId)}
                              >
                                <Rocket size={14} /> شروع راه‌اندازی
                              </Button>
                            ) : null}
                            {canOpenProfile && rowId && (
                              <Button
                                type="button"
                                variant="outline"
                                size="sm"
                                aria-label={`پروندهٔ مشتری ${displayName}`}
                                onClick={() => onOpenCustomer!(rowId)}
                              >
                                <FolderOpen size={14} /> پرونده
                              </Button>
                            )}
                            {menuItems.length > 0 && (
                              <RowActionsMenu
                                triggerLabel={`سایر عملیات مشتری ${displayName}`}
                                items={menuItems}
                              />
                            )}
                          </div>
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </div>
          )
        )
        : <div className="overflow-x-auto">
          <table className="w-full min-w-[680px] border-separate border-spacing-0 text-right text-sm">
            <thead><tr>{resource.columns.map(column => <th key={column.key} scope="col" className="border-b border-border bg-muted/60 px-4 py-3 font-semibold text-muted-foreground">{column.label}</th>)}{(canManageCustomers || canManageInstallations || canManageContracts || canManageLicenses || canProvisionCustomers || canOpenProfile) && <th scope="col" className="border-b border-border bg-muted/60 px-4 py-3 font-semibold text-muted-foreground">عملیات</th>}</tr></thead>
            <tbody>{data.items.map((row, index) => <tr key={String(row.id ?? row.customerNumber ?? row.installationCode ?? row.contractNumber ?? row.licenseNumber ?? index)} className="hover:bg-muted/30">
              {resource.columns.map(column => <td key={column.key} className="border-b border-border px-4 py-3 text-foreground">{column.kind === 'status' ? <span className={statusBadgeClass(String(row[column.key] ?? ''))}>{formatValue(row[column.key], column.kind)}</span> : formatValue(row[column.key], column.kind)}</td>)}
              {(canManageCustomers || canManageInstallations || canManageContracts || canManageLicenses || canProvisionCustomers || canOpenProfile) && <td className="border-b border-border px-4 py-3"><div className="flex flex-wrap gap-2">
                {canManageInstallations && <Button type="button" variant="outline" size="sm" onClick={() => openEditInstallation(row)} aria-label={`ویرایش نصب ${String(row.name ?? row.installationCode ?? '')}`}><Pencil size={15}/> ویرایش</Button>}
                {canManageInstallations && canRequestApprovals && (row.status === 'Active' || row.status === 'Suspended') && <Button type="button" variant="outline" size="sm" disabled={statusBusyId === row.id || Boolean(statusBusyId)} onClick={() => changeInstallationStatus(row)} aria-label={row.status === 'Active' ? `تعلیق نصب ${String(row.name ?? '')}` : `فعال‌سازی نصب ${String(row.name ?? '')}`}>{statusBusyId === row.id ? 'در حال ثبت…' : row.status === 'Active' ? 'تعلیق' : 'فعال‌سازی'}</Button>}
                {canManageContracts && row.status === 'Draft' && <Button type="button" variant="outline" size="sm" onClick={() => openEditContract(row)} aria-label={`ویرایش قرارداد ${String(row.contractNumber ?? '')}`}><Pencil size={15}/> ویرایش</Button>}
                {canManageLicenses && row.status === 'Draft' && <Button type="button" variant="outline" size="sm" onClick={() => openEditLicense(row)} aria-label={`ویرایش لایسنس ${String(row.licenseNumber ?? '')}`}><Pencil size={15}/> ویرایش</Button>}
              </div></td>}
            </tr>)}</tbody>
          </table>
        </div>}
        {!loading && !error && data && <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-border pt-4">
          <div className="flex flex-wrap items-center gap-3 text-xs text-muted-foreground">
            <span>تعداد کل: <b className="text-foreground">{new Intl.NumberFormat('fa-IR').format(data.totalCount)}</b></span>
            <label className="flex items-center gap-2">تعداد در صفحه
              <select aria-label="تعداد در صفحه" className="h-9 rounded-md border border-input bg-background px-2 text-foreground" value={pageSize} onChange={event => changePageSize(event.target.value)}>
                <option value={25}>۲۵</option><option value={50}>۵۰</option><option value={100}>۱۰۰</option>
              </select>
            </label>
            <span>صفحه {data.totalPages === 0 ? '—' : new Intl.NumberFormat('fa-IR').format(data.page)} از {data.totalPages === 0 ? '—' : new Intl.NumberFormat('fa-IR').format(data.totalPages)}</span>
          </div>
          <div className="flex items-center gap-2">
            <Button type="button" variant="outline" size="sm" disabled={!data.hasPreviousPage || loading} onClick={() => setPage(current => Math.max(1, current - 1))}><ChevronRight size={16}/> قبلی</Button>
            <Button type="button" variant="outline" size="sm" disabled={!data.hasNextPage || loading} onClick={() => setPage(current => current + 1)}>بعدی <ChevronLeft size={16}/></Button>
          </div>
        </div>}
      </CardContent>
    </Card>
    <CustomerStatusDialog
      customer={statusDialogCustomer}
      canReviewApprovals={canReviewApprovals}
      onClose={() => setStatusDialogCustomer(null)}
      onCompleted={message => {
        setStatusDialogCustomer(null);
        setNotice(message);
        setLoading(true);
        setData(null);
        setReloadKey(current => current + 1);
      }}
    />
  </section>;
}
