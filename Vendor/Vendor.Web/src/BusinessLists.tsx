import { exportActivationBundle } from '@/lib/quickInstall';
import { buildVendorHash } from '@/lib/vendorRoutes';
import { lazy, Suspense, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { issueLicense } from '@/lib/quickInstall';
import { commonStatusMessage, getJson } from '@/lib/vendorApi';
import { AlertCircle, ChevronLeft, ChevronRight, FolderOpen, LoaderCircle, Pencil, Plus, RefreshCw, Rocket, ArrowRight, Download, ExternalLink } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import type { CustomerDraft } from './CustomerForm';
import type { InstallationDraft } from './InstallationForm';
import type { ContractDraft } from './ContractForm';
import type { LicenseDraft } from './LicenseForm';
import { subsystemLabel } from '@/lib/subsystemCatalog';
import { formatDateOnly, formatDateTime } from '@/lib/jalali';
import { EMPTY_PROFILE, type CustomerProfileField } from '@/lib/customerProfile';
import { wireAmountFrom } from '@/lib/amount';
import { progressPercent, SETUP_STEPS } from '@/lib/customerSetup';
import { RowActionsMenu, type RowActionItem } from '@/components/RowActionsMenu';
import {
  CustomerStatusDialog,
  type CustomerStatusApproval,
  type CustomerStatusTarget,
} from '@/components/CustomerStatusDialog';
import { confirmAndDeleteCustomer } from '@/lib/deleteCustomer';
import { LicenseSubsystems } from './LicenseSubsystems';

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
type SetupSummary = {
  status: string | null;
  currentStep: number | null;
  verifiedSteps: number[];
  softwareStatus: string;
  updatedAtUtc: string | null;
};
type Column = { key: string; label: string; kind?: 'date' | 'dateTime' | 'status' | 'customerStatus' | 'environment' | 'licenseKind' | 'subsystems' | 'companies' | 'tenantView' | 'setupSummary' | 'lockInstallationStatus' };
type CustomerSortKey = 'customerNumber' | 'legalName' | 'displayName' | 'status' | 'setupSummary' | 'createdAtUtc';

const resources: Record<BusinessSection, { title: string; description: string; endpoint: string; columns: Column[] }> = {
  customers: {
    title: 'مشتریان تجاری',
    description: 'فهرست مشتریان ثبت‌شده در سامانه مرکزی فروشنده.',
    endpoint: '/api/vendor/customers/',
    columns: [
      { key: 'customerNumber', label: 'شماره مشتری' },
      { key: 'legalName', label: 'نام حقوقی' },
      { key: 'displayName', label: 'نام نمایشی' },
      { key: 'status', label: 'وضعیت مشتری', kind: 'customerStatus' },
      { key: 'setupSummary', label: 'وضعیت راه‌اندازی', kind: 'setupSummary' },
      { key: 'lockInstallationStatus', label: 'وضعیت نصب قفل', kind: 'lockInstallationStatus' },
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
  Issued: 'صادرشده',
  Suspended: 'تعلیق‌شده',
  Expired: 'منقضی',
  Revoked: 'لغوشده',
};
// A suspended customer is shown as «غیرفعال»; installations, contracts and licenses keep their own wording.
const customerStatusLabels: Record<string, string> = { ...statusLabels, Suspended: 'غیرفعال' };
/** D-173: only the persisted installation confirmation decides these two values. */
const lockInstallationStatusLabels: Record<string, string> = {
  Confirmed: 'تأیید شده',
  Unconfirmed: 'تأیید نشده',
};
const setupStatusLabels: Record<string, string> = {
  InProgress: 'در حال راه‌اندازی',
  Completed: 'تکمیل‌شده',
  Cancelled: 'لغوشده',
};
const softwareStatusLabels: Record<string, string> = {
  Ready: 'آمادهٔ نصب',
  InProgress: 'در حال راه‌اندازی نرم‌افزار',
  AwaitingActivation: 'در انتظار فعال‌سازی',
  Active: 'فعال',
  Failed: 'ناموفق؛ نیازمند بررسی',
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
  if (kind === 'customerStatus') return customerStatusLabels[raw] ?? raw;
  if (kind === 'lockInstallationStatus') return lockInstallationStatusLabels[raw] ?? raw;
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
    const status = typeof view.status === 'string' ? (customerStatusLabels[view.status] ?? view.status) : '';
    return `مشتق از حساب مشتری — مرجع: ${reference}${status ? ` — وضعیت: ${status}` : ''}`;
  }
  // Contract/license validity days are date-only (UTC midnight on the wire); created/seen are points in time.
  if (kind === 'date') return formatDateOnly(raw);
  if (kind === 'dateTime') return formatDateTime(raw);
  return raw;
}

/** A company-scoped license keeps its modules per company; the list shows their union instead of «none». */
function cellValue(row: Row, column: Column): unknown {
  const value = row[column.key];
  if (column.kind !== 'subsystems' || (Array.isArray(value) && value.length > 0) || !Array.isArray(row.companies)) return value;
  return [...new Set(row.companies.flatMap(company => (company as { modules?: string[] } | null)?.modules ?? []))];
}

function setupSummaryFor(row: Row): SetupSummary | null | undefined {
  if (!Object.prototype.hasOwnProperty.call(row, 'setupSummary')) return undefined;
  const value = row.setupSummary;
  if (value === null) return null;
  if (!value || typeof value !== 'object') return undefined;
  const summary = value as Partial<SetupSummary>;
  if (!(typeof summary.status === 'string' || summary.status === null) || !Array.isArray(summary.verifiedSteps) ||
      !summary.verifiedSteps.every(step => Number.isInteger(step) && step >= 1 && step <= 8) ||
      typeof summary.softwareStatus !== 'string' ||
      !(typeof summary.currentStep === 'number' || summary.currentStep === null) ||
      !(typeof summary.updatedAtUtc === 'string' || summary.updatedAtUtc === null)) return undefined;
  return summary as SetupSummary;
}

/** A customer whose software already has an issued or active license has nothing left to set up. */
function needsSetup(row: Row): boolean {
  const status = setupSummaryFor(row)?.softwareStatus;
  return status !== 'Active' && status !== 'AwaitingActivation';
}

function setupStatusLabel(summary: SetupSummary | null | undefined): string {
  if (!summary) return 'وضعیت در دسترس نیست';
  if (summary.status === null) return 'بدون راه‌اندازی ثبت‌شده';
  return setupStatusLabels[summary.status] ?? 'وضعیت ثبت‌شده';
}

function setupSummarySearchText(row: Row): string {
  const summary = setupSummaryFor(row);
  if (!summary) return '';
  const verified = [...summary.verifiedSteps].sort((left, right) => right - left)[0];
  const lastStep = SETUP_STEPS.find(step => step.step === verified)?.title ?? '';
  const percent = progressPercent(summary.verifiedSteps);
  const localizedPercent = new Intl.NumberFormat('fa-IR').format(percent);
  return [summary.status ? setupStatusLabels[summary.status] ?? '' : 'بدون راه‌اندازی ثبت‌شده', softwareStatusLabels[summary.softwareStatus] ?? '', lastStep,
    String(percent), localizedPercent].join(' ');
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
  /**
   * Section navigation requested from a form. `onAccepted` runs only when navigation is really
   * performed (not when the unsaved-changes dialog is cancelled), which is what makes the retained
   * prerequisite hop of the setup form trustworthy.
   */
  onNavigateSection?: (section: BusinessSection, options?: { onAccepted?: () => void }) => void;
  /** Opens the customer profile (tabs + server summary). */
  onOpenCustomer?: (customerId: string) => void;
  /** Opens the approvals page; the dialog offers it when another operator blocks this customer. */
  onOpenApprovals?: () => void;
  /** Opens the setup wizard for an existing customer, or for a new customer when no id is given. */
  onStartSetup?: (customerId?: string) => void;
  /** The form page the address asks for (deep link, new tab, Back/Forward). */
  routeForm?: FormRoute;
  /** Keeps the address in step with the form page on screen. */
  onFormRoute?: (target: FormRoute | null) => void;
  /** Runs `action` only when unsaved edits may be discarded. */
  guardLeave?: (action: () => void) => void;
};

export type FormRoute = { mode: 'new' | 'edit'; recordId?: string };

// Tells a form's late callbacks whether that same form is still on screen.
function FormScope({ children }: { children: (isCurrent: () => boolean) => ReactNode }) {
  const alive = useRef(true);
  useEffect(() => {
    alive.current = true;
    return () => { alive.current = false; };
  }, []);
  return <>{children(() => alive.current)}</>;
}

export function BusinessLists({ section, permissions = [], onNavigateSection, onOpenCustomer, onOpenApprovals, onStartSetup, routeForm, onFormRoute, guardLeave }: BusinessListsProps) {
  const resource = resources[section];
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);
  const [data, setData] = useState<PageResponse<Row> | null>(null);
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState('');
  const [reloadKey, setReloadKey] = useState(0);
  const [showCustomerForm, setShowCustomerForm] = useState(false);
  const [provisioningCustomer, setProvisioningCustomer] = useState<{ id: string; name: string } | null>(null);
  const [editingCustomer, setEditingCustomer] = useState<CustomerDraft | null>(null);
  const [showInstallationForm, setShowInstallationForm] = useState(false);
  const [editingInstallation, setEditingInstallation] = useState<InstallationDraft | null>(null);
  const [showContractForm, setShowContractForm] = useState(false);
  const [editingContract, setEditingContract] = useState<ContractDraft | null>(null);
  const [showLicenseForm, setShowLicenseForm] = useState(false);
  const [editingLicense, setEditingLicense] = useState<LicenseDraft | null>(null);
  const [subsystemsLicense, setSubsystemsLicense] = useState<{ id: string; number: string; rowVersion: string; subsystems: string[] } | null>(null);
  const [subsystemsSaving, setSubsystemsSaving] = useState(false);
  const [statusBusyId, setStatusBusyId] = useState<string | null>(null);
  const [statusTarget, setStatusTarget] = useState<CustomerStatusTarget | null>(null);
  // Operation generation of the customer status dialog. A status change is two awaited calls
  // (request + decision) and the dialog can disappear in between (navigation closes it and the
  // operator can reopen the same customer). The id alone cannot tell two cycles of the same
  // customer apart, so every open/close allocates a new generation and an answer is only applied
  // while its generation is still the current one.
  const statusGenerationRef = useRef(0);
  const [statusGeneration, setStatusGeneration] = useState(0);
  // Accepted status approvals, per customer id. The dialog cycle is UI state and dies when the
  // dialog closes, but the approval the server created does not: keeping it here means reopening a
  // customer continues that approval instead of posting a request the unique pending index would
  // reject. It is deliberately in-memory only — a page reload reconciles through
  // `GET /api/vendor/approvals/pending/customer/{id}` instead of trusting stored operational data.
  const [statusApprovals, setStatusApprovals] = useState<Readonly<Record<string, CustomerStatusApproval>>>({});
  const [query, setQuery] = useState('');
  const [customerStatusFilter, setCustomerStatusFilter] = useState('all');
  const [setupStatusFilter, setSetupStatusFilter] = useState('all');
  const [customerSort, setCustomerSort] = useState<{ key: CustomerSortKey; direction: 'asc' | 'desc' } | null>(null);
  const [notice, setNotice] = useState('');
  // Kept apart from `error`, which every list reload clears.
  // One message per license: finishing one issuance must not hide the failure of another.
  const [issueErrors, setIssueErrors] = useState<Record<string, string>>({});
  const [issuing, setIssuing] = useState<string[]>([]);
  // The section whose rows are in `data`. A different section must never render them, even for the
  // frame before its own request resolves.
  const [dataSection, setDataSection] = useState<BusinessSection | null>(null);
  // The section the provisioning form was opened from, and the prerequisite section it explicitly
  // asked to visit. The form (with its draft) stays mounted on those two pages only: any other
  // section change is ordinary navigation and closes it, so no page inherits another page's wizard.
  const [provisioningOriginSection, setProvisioningOriginSection] = useState<BusinessSection | null>(null);
  const [retainedHopSection, setRetainedHopSection] = useState<BusinessSection | null>(null);
  const previousSectionRef = useRef(section);
  const canManageCustomers = section === 'customers' && permissions.includes('vendor.customers.manage');
  // A customer status change is an approval-backed operation: the request needs
  // `vendor.approvals.request`, and the same authorized operator may decide it (D-109).
  const canChangeCustomerStatus = canManageCustomers && permissions.includes('vendor.approvals.request');
  const canManageInstallations = section === 'installations' && permissions.includes('vendor.installations.manage');
  const canRequestApprovals = permissions.includes('vendor.approvals.request');
  // The approvals page is where an operator can see who has to finish the request that blocks this
  // customer. Offering that link needs the permission of the destination page itself.
  const canReadApprovals = permissions.includes('vendor.approvals.read');
  const canManageContracts = section === 'contracts' && permissions.includes('vendor.contracts.manage');
  const canManageLicenses = section === 'licenses' && permissions.includes('vendor.licenses.manage');
  const canReadCustomers = permissions.includes('vendor.customers.read');
  const canReadContracts = permissions.includes('vendor.contracts.read');
  const canReadInstallations = permissions.includes('vendor.installations.read');
  const canOpenProfile = section === 'customers' && canReadCustomersFor(permissions) && Boolean(onOpenCustomer);
  const canProvisionCustomers = section === 'customers' && canManageCustomers && permissions.includes('vendor.installations.manage') && canReadCustomers && canReadInstallations;
  const canKeepProvisioningFormMounted = permissions.includes('vendor.customers.manage') && permissions.includes('vendor.installations.manage') && canReadCustomers && canReadInstallations;

  // One section at a time: when the sidebar (or a route change) moves to another business page the
  // previous page's inline forms, notice and rows are closed instead of being inherited. The
  // retained exception is the setup form of a customer: it survives its own page and the
  // prerequisite hop it requested, and nowhere else.
  useEffect(() => {
    if (previousSectionRef.current === section) return;
    previousSectionRef.current = section;
    if (section === provisioningOriginSection) {
      // Back on the page the form belongs to: the requested excursion is over, so a later sidebar
      // visit to that prerequisite section is ordinary navigation and must not re-open the form.
      setRetainedHopSection(null);
    } else if (section !== retainedHopSection) {
      setProvisioningCustomer(null);
      setProvisioningOriginSection(null);
      setRetainedHopSection(null);
    }
    setShowCustomerForm(false);
    setEditingCustomer(null);
    setShowInstallationForm(false);
    setEditingInstallation(null);
    setShowContractForm(false);
    setEditingContract(null);
    setShowLicenseForm(false);
    setEditingLicense(null);
    setSubsystemsLicense(null);
    setIssueErrors({});
    setNotice('');
    setError('');
    closeCustomerStatus();
    setQuery('');
    setCustomerStatusFilter('all');
    setSetupStatusFilter('all');
    setCustomerSort(null);
    setPage(1);
    setDataSection(null);
  }, [section, provisioningOriginSection, retainedHopSection]);

  function openCreateCustomer() {
    setEditingCustomer(null);
    setShowCustomerForm(true);
    setNotice('');
    onFormRoute?.({ mode: 'new' });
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
    onFormRoute?.({ mode: 'edit', recordId: row.id });
  }

  function openProvisioning(row: Row) {
    if (typeof row.id !== 'string' || !canProvisionCustomers) {
      setError('برای راه‌اندازی اولیه، شناسه مشتری و مجوزهای مشاهده/مدیریت مشتری و نصب لازم است.');
      return;
    }
    setProvisioningCustomer({ id: row.id, name: String(row.displayName ?? row.legalName ?? row.customerNumber ?? '') });
    setProvisioningOriginSection(section);
    setRetainedHopSection(null);
    setNotice('');
    setError('');
  }

  function closeProvisioningForm() {
    setProvisioningCustomer(null);
    setProvisioningOriginSection(null);
    setRetainedHopSection(null);
  }

  function provisioningSaved() {
    setProvisioningCustomer(null);
    setProvisioningOriginSection(null);
    setRetainedHopSection(null);
    setNotice('درخواست تنظیمات در سامانه مرکزی ثبت شد؛ تا اتصال امضاکننده و تأیید مشتری، راه‌اندازی انجام‌شده محسوب نمی‌شود.');
    setPage(1);
    setData(null);
    setLoading(true);
    setReloadKey(current => current + 1);
  }
  function closeCustomerForm() {
    onFormRoute?.(null);
    setShowCustomerForm(false);
    setEditingCustomer(null);
  }

  function customerSaved(isCurrent: boolean) {
    // A save that finishes after its form closed must not navigate away from what is open now.
    if (isCurrent) {
      onFormRoute?.(null);
      setShowCustomerForm(false);
      setEditingCustomer(null);
    } else if (previousSectionRef.current !== section) return;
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
    onFormRoute?.({ mode: 'new' });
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
    onFormRoute?.({ mode: 'edit', recordId: row.id });
  }

  function closeInstallationForm() {
    onFormRoute?.(null);
    setShowInstallationForm(false);
    setEditingInstallation(null);
  }

  function installationSaved(isCurrent: boolean) {
    // A save that finishes after its form closed must not navigate away from what is open now.
    if (isCurrent) {
      onFormRoute?.(null);
      setShowInstallationForm(false);
      setEditingInstallation(null);
    } else if (previousSectionRef.current !== section) return;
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
    onFormRoute?.({ mode: 'new' });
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
    onFormRoute?.({ mode: 'edit', recordId: row.id });
  }

  function closeContractForm() {
    onFormRoute?.(null);
    setShowContractForm(false);
    setEditingContract(null);
  }

  function contractSaved(isCurrent: boolean) {
    // A save that finishes after its form closed must not navigate away from what is open now.
    if (isCurrent) {
      onFormRoute?.(null);
      setShowContractForm(false);
      setEditingContract(null);
    } else if (previousSectionRef.current !== section) return;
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
    onFormRoute?.({ mode: 'new' });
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
    onFormRoute?.({ mode: 'edit', recordId: row.id });
  }

  function closeLicenseForm() {
    onFormRoute?.(null);
    setShowLicenseForm(false);
    setEditingLicense(null);
  }

  const openForm = showCustomerForm && canManageCustomers ? (editingCustomer ? 'ویرایش مشتری' : 'ثبت مشتری جدید')
    : showInstallationForm && canManageInstallations ? (editingInstallation ? 'ویرایش نصب' : 'ثبت نصب جدید')
    : showContractForm && canManageContracts ? (editingContract ? 'ویرایش قرارداد' : 'ثبت قرارداد جدید')
    : showLicenseForm && canManageLicenses ? (editingLicense ? 'ویرایش لایسنس' : 'ثبت لایسنس جدید')
    : subsystemsLicense && canManageLicenses ? 'زیرسیستم‌های لایسنس'
    : provisioningCustomer && section === provisioningOriginSection ? 'تنظیم راه‌اندازی نصب'
    : null;

  function leaveForm() {
    const leave = () => {
      closeCustomerForm();
      closeInstallationForm();
      closeContractForm();
      closeLicenseForm();
      closeProvisioningForm();
      // The panel cannot report its outcome here, so reload the list in case it saved.
      if (subsystemsLicense) setReloadKey(current => current + 1);
      setSubsystemsLicense(null);
    };
    if (guardLeave) guardLeave(leave); else leave();
  }

  // The control that opened the form page is gone with the list; keep keyboard users on the page.
  const formTitleRef = useRef<HTMLHeadingElement | null>(null);
  const hadForm = useRef(false);
  useEffect(() => {
    // Opening or closing removes the control that had focus; move it to the page title.
    if ((openForm || hadForm.current) && document.activeElement === document.body) formTitleRef.current?.focus();
    hadForm.current = Boolean(openForm);
  }, [openForm]);

  // The address drives the form page: a deep link or new tab opens it, Back closes it.
  const addressedFormRef = useRef<string | null>(null);
  const mountedRef = useRef(true);
  // Each address change gets a new number, so an answer for an earlier visit to the same address is dropped.
  const lookupRef = useRef(0);
  useEffect(() => {
    mountedRef.current = true;
    return () => { mountedRef.current = false; };
  }, []);
  // Every address-driven change starts clean, so a record edited earlier never reappears as a «new» form.
  function resetRecordForms() {
    setShowCustomerForm(false);
    setEditingCustomer(null);
    setShowInstallationForm(false);
    setEditingInstallation(null);
    setShowContractForm(false);
    setEditingContract(null);
    setShowLicenseForm(false);
    setEditingLicense(null);
  }
  // True when the form already on screen is the one the address names (a click opens it, then writes the address).
  function showsAddressedForm(target: FormRoute): boolean {
    const [shown, editing] = section === 'customers' ? [showCustomerForm, editingCustomer]
      : section === 'installations' ? [showInstallationForm, editingInstallation]
        : section === 'contracts' ? [showContractForm, editingContract]
          : [showLicenseForm, editingLicense];
    return shown && (target.mode === 'new' ? !editing : editing?.id === target.recordId);
  }
  useEffect(() => {
    const key = routeForm ? `${section}:${routeForm.mode}:${routeForm.recordId ?? ''}` : null;
    if (key === addressedFormRef.current) return;
    const previous = addressedFormRef.current;
    addressedFormRef.current = key;
    const lookup = ++lookupRef.current;
    if (!routeForm) {
      if (previous) resetRecordForms();
      return;
    }
    if (showsAddressedForm(routeForm)) return;
    resetRecordForms();
    if (routeForm.mode === 'new') {
      if (section === 'customers') setShowCustomerForm(true);
      else if (section === 'installations') setShowInstallationForm(true);
      else if (section === 'contracts') setShowContractForm(true);
      else if (section === 'licenses') setShowLicenseForm(true);
      return;
    }
    // Only customers can be read one by one; another edit address falls back to its list.
    if (section !== 'customers' || !routeForm.recordId) {
      onFormRoute?.(null);
      return;
    }
    void getJson<Row>(`/api/vendor/customers/${encodeURIComponent(routeForm.recordId)}`, status => commonStatusMessage(status) ?? 'دریافت مشتری ناموفق بود.')
      .then(row => { if (mountedRef.current && lookupRef.current === lookup) openEditCustomer(row); })
      .catch(reason => {
        if (!mountedRef.current || lookupRef.current !== lookup) return;
        // Forget the address so that «تلاش دوباره» (which changes reloadKey) reads this customer again.
        addressedFormRef.current = null;
        setError(reason instanceof Error ? reason.message : 'دریافت مشتری ناموفق بود.');
      });
  }, [section, routeForm?.mode, routeForm?.recordId, reloadKey]);

  async function autoIssue(licenseId: string) {
    // The answer may arrive after the operator moved to another section; it belongs only to this one.
    const here = () => previousSectionRef.current === 'licenses';
    const report = (notice: string) => { if (here()) setNotice(notice); };
    const fail = (message: string) => { if (here()) setIssueErrors(current => ({ ...current, [licenseId]: message })); };
    fail('');
    setIssuing(current => [...current, licenseId]);
    try {
      const license = await getJson<{ installationId?: string | null }>(
        `/api/vendor/licenses/${licenseId}`, status => commonStatusMessage(status) ?? 'دریافت لایسنس ناموفق بود.');
      // Without an installation the server refuses the decision and leaves a pending request behind.
      if (!license.installationId) {
        report('لایسنس پیش‌نویس ثبت شد. برای صدور، نصب آن را مشخص کنید.');
        return;
      }
      report('لایسنس ثبت شد؛ در حال تأیید و صدور خودکار…');
      await issueLicense(licenseId);
      report('لایسنس ثبت، تأیید و صادر شد.');
    } catch (reason) {
      report('');
      fail(`لایسنس ثبت شد ولی صدور خودکار ناموفق بود: ${reason instanceof Error ? reason.message : 'خطای ناشناخته در مرورگر.'}`);
    } finally {
      setIssuing(current => current.filter(id => id !== licenseId));
    }
    if (here()) setReloadKey(current => current + 1);
  }

  async function downloadBundle(row: Row) {
    const licenseId = String(row.id);
    // The answer may arrive after the operator left; the error belongs to the license list only.
    const fail = (message: string) => { if (previousSectionRef.current === 'licenses') setIssueErrors(current => ({ ...current, [licenseId]: message })); };
    fail('');
    setIssuing(current => [...current, licenseId]);
    try {
      const link = document.createElement('a');
      link.href = URL.createObjectURL(new Blob([await exportActivationBundle(licenseId)], { type: 'application/json' }));
      link.download = `faranou-activation-${String(row.licenseNumber ?? licenseId)}.json`;
      link.click();
      URL.revokeObjectURL(link.href);
    } catch (reason) {
      fail(`دریافت فایل راه‌اندازی ناموفق بود: ${reason instanceof Error ? reason.message : 'خطای ناشناخته در مرورگر.'}`);
    } finally {
      setIssuing(current => current.filter(id => id !== licenseId));
    }
  }

  function licenseSaved(isCurrent: boolean, saved?: { id?: string }) {
    if (isCurrent) {
      onFormRoute?.(null);
      setShowLicenseForm(false);
      setEditingLicense(null);
    }
    // The license is saved even if the operator has moved on, so it is still issued below.
    setNotice(editingLicense ? 'اطلاعات لایسنس پیش‌نویس به‌روزرسانی شد.' : 'لایسنس پیش‌نویس ثبت شد.');
    // A new license is issued right away; the server still records the request and its approval.
    // The issue permission is enough for one's own request (D-109).
    if (!editingLicense && permissions.includes('vendor.licenses.issue')) {
      if (saved?.id) void autoIssue(saved.id);
      else setIssueErrors({ unknown: 'لایسنس ثبت شد ولی شناسهٔ آن از سرور نرسید؛ صدور خودکار انجام نشد. در فهرست، دکمهٔ «صدور» همان لایسنس را بزنید.' });
    }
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
      setNotice('درخواست تغییر وضعیت نصب برای تأیید مدیر دیگر ثبت شد.');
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
    // From here on the rendered rows belong to this section, so a failed request can report its
    // error instead of staying on the previous page's rows.
    setDataSection(section);
    setData(null);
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
  }, [resource.endpoint, section, page, pageSize, reloadKey]);

  function changePageSize(value: string) {
    const next = Number(value);
    if ([25, 50, 100].includes(next)) {
      setPageSize(next);
      setPage(1);
    }
  }

  // Rows belong to the section that requested them; another section renders its own loading state
  // instead of the previous page's table.
  const visibleData = dataSection === section ? data : null;
  const listLoading = loading || dataSection !== section;

  // The API paginates server-side; the search box therefore filters the rows of the current page
  // and says so. Pretending to search the whole table would need a server-side filter the Vendor
  // list endpoints do not expose.
  const filteredItems = useMemo(() => {
    if (!visibleData) return [];
    const needle = query.trim().toLocaleLowerCase('fa');
    const rows = visibleData.items.filter(row => {
      if (section === 'customers') {
        if (customerStatusFilter !== 'all' && row.status !== customerStatusFilter) return false;
        const setup = setupSummaryFor(row);
        if (setupStatusFilter === 'none' && setup?.status !== null) return false;
        if (setupStatusFilter !== 'all' && setupStatusFilter !== 'none' && setup?.status !== setupStatusFilter) return false;
      }
      if (!needle) return true;
      const ordinaryText = resource.columns
        .filter(column => column.kind !== 'setupSummary')
        .map(column => `${formatValue(cellValue(row, column), column.kind)} ${String(row[column.key] ?? '')}`)
        .join(' ');
      const text = `${ordinaryText} ${section === 'customers' ? setupSummarySearchText(row) : ''}`;
      return text.toLocaleLowerCase('fa').includes(needle);
    });
    if (section !== 'customers' || !customerSort) return rows;

    const collator = new Intl.Collator('fa', { numeric: true, sensitivity: 'base' });
    const valueFor = (row: Row): string | number => {
      if (customerSort.key === 'setupSummary') {
        const summary = setupSummaryFor(row);
        return summary && summary.status !== null ? progressPercent(summary.verifiedSteps) : -1;
      }
      const value = row[customerSort.key];
      return typeof value === 'string' || typeof value === 'number' ? value : '';
    };
    return [...rows].sort((left, right) => {
      const a = valueFor(left);
      const b = valueFor(right);
      const compared = typeof a === 'number' && typeof b === 'number' ? a - b : collator.compare(String(a), String(b));
      return customerSort.direction === 'asc' ? compared : -compared;
    });
  }, [visibleData, query, resource.columns, section, customerStatusFilter, setupStatusFilter, customerSort]);

  function toggleCustomerSort(key: CustomerSortKey) {
    setCustomerSort(current => current?.key === key
      ? { key, direction: current.direction === 'asc' ? 'desc' : 'asc' }
      : { key, direction: 'asc' });
  }

  /** Allocates the next status cycle; every completion is checked against it. */
  function beginCustomerStatusCycle(): number {
    const next = statusGenerationRef.current + 1;
    statusGenerationRef.current = next;
    setStatusGeneration(next);
    return next;
  }

  /** Closing the dialog (button, Escape, backdrop or navigation) ends the cycle it belonged to. */
  function closeCustomerStatus() {
    beginCustomerStatusCycle();
    setStatusTarget(null);
  }

  /**
   * Remembers (or drops) the approval a customer's status change accepted. The approval outlives the
   * dialog cycle it was created in, so a closed dialog never loses it and never posts a second one.
   */
  function retainCustomerStatusApproval(customerId: string, approval: CustomerStatusApproval | null) {
    setStatusApprovals(current => {
      const existing = current[customerId];
      if (!approval) {
        if (!existing) return current;
        const next = { ...current };
        delete next[customerId];
        return next;
      }
      if (existing && existing.id === approval.id && existing.rowVersion === approval.rowVersion) return current;
      return { ...current, [customerId]: approval };
    });
  }

  /**
   * A committed status change is server truth, not dialog state: the rows are invalidated even when
   * the answer belongs to a cycle that navigation already closed, so the table can never keep showing
   * a status the server has replaced. It is a single reload of the section that is on screen; another
   * section loads its own data when the operator returns to it.
   */
  function invalidateCustomerRows() {
    if (section !== 'customers') return;
    setData(null);
    setLoading(true);
    setReloadKey(current => current + 1);
  }

  function openCustomerStatus(row: Row) {
    if (typeof row.id !== 'string' || typeof row.rowVersion !== 'string') {
      setError('نسخه اطلاعات مشتری موجود نیست؛ فهرست را تازه‌سازی کنید.');
      return;
    }
    beginCustomerStatusCycle();
    setStatusTarget({
      id: row.id,
      displayName: String(row.displayName ?? row.legalName ?? row.customerNumber ?? ''),
      customerNumber: String(row.customerNumber ?? ''),
      status: String(row.status ?? ''),
      rowVersion: row.rowVersion,
    });
  }

  async function deleteCustomer(row: Row) {
    if (typeof row.id !== 'string' || typeof row.rowVersion !== 'string') return;
    const result = await confirmAndDeleteCustomer(row.id, String(row.displayName ?? row.customerNumber ?? ''), row.rowVersion);
    if (!result) return;
    setNotice(result.message);
    if (result.deleted || result.unknown) setReloadKey(current => current + 1);
  }

  function customerRowActions(row: Row): RowActionItem[] {
    const canOpenRowProfile = canOpenProfile && typeof row.id === 'string';
    const items: RowActionItem[] = [];
    if (canOpenRowProfile) {
      items.push({ id: 'profile', label: 'پروندهٔ مشتری', onSelect: () => onOpenCustomer!(String(row.id)) });
    }
    if (canManageCustomers && canReadCustomers && onStartSetup && typeof row.id === 'string' && needsSetup(row)) {
      items.push({ id: 'setup', label: 'راه‌اندازی گام‌به‌گام', onSelect: () => onStartSetup(String(row.id)) });
    }
    if (canProvisionCustomers && typeof row.id === 'string') {
      items.push({ id: 'provisioning', label: 'تنظیم راه‌اندازی نصب', onSelect: () => openProvisioning(row) });
    }
    if (canManageCustomers) {
      items.push({ id: 'edit', label: 'ویرایش اطلاعات', onSelect: () => openEditCustomer(row) });
      if (onFormRoute && typeof row.id === 'string') {
        items.push({ id: 'edit-tab', label: 'ویرایش در تب جدید', onSelect: () => { window.open(buildVendorHash('customers', { form: 'edit', recordId: String(row.id) }), '_blank', 'noopener'); } });
      }
    }
    if (canChangeCustomerStatus && (row.status === 'Active' || row.status === 'Suspended')) {
      items.push({
        id: 'status',
        label: row.status === 'Active' ? 'غیرفعال‌کردن مشتری' : 'فعال‌کردن مجدد مشتری',
        destructive: row.status === 'Active',
        onSelect: () => openCustomerStatus(row),
      });
    }
    if (canManageCustomers && typeof row.rowVersion === 'string') {
      // D-173: a confirmed installation is recorded permanently, so the removal action is disabled
      // here and the server refuses the call anyway.
      const confirmed = row.lockInstallationStatus === 'Confirmed';
      items.push({
        id: 'delete', label: 'حذف مشتری', destructive: true, disabled: confirmed,
        ...(confirmed ? { disabledReason: 'نصب قفل این مشتری تأیید شده است و امکان حذف آن وجود ندارد.' } : {}),
        onSelect: () => void deleteCustomer(row),
      });
    }
    return items;
  }

  return <section className="space-y-5" aria-labelledby="business-page-title" dir="rtl">
    {openForm ? <div className="flex flex-wrap items-center gap-3">
      <Button type="button" variant="outline" onClick={leaveForm} disabled={subsystemsSaving}><ArrowRight size={16} aria-hidden="true"/> بازگشت به فهرست</Button>
      <div className="me-auto">
        <h1 ref={formTitleRef} tabIndex={-1} id="business-page-title" className="mt-1 outline-none text-2xl font-bold text-[#193b57]">{resource.title}</h1>
        <p className="text-sm font-semibold text-muted-foreground">{openForm}</p>
      </div>
      {showCustomerForm && !editingCustomer && onStartSetup && canReadCustomers && <Button type="button" variant="outline" onClick={() => onStartSetup()}><Rocket size={16} aria-hidden="true"/> راه‌اندازی گام‌به‌گام</Button>}
      {/* Offered only when the new tab can load the same record: a new form, or a customer edit. */}
      {routeForm && (routeForm.mode === 'new' || section === 'customers') && <a className="inline-flex min-h-11 items-center gap-2 rounded-md px-3 text-sm text-[#0f6a73] hover:underline" target="_blank" rel="noopener noreferrer"
        href={buildVendorHash(section, { form: routeForm.mode, ...(routeForm.recordId ? { recordId: routeForm.recordId } : {}) })}>
        <ExternalLink size={16} aria-hidden="true"/> باز کردن در تب جدید</a>}
    </div> : <div className="flex flex-wrap items-start justify-between gap-3">
      <div>
        <span className="eyebrow">مدیریت تجاری</span>
        <h1 ref={formTitleRef} tabIndex={-1} id="business-page-title" className="mt-1 outline-none text-2xl font-bold text-[#193b57]">{resource.title}</h1>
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
    </div>}

    {notice && <p role="status" className="text-sm text-muted-foreground">{notice}</p>}
    {Object.entries(issueErrors).filter(([, message]) => message).map(([id, message]) =>
      <p key={id} role="alert" className="text-sm leading-7 text-destructive">{message}</p>)}
    <Suspense fallback={<p role="status" className="py-3 text-sm text-muted-foreground">در حال بارگذاری فرم…</p>}>
      {showCustomerForm && canManageCustomers && <FormScope key={editingCustomer?.id ?? 'new'}>{isCurrent => <CustomerForm key={editingCustomer?.id ?? 'new'} {...(editingCustomer ? { initial: editingCustomer } : {})} onCancel={closeCustomerForm} onSaved={() => customerSaved(isCurrent())} />}</FormScope>}
      {provisioningCustomer && canKeepProvisioningFormMounted && (section === provisioningOriginSection || retainedHopSection === section) &&
        <ProvisioningForm customerId={provisioningCustomer.id} customerName={provisioningCustomer.name} defaultCompanyName={provisioningCustomer.name} onCancel={closeProvisioningForm} onSaved={provisioningSaved} canRequestApproval={permissions.includes('vendor.approvals.request')} canExportPackage={permissions.includes('vendor.customers.read') && permissions.includes('vendor.installations.read')} {...(onNavigateSection ? { onNavigateSection: (target: 'installations' | 'licenses') => onNavigateSection(target, { onAccepted: () => setRetainedHopSection(target) }) } : {})} />}
      {showInstallationForm && canManageInstallations && <FormScope key={editingInstallation?.id ?? 'new'}>{isCurrent => <InstallationForm key={editingInstallation?.id ?? 'new'} {...(editingInstallation ? { initial: editingInstallation } : {})} canReadCustomers={canReadCustomers} onCancel={closeInstallationForm} onSaved={() => installationSaved(isCurrent())} />}</FormScope>}
      {showContractForm && canManageContracts && <FormScope key={editingContract?.id ?? 'new'}>{isCurrent => <ContractForm key={editingContract?.id ?? 'new'} {...(editingContract ? { initial: editingContract } : {})} canReadCustomers={canReadCustomers} onCancel={closeContractForm} onSaved={() => contractSaved(isCurrent())} />}</FormScope>}
      {subsystemsLicense && canManageLicenses && <LicenseSubsystems key={subsystemsLicense.id} license={subsystemsLicense}
        onClose={changed => { setSubsystemsSaving(false); setSubsystemsLicense(null); if (changed) setReloadKey(current => current + 1); }}
        onSavingChange={setSubsystemsSaving} />}
      {showLicenseForm && canManageLicenses && <FormScope key={editingLicense?.id ?? 'new'}>{isCurrent => <LicenseForm key={editingLicense?.id ?? 'new'} {...(editingLicense ? { initial: editingLicense } : {})}
        canReadCustomers={canReadCustomers} canReadContracts={canReadContracts} canReadInstallations={canReadInstallations}
        onCancel={closeLicenseForm} onSaved={saved => licenseSaved(isCurrent(), saved)} />}</FormScope>}
    </Suspense>

    {!openForm && <Card>
      <CardHeader className="border-b">
        <CardTitle>{resource.title}</CardTitle>
        <CardDescription>اطلاعات از API سامانه خوانده می‌شود؛ دادهٔ نمونه یا ساختگی نمایش داده نمی‌شود.</CardDescription>
      </CardHeader>
      <CardContent className="pt-4">
        <div className="mb-4 flex flex-wrap items-end justify-between gap-3">
          <div className="flex flex-wrap items-end gap-3">
            <label className="flex flex-col gap-1 text-xs text-muted-foreground">
              جست‌وجو در این صفحه
              <input
                type="search"
                aria-label="جست‌وجو در این صفحه"
                className="h-9 w-56 rounded-md border border-input bg-background px-3 text-sm text-foreground"
                value={query}
                onChange={event => setQuery(event.target.value)}
                placeholder="نام، شماره، راه‌اندازی"
              />
            </label>
            {section === 'customers' && <>
              <label className="flex flex-col gap-1 text-xs text-muted-foreground">
                وضعیت مشتری
                <select aria-label="فیلتر وضعیت مشتری" className="h-9 min-w-36 rounded-md border border-input bg-background px-2 text-sm text-foreground"
                  value={customerStatusFilter} onChange={event => setCustomerStatusFilter(event.target.value)}>
                  <option value="all">همهٔ وضعیت‌ها</option>
                  <option value="Active">فعال</option>
                  <option value="Suspended">غیرفعال</option>
                </select>
              </label>
              <label className="flex flex-col gap-1 text-xs text-muted-foreground">
                وضعیت راه‌اندازی
                <select aria-label="فیلتر وضعیت راه‌اندازی" className="h-9 min-w-44 rounded-md border border-input bg-background px-2 text-sm text-foreground"
                  value={setupStatusFilter} onChange={event => setSetupStatusFilter(event.target.value)}>
                  <option value="all">همهٔ وضعیت‌ها</option>
                  <option value="none">بدون راه‌اندازی</option>
                  <option value="InProgress">در حال راه‌اندازی</option>
                  <option value="Completed">تکمیل‌شده</option>
                  <option value="Cancelled">لغوشده</option>
                </select>
              </label>
            </>}
          </div>
          {(query.trim() || customerStatusFilter !== 'all' || setupStatusFilter !== 'all') && visibleData ? (
            <span role="status" className="text-xs text-muted-foreground">
              {new Intl.NumberFormat('fa-IR').format(filteredItems.length)} نتیجه از{' '}
              {new Intl.NumberFormat('fa-IR').format(visibleData.items.length)} رکورد همین صفحه
            </span>
          ) : null}
        </div>
        {listLoading ? <div className="flex min-h-36 items-center justify-center gap-3 text-sm text-muted-foreground" role="status"><LoaderCircle className="animate-spin" size={20}/> در حال دریافت اطلاعات…</div>
        : error ? <div className="flex min-h-36 flex-col items-center justify-center gap-3 text-center" role="alert"><AlertCircle className="text-destructive" size={26}/><p className="max-w-xl text-sm leading-7 text-destructive">{error}</p><Button type="button" variant="outline" onClick={() => { setError(''); setLoading(true); setReloadKey(current => current + 1); }}>تلاش دوباره</Button></div>
        : !visibleData || visibleData.items.length === 0 ? <div className="flex min-h-36 flex-col items-center justify-center gap-2 text-center"><span className="text-sm font-semibold">رکوردی برای نمایش وجود ندارد</span><p className="text-sm text-muted-foreground">پس از ثبت اطلاعات، موارد در این فهرست نمایش داده می‌شوند.</p></div>
        : filteredItems.length === 0 ? <div className="flex min-h-36 flex-col items-center justify-center gap-2 text-center" role="status"><span className="text-sm font-semibold">رکوردی با این جست‌وجو و فیلترها پیدا نشد</span><p className="text-sm text-muted-foreground">جست‌وجو و فیلترها فقط رکوردهای همین صفحه را بررسی می‌کنند؛ فیلترها را تغییر دهید یا صفحهٔ دیگری را ببینید.</p></div>
        : <div className="overflow-x-auto">
          <table className="w-full min-w-[900px] border-separate border-spacing-0 text-right text-sm">
            <thead><tr>{resource.columns.map(column => {
              const sortKey = section === 'customers' && ['customerNumber', 'legalName', 'displayName', 'status', 'setupSummary', 'createdAtUtc'].includes(column.key)
                ? column.key as CustomerSortKey : null;
              const activeSort = sortKey && customerSort?.key === sortKey ? customerSort.direction : null;
              return <th key={column.key} scope="col" aria-sort={activeSort === 'asc' ? 'ascending' : activeSort === 'desc' ? 'descending' : 'none'}
                className="border-b border-border bg-muted/60 px-4 py-3 font-semibold text-muted-foreground">
                {sortKey ? <button type="button" className="inline-flex items-center gap-1 rounded focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring"
                  onClick={() => toggleCustomerSort(sortKey)} aria-label={`مرتب‌سازی بر اساس ${column.label}`}>
                  {column.label}<span aria-hidden="true">{activeSort === 'asc' ? '↑' : activeSort === 'desc' ? '↓' : '↕'}</span>
                </button> : column.label}
              </th>;
            })}{(canManageCustomers || canManageInstallations || canManageContracts || canManageLicenses || canProvisionCustomers || canOpenProfile) && <th scope="col" className="border-b border-border bg-muted/60 px-4 py-3 font-semibold text-muted-foreground">عملیات</th>}</tr></thead>
            <tbody>{filteredItems.map((row, index) => <tr key={String(row.id ?? row.customerNumber ?? row.installationCode ?? row.contractNumber ?? row.licenseNumber ?? index)} className="hover:bg-muted/30">
              {resource.columns.map(column => <td key={column.key} className="border-b border-border px-4 py-3 text-foreground">
                {column.kind === 'setupSummary' ? (() => {
                  const summary = setupSummaryFor(row);
                  if (!summary) return <span className="text-xs text-muted-foreground">وضعیت در دسترس نیست</span>;
                  const percent = progressPercent(summary.verifiedSteps);
                  const lastVerified = [...summary.verifiedSteps].sort((left, right) => right - left)[0];
                  const lastStep = SETUP_STEPS.find(step => step.step === lastVerified);
                  const customerName = String(row.displayName ?? row.legalName ?? row.customerNumber ?? 'مشتری');
                  return <div className="min-w-48 space-y-1.5">
                    <div className="flex flex-wrap items-center gap-2">
                      <span className="rounded-full border border-border bg-muted px-2 py-0.5 text-xs">{setupStatusLabel(summary)}</span>
                      <span className="text-xs text-muted-foreground">نرم‌افزار: {softwareStatusLabels[summary.softwareStatus] ?? 'نامشخص'}</span>
                    </div>
                    <div className="flex items-center gap-2">
                      <div className="h-2 flex-1 overflow-hidden rounded-full bg-muted" role="progressbar"
                        aria-label={`پیشرفت راه‌اندازی ${customerName}`} aria-valuemin={0} aria-valuemax={100} aria-valuenow={percent}>
                        <div className="h-full rounded-full bg-primary transition-[width]" style={{ width: `${percent}%` }} />
                      </div>
                      <span className="text-xs font-semibold tabular-nums">{new Intl.NumberFormat('fa-IR').format(percent)}٪</span>
                    </div>
                    <p className="text-[11px] leading-5 text-muted-foreground">
                      {lastStep ? `آخرین مرحلهٔ تأییدشده: ${new Intl.NumberFormat('fa-IR').format(lastStep.step)}. ${lastStep.title}` : 'هنوز مرحله‌ای تأیید نشده است.'}
                    </p>
                  </div>;
                })() : formatValue(cellValue(row, column), column.kind)}
              </td>)}
              {(canManageCustomers || canManageInstallations || canManageContracts || canManageLicenses || canProvisionCustomers || canOpenProfile) && <td className="border-b border-border px-4 py-3">{section === 'customers' ? <RowActionsMenu triggerLabel={`عملیات مشتری ${String(row.displayName ?? row.customerNumber ?? '')}`} items={customerRowActions(row)} /> : <div className="flex flex-wrap gap-2">
                {canOpenProfile && typeof row.id === 'string' && <Button type="button" variant="outline" size="sm" onClick={() => onOpenCustomer!(String(row.id))} aria-label={`پروندهٔ مشتری ${String(row.displayName ?? row.customerNumber ?? '')}`}><FolderOpen size={15}/> پرونده</Button>}
                {canManageCustomers && canReadCustomers && onStartSetup && typeof row.id === 'string' && needsSetup(row) && <Button type="button" variant="outline" size="sm" onClick={() => onStartSetup(String(row.id))} aria-label={`راه‌اندازی گام‌به‌گام مشتری ${String(row.displayName ?? row.customerNumber ?? '')}`}><Rocket size={15}/> راه‌اندازی گام‌به‌گام</Button>}
                {canManageCustomers && <Button type="button" variant="outline" size="sm" onClick={() => openEditCustomer(row)} aria-label={`ویرایش مشتری ${String(row.displayName ?? row.customerNumber ?? '')}`}><Pencil size={15}/> ویرایش</Button>}
                 {canProvisionCustomers && <Button type="button" variant="outline" size="sm" onClick={() => openProvisioning(row)} aria-label={`تنظیم راه‌اندازی مشتری ${String(row.displayName ?? row.customerNumber ?? '')}`}>راه‌اندازی اولیه</Button>}
                {canManageInstallations && <Button type="button" variant="outline" size="sm" onClick={() => openEditInstallation(row)} aria-label={`ویرایش نصب ${String(row.name ?? row.installationCode ?? '')}`}><Pencil size={15}/> ویرایش</Button>}
                {canManageInstallations && canRequestApprovals && (row.status === 'Active' || row.status === 'Suspended') && <Button type="button" variant="outline" size="sm" disabled={statusBusyId === row.id || Boolean(statusBusyId)} onClick={() => changeInstallationStatus(row)} aria-label={row.status === 'Active' ? `تعلیق نصب ${String(row.name ?? '')}` : `فعال‌سازی نصب ${String(row.name ?? '')}`}>{statusBusyId === row.id ? 'در حال ثبت…' : row.status === 'Active' ? 'تعلیق' : 'فعال‌سازی'}</Button>}
                {canManageContracts && row.status === 'Draft' && <Button type="button" variant="outline" size="sm" onClick={() => openEditContract(row)} aria-label={`ویرایش قرارداد ${String(row.contractNumber ?? '')}`}><Pencil size={15}/> ویرایش</Button>}
                {canManageLicenses && permissions.includes('vendor.licenses.issue') && row.status === 'Issued' && row.formatVersion === 1 && typeof row.id === 'string' && typeof row.rowVersion === 'string' && <Button type="button" variant="outline" size="sm" onClick={() => setSubsystemsLicense({ id: String(row.id), number: String(row.licenseNumber ?? ''), rowVersion: String(row.rowVersion), subsystems: Array.isArray(row.subsystems) ? row.subsystems.filter((item): item is string => typeof item === 'string') : [] })} aria-label={`زیرسیستم‌های لایسنس ${String(row.licenseNumber ?? '')}`}>زیرسیستم‌ها</Button>}
                {canManageLicenses && permissions.includes('vendor.licenses.issue') && row.status === 'Draft' && typeof row.id === 'string' && <Button type="button" variant="outline" size="sm" disabled={issuing.includes(row.id)} onClick={() => void autoIssue(String(row.id))} aria-label={`صدور لایسنس ${String(row.licenseNumber ?? '')}`}>صدور</Button>}
                {canManageLicenses && permissions.includes('vendor.licenses.issue') && row.status === 'Issued' && typeof row.id === 'string' && typeof row.installationId === 'string' && typeof row.customerId === 'string' && Array.isArray(row.companies) && row.companies.length > 0 && <Button type="button" variant="outline" size="sm" disabled={issuing.includes(row.id)} onClick={() => void downloadBundle(row)} aria-label={`فایل راه‌اندازی کامل لایسنس ${String(row.licenseNumber ?? '')}`}><Download size={15}/> فایل کامل</Button>}
                {canManageLicenses && row.status === 'Draft' && <Button type="button" variant="outline" size="sm" onClick={() => openEditLicense(row)} aria-label={`ویرایش لایسنس ${String(row.licenseNumber ?? '')}`}><Pencil size={15}/> ویرایش</Button>}
              </div>}</td>}
            </tr>)}</tbody>
          </table>
        </div>}
        {!listLoading && !error && visibleData && <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-border pt-4">
          <div className="flex flex-wrap items-center gap-3 text-xs text-muted-foreground">
            <span>تعداد کل: <b className="text-foreground">{new Intl.NumberFormat('fa-IR').format(visibleData.totalCount)}</b></span>
            <label className="flex items-center gap-2">تعداد در صفحه
              <select aria-label="تعداد در صفحه" className="h-9 rounded-md border border-input bg-background px-2 text-foreground" value={pageSize} onChange={event => changePageSize(event.target.value)}>
                <option value={25}>۲۵</option><option value={50}>۵۰</option><option value={100}>۱۰۰</option>
              </select>
            </label>
            <span>صفحه {visibleData.totalPages === 0 ? '—' : new Intl.NumberFormat('fa-IR').format(visibleData.page)} از {visibleData.totalPages === 0 ? '—' : new Intl.NumberFormat('fa-IR').format(visibleData.totalPages)}</span>
          </div>
          <div className="flex items-center gap-2">
            <Button type="button" variant="outline" size="sm" disabled={!visibleData.hasPreviousPage || listLoading} onClick={() => setPage(current => Math.max(1, current - 1))}><ChevronRight size={16}/> قبلی</Button>
            <Button type="button" variant="outline" size="sm" disabled={!visibleData.hasNextPage || listLoading} onClick={() => setPage(current => current + 1)}>بعدی <ChevronLeft size={16}/></Button>
          </div>
        </div>}
      </CardContent>
    </Card>}

    <CustomerStatusDialog
      customer={statusTarget}
      generation={statusGeneration}
      {...(canReadApprovals && onOpenApprovals ? { onOpenApprovals } : {})}
      retainedApproval={statusTarget ? statusApprovals[statusTarget.id] ?? null : null}
      onClose={closeCustomerStatus}
      onApprovalRetained={retainCustomerStatusApproval}
      onCustomerChanged={() => invalidateCustomerRows()}
      onCompleted={(message, customerId, generation) => {
        // Both checks matter: the generation rejects an answer of a cycle that was closed (even for
        // the same customer), and the id rejects an answer for another row. An obsolete completion
        // must not close the current dialog, overwrite its notice, or refresh the list a second time
        // (the real change already invalidated it through `onCustomerChanged`).
        if (generation !== statusGenerationRef.current) return;
        if (statusTarget?.id !== customerId) return;
        setNotice(message);
        setData(null);
        setLoading(true);
        setReloadKey(current => current + 1);
        // Close and invalidate in one step so a duplicate late answer of this cycle is ignored too.
        closeCustomerStatus();
      }}
    />
  </section>;
}
