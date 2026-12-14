import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react';
import {
  Activity,
  ChevronLeft,
  ChevronRight,
  Clock,
  Download,
  Eye,
  FileCheck2,
  Loader2,
  Lock,
  Plus,
  RefreshCw,
  Search,
  Send,
  ShieldCheck,
  Unlock,
  Upload,
  XCircle,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import { FormField, InlineAlert, ModalDialog, TextInput } from '@/components/ui/form-primitives';
import { JalaliDateField, useDateFieldValidity } from '@/components/ui/JalaliDateField';
import { formatDateTime } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { commonStatusMessage, GET_INIT } from '@/lib/vendorApi';

type FailureReasonReportItemDto = {
  errorCode: string;
  count: number;
};

type InstallationStatusReportItemDto = {
  installationId: string;
  installationCode: string;
  installationName: string;
  customerDisplayName: string;
  effectiveControlState: string;
  totalCommands: number;
  appliedCommands: number;
  pendingCommands: number;
  failedCommands: number;
  lastCommandAtUtc: string;
};

type CompanyStatusReportItemDto = {
  installationId: string;
  installationCode: string;
  customerDisplayName: string;
  companyReference: string;
  effectiveControlState: string;
  totalCommands: number;
  appliedCommands: number;
  lastCommandAtUtc: string;
};

type AuditEventItemDto = {
  id: string;
  actionCode: string;
  actorUserId: string | null;
  correlationId: string | null;
  eventHash: string;
  previousHash: string;
  occurredAtUtc: string;
};

type SummaryDto = {
  generatedAtUtc: string;
  totalCount: number;
  issuedCount: number;
  deliveredCount: number;
  expiredCount: number;
  supersededCount: number;
  lockCount: number;
  unlockCount: number;
  signerConfigured: boolean;
  trustedKeyCount: number;
  readyToIssue: boolean;
  appliedCount?: number;
  failedCount?: number;
  rejectedCount?: number;
  averageExecutionMilliseconds?: number | null;
  averageDeliveryLatencySeconds?: number | null;
  averageAckLatencySeconds?: number | null;
  failureReasons?: FailureReasonReportItemDto[] | null;
  installationStatuses?: InstallationStatusReportItemDto[] | null;
  companyStatuses?: CompanyStatusReportItemDto[] | null;
};

type CommandListItemDto = {
  id: string;
  commandId: string;
  customerId: string;
  customerReference: string;
  customerDisplayName: string;
  installationId: string;
  installationCode: string;
  installationName: string;
  companyReference: string | null;
  licenseId: string | null;
  licenseSequence: number | null;
  sequence: number;
  action: 'lock' | 'unlock';
  persistedStatus: string;
  effectiveStatus: string;
  isExpired: boolean;
  isSuperseded: boolean;
  reasonCode: string;
  referenceDocument: string | null;
  keyId: string;
  issuedByUserName: string;
  issuedAtUtc: string;
  expiresAtUtc: string;
  lastExportedAtUtc: string | null;
  exportCount: number;
  deliveredAtUtc: string | null;
  supersededAtUtc: string | null;
  canExport: boolean;
  canMarkDelivered: boolean;
  canSupersede: boolean;
  rowVersion: string;
  acknowledgementId?: string | null;
  acknowledgementResult?: string | null;
  acknowledgementErrorCode?: string | null;
  processingMilliseconds?: number | null;
  acknowledgedAtUtc?: string | null;
  canImportAcknowledgement?: boolean;
};

type CommandHistoryItemDto = {
  id: string;
  eventType: string;
  fromStatus: string | null;
  toStatus: string;
  actorUserId: string | null;
  actorUserName: string | null;
  note: string | null;
  correlationId: string | null;
  occurredAtUtc: string;
};

type CommandDetailDto = CommandListItemDto & {
  customerLegalName: string;
  reasonNote: string | null;
  payloadSha256: string;
  algorithm: string;
  issuedByUserId: string;
  supersededByCommandId: string | null;
  history: CommandHistoryItemDto[];
  acknowledgementTenantId?: string | null;
  acknowledgementKeyId?: string | null;
  processingStartedAtUtc?: string | null;
  processingCompletedAtUtc?: string | null;
  hasSignedAcknowledgement?: boolean;
};

type PageResponse<T> = {
  items: T[];
  page: number;
  pageSize: number;
  totalCount: number;
  totalPages: number;
  hasPreviousPage: boolean;
  hasNextPage: boolean;
};

type CustomerOptionDto = {
  id: string;
  customerNumber: string;
  displayName: string;
  legalName: string;
  status: string;
};

type InstallationOptionDto = {
  id: string;
  customerId: string;
  installationCode: string;
  name: string;
  environment: string;
  status: string;
};

type LicenseOptionDto = {
  id: string;
  licenseNumber: string;
  productCode: string;
  lastIssuedSequence: number;
  status: string;
};

type CompanyOptionDto = {
  companyReference: string;
  displayName: string | null;
};

type OpenCommandWarningDto = {
  id: string;
  commandId: string;
  sequence: number;
  action: string;
  status: string;
  companyReference: string | null;
  expiresAtUtc: string;
};

type TargetsDto = {
  customers: CustomerOptionDto[];
  installations: InstallationOptionDto[];
  licenses: LicenseOptionDto[];
  companies: CompanyOptionDto[];
  openCommands: OpenCommandWarningDto[];
  standardReasonCodes: string[];
  defaultLifetimeHours: number;
  maxLifetimeHours: number;
  signerConfigured: boolean;
  trustedKeyCount: number;
  readyToIssue: boolean;
};

const REASON_LABELS: Record<string, string> = {
  non_payment: 'عدم پرداخت / بدهی معوق',
  contract_breach: 'نقض مفاد قرارداد',
  security_incident: 'حادثه یا ریسک امنیتی',
  customer_request: 'درخواست رسمی مشتری',
  manual_maintenance: 'نگهداری یا بررسی فنی',
  payment_settled: 'تسویه مالی و رفع معوقه',
  compliance_cleared: 'رفع مغایرت و تأیید انطباق',
  incident_resolved: 'رفع حادثه امنیتی',
};

const STATUS_META: Record<string, { label: string; badgeClass: string }> = {
  Issued: { label: 'صادرشده', badgeClass: 'vw-badge vw-badge-info' },
  Delivered: { label: 'تحویل‌شده (در انتظار اعمال مشتری)', badgeClass: 'vw-badge vw-badge-warning' },
  Applied: { label: 'اجراشده و تأییدشده (ACK)', badgeClass: 'vw-badge vw-badge-success' },
  Acknowledged: { label: 'تأییدشده توسط مشتری', badgeClass: 'vw-badge vw-badge-success' },
  Failed: { label: 'اجرا ناموفق (قابل تلاش مجدد)', badgeClass: 'vw-badge vw-badge-danger' },
  Rejected: { label: 'ردشده سمت مشتری', badgeClass: 'vw-badge vw-badge-danger' },
  Expired: { label: 'منقضی', badgeClass: 'vw-badge vw-badge-danger' },
  Superseded: { label: 'جایگزین‌شده / ابطال‌شده', badgeClass: 'vw-badge' },
};

const HISTORY_EVENT_LABELS: Record<string, string> = {
  Issued: 'صدور و امضای فرمان',
  Exported: 'دانلود فایل امضاشده (خروجی آفلاین)',
  Delivered: 'ثبت تحویل به مشتری',
  Applied: 'اعمال موفق سمت مشتری (رسید امضاشده)',
  Acknowledged: 'تأیید رسید امضاشده مشتری',
  Failed: 'خطای اجرای سمت مشتری (رسید امضاشده)',
  Rejected: 'رد فرمان سمت مشتری (رسید امضاشده)',
  Superseded: 'جایگزینی / ابطال در پنل فروشنده',
  Expired: 'انقضای مهلت اعتبار',
  AcknowledgementRejected: 'رد رسید نامعتبر',
};

const ACK_ERROR_LABELS: Record<string, string> = {
  vendor_command_apply_failed: 'خطای داخلی هنگام اجرای فرمان سمت مشتری',
  vendor_command_expired: 'فرمان پیش از دریافت یا اجرا منقضی شده بود',
  vendor_command_sequence_invalid: 'شماره ترتیب فرمان نامعتبر یا قدیمی بود',
  vendor_command_replay_detected: 'تکرار فرمان (Replay) شناسایی و مسدود شد',
  vendor_command_binding_mismatch: 'عدم انطباق شناسه مشتری، نصب یا شرکت',
  vendor_command_signature_invalid: 'امضای دیجیتال نامعتبر بود',
};

const REASON_CODE_REGEX = /^[A-Za-z0-9._-]{1,64}$/;

function mapErrorCode(status: number, code?: string): string {
  switch (code) {
    case 'invalid_antiforgery_token':
      return 'نشانه امنیتی فرم منقضی شده است؛ صفحه را تازه‌سازی و دوباره تلاش کنید.';
    case 'operational_command_signing_unavailable':
      return 'سرویس امضای فرمان‌های عملیاتی غیرفعال است (Fail-Closed). کلید اختصاصی امضا باید در تنظیمات میزبان فعال شود.';
    case 'operational_command_signing_trust_unavailable':
      return 'کلید عمومی امضاکننده در Trust Store فرمان‌های عملیاتی (OperationalCommandSigningTrust:Keys) ثبت یا معتبر نیست.';
    case 'operational_command_signature_verification_failed':
      return 'راستی‌آزمایی امضای دیجیتال فرمان ناموفق بود؛ فرمان ذخیره نشد.';
    case 'operational_command_open_duplicate':
      return 'برای این نصب و محدوده یک فرمان باز مشابه وجود دارد. برای صدور مجدد، گزینه «جایگزینی فرمان‌های باز قبلی» را فعال کنید.';
    case 'operational_command_open_conflict':
      return 'برای این نصب و محدوده یک فرمان باز متضاد وجود دارد. برای صدور فرمان جدید، گزینه «جایگزینی فرمان‌های باز قبلی» را فعال کنید.';
    case 'operational_command_expired':
      return 'مهلت اعتبار این فرمان پایان یافته و دیگر قابل خروجی یا تغییر وضعیت نیست.';
    case 'operational_command_not_exportable':
      return 'این فرمان به دلیل وضعیت فعلی قابل خروجی گرفتن نیست.';
    case 'operational_command_integrity_failed':
      return 'بررسی یکپارچگی و امضای بسته ذخیره‌شده ناموفق بود؛ خروجی فایل مسدود شد.';
    case 'stale_operational_command_version':
      return 'وضعیت این فرمان هم‌زمان تغییر کرده است؛ جزئیات را تازه‌سازی و دوباره اقدام کنید.';
    case 'company_reference_not_bound_to_installation':
      return 'شرکت انتخاب‌شده به این نصب متصل نیست.';
    case 'license_not_issued':
    case 'license_installation_mismatch':
      return 'لایسنس انتخاب‌شده برای این نصب صادر یا معتبر نیست.';
    case 'customer_status_not_eligible':
    case 'installation_status_not_eligible':
      return 'وضعیت مشتری یا نصب برای صدور فرمان عملیاتی مجاز نیست.';
    case 'invalid_command_reason_code':
      return 'کد دلیل معتبر نیست (فقط حروف انگلیسی، ارقام، نقطه، خط تیره و زیرخط تا ۶۴ نویسه).';
    case 'invalid_command_lifetime':
      return 'مدت اعتبار فرمان باید بین ۱ تا ۷۲ ساعت باشد.';
    case 'acknowledgement_key_untrusted':
      return 'کلید امضای رسید در Trust Store فروشنده معتبر نیست یا ابطال شده است.';
    case 'acknowledgement_key_scope_mismatch':
      return 'کلید امضای رسید برای این مشتری/نصب مجاز نیست.';
    case 'acknowledgement_conflict':
    case 'acknowledgement_id_replay':
    case 'acknowledgement_state_conflict':
      return 'رسید ارسال‌شده با وضعیت فعلی فرمان یا رسید ثبت‌شده قبلی تعارض دارد و تغییری اعمال نشد.';
    case 'invalid_acknowledgement_envelope':
    case 'acknowledgement_verification_failed':
      return 'ساختار یا امضای رمزنگاری‌شده رسید نامعتبر است.';
    default:
      return commonStatusMessage(status) ?? 'عملیات انجام نشد؛ لطفاً ورودی‌ها را بررسی و دوباره تلاش کنید.';
  }
}

async function readErrorMessage(response: Response): Promise<string> {
  let code: string | undefined;
  try {
    const body = (await response.json()) as { error?: unknown; errorCode?: unknown; userMessage?: unknown; message?: unknown };
    if (response.status >= 500) {
      // Never render a raw server text on a failure: the curated userMessage is shown instead.
      if (typeof body.userMessage === 'string' && body.userMessage.trim()) return body.userMessage;
      if (typeof body.message === 'string' && body.message.trim()) return body.message;
    }
    if (typeof body.errorCode === 'string' && body.errorCode) code = body.errorCode;
    else if (typeof body.error === 'string') code = body.error;
  } catch {
    // Non-JSON error body; fall back to HTTP status mapping.
  }
  return mapErrorCode(response.status, code);
}

async function fetchCsrfToken(): Promise<string> {
  const response = await fetch('/api/auth/antiforgery', GET_INIT);
  if (!response.ok) throw new Error(await readErrorMessage(response));
  const data = (await response.json()) as { requestToken?: string };
  if (!data.requestToken) throw new Error('توکن امنیتی سرور دریافت نشد.');
  return data.requestToken;
}

function parseDownloadFilename(contentDisposition: string | null, fallback: string): string {
  if (!contentDisposition) return fallback;
  const match = /filename="?([^";]+)"?/i.exec(contentDisposition);
  return match?.[1] ? match[1] : fallback;
}

function isoDateToUtcRange(dateIso: string, endOfDay: boolean): string {
  return endOfDay ? `${dateIso}T23:59:59.999Z` : `${dateIso}T00:00:00.000Z`;
}

export function VendorOperationalCommands({ permissions }: { permissions: string[] }) {
  const canRead = permissions.includes('vendor.operational-commands.read');
  const canIssue = permissions.includes('vendor.operational-commands.issue');

  const [summary, setSummary] = useState<SummaryDto | null>(null);
  const [pageData, setPageData] = useState<PageResponse<CommandListItemDto> | null>(null);
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(25);
  const [searchInput, setSearchInput] = useState('');
  const [appliedSearch, setAppliedSearch] = useState('');
  const [statusFilter, setStatusFilter] = useState('');
  const [actionFilter, setActionFilter] = useState('');
  const [companyScopeFilter, setCompanyScopeFilter] = useState('');
  const [sortBy, setSortBy] = useState('issuedAtUtc');
  const [sortDir, setSortDir] = useState<'desc' | 'asc'>('desc');
  const [fromDateIso, setFromDateIso] = useState('');
  const [toDateIso, setToDateIso] = useState('');
  const [activeReportTab, setActiveReportTab] = useState<'installations' | 'companies' | 'failures'>('installations');
  const filterDates = useDateFieldValidity();

  const [loading, setLoading] = useState(canRead);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  const [exportingId, setExportingId] = useState<string | null>(null);

  // Detail modal state
  const [detailId, setDetailId] = useState<string | null>(null);
  const [detail, setDetail] = useState<CommandDetailDto | null>(null);
  const [detailLoading, setDetailLoading] = useState(false);
  const [detailError, setDetailError] = useState('');
  const [transitionNote, setTransitionNote] = useState('');
  const [transitionBusy, setTransitionBusy] = useState<'deliver' | 'supersede' | 'ack-import' | null>(null);
  const [confirmSupersede, setConfirmSupersede] = useState(false);
  const [ackJsonInput, setAckJsonInput] = useState('');
  const [ackImportNotice, setAckImportNotice] = useState('');
  const [auditItems, setAuditItems] = useState<AuditEventItemDto[]>([]);
  const [auditLoading, setAuditLoading] = useState(false);

  // Issuance wizard state
  const [wizardOpen, setWizardOpen] = useState(false);
  const [wizardStep, setWizardStep] = useState<1 | 2 | 3>(1);
  const [targets, setTargets] = useState<TargetsDto | null>(null);
  const [targetsLoading, setTargetsLoading] = useState(false);
  const [wizardError, setWizardError] = useState('');
  const [selectedCustomerId, setSelectedCustomerId] = useState('');
  const [selectedInstallationId, setSelectedInstallationId] = useState('');
  const [selectedCompanyRef, setSelectedCompanyRef] = useState('');
  const [selectedLicenseId, setSelectedLicenseId] = useState('');
  const [supersedeOpen, setSupersedeOpen] = useState(false);
  const [commandAction, setCommandAction] = useState<'lock' | 'unlock'>('lock');
  const [reasonCode, setReasonCode] = useState('non_payment');
  const [customReasonCode, setCustomReasonCode] = useState('');
  const [reasonNote, setReasonNote] = useState('');
  const [referenceDocument, setReferenceDocument] = useState('');
  const [lifetimeHours, setLifetimeHours] = useState('24');
  const [sensitiveConfirmed, setSensitiveConfirmed] = useState(false);
  const [issuing, setIssuing] = useState(false);
  const issuingRef = useRef(false);

  const loadSummary = useCallback(async () => {
    if (!canRead) return;
    try {
      const response = await fetch('/api/vendor/operational-commands/summary', GET_INIT);
      if (response.ok) {
        setSummary((await response.json()) as SummaryDto);
      }
    } catch {
      // Summary error is non-blocking if list also reports connection state.
    }
  }, [canRead]);

  const loadList = useCallback(async () => {
    if (!canRead) {
      setLoading(false);
      return;
    }
    setLoading(true);
    setError('');
    try {
      const params = new URLSearchParams({
        page: String(page),
        pageSize: String(pageSize),
      });
      if (appliedSearch) params.set('search', appliedSearch);
      if (statusFilter) params.set('status', statusFilter);
      if (actionFilter) params.set('action', actionFilter);
      if (companyScopeFilter) params.set('companyReference', companyScopeFilter);
      if (sortBy && sortBy !== 'issuedAtUtc') params.set('sortBy', sortBy);
      if (sortDir && sortDir !== 'desc') params.set('sortDir', sortDir);
      if (fromDateIso) params.set('fromUtc', isoDateToUtcRange(fromDateIso, false));
      if (toDateIso) params.set('toUtc', isoDateToUtcRange(toDateIso, true));

      const response = await fetch(`/api/vendor/operational-commands?${params.toString()}`, GET_INIT);
      if (!response.ok) {
        throw new Error(await readErrorMessage(response));
      }
      const data = (await response.json()) as PageResponse<CommandListItemDto>;
      setPageData(data);
    } catch (err) {
      setError(err instanceof Error ? err.message : 'دریافت فهرست فرمان‌های عملیاتی ناموفق بود.');
      setPageData(null);
    } finally {
      setLoading(false);
    }
  }, [canRead, page, pageSize, appliedSearch, statusFilter, actionFilter, companyScopeFilter, sortBy, sortDir, fromDateIso, toDateIso]);

  const loadAudit = useCallback(async (id: string) => {
    setAuditLoading(true);
    try {
      const response = await fetch(`/api/vendor/operational-commands/${encodeURIComponent(id)}/audit`, GET_INIT);
      if (response.ok) {
        const body = (await response.json()) as { items?: AuditEventItemDto[] };
        setAuditItems(body.items ?? []);
      }
    } catch {
      setAuditItems([]);
    } finally {
      setAuditLoading(false);
    }
  }, []);

  const loadDetail = useCallback(async (id: string) => {
    setDetailLoading(true);
    setDetailError('');
    try {
      const response = await fetch(`/api/vendor/operational-commands/${encodeURIComponent(id)}`, GET_INIT);
      if (!response.ok) throw new Error(await readErrorMessage(response));
      setDetail((await response.json()) as CommandDetailDto);
      void loadAudit(id);
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'دریافت جزئیات فرمان ناموفق بود.');
    } finally {
      setDetailLoading(false);
    }
  }, [loadAudit]);

  const loadTargets = useCallback(async (customerId: string, installationId: string) => {
    if (!canIssue) return;
    setTargetsLoading(true);
    setWizardError('');
    try {
      const params = new URLSearchParams();
      if (customerId) params.set('customerId', customerId);
      if (installationId) params.set('installationId', installationId);
      const query = params.toString();
      const response = await fetch(
        `/api/vendor/operational-commands/targets${query ? `?${query}` : ''}`,
        GET_INIT,
      );
      if (!response.ok) throw new Error(await readErrorMessage(response));
      setTargets((await response.json()) as TargetsDto);
    } catch (err) {
      setWizardError(err instanceof Error ? err.message : 'دریافت فهرست مشتریان و نصب‌ها ناموفق بود.');
    } finally {
      setTargetsLoading(false);
    }
  }, [canIssue]);

  useEffect(() => {
    void loadSummary();
  }, [loadSummary]);

  useEffect(() => {
    void loadList();
  }, [loadList]);

  const refreshAll = useCallback(async () => {
    await Promise.all([loadSummary(), loadList()]);
    if (detailId) {
      await loadDetail(detailId);
    }
  }, [loadSummary, loadList, detailId, loadDetail]);

  const openDetailModal = (id: string) => {
    setDetailId(id);
    setDetail(null);
    setDetailError('');
    setTransitionNote('');
    setConfirmSupersede(false);
    setAckJsonInput('');
    setAckImportNotice('');
    setAuditItems([]);
    void loadDetail(id);
  };

  const closeDetailModal = () => {
    setDetailId(null);
    setDetail(null);
    setDetailError('');
    setTransitionNote('');
    setConfirmSupersede(false);
    setAckJsonInput('');
    setAckImportNotice('');
    setAuditItems([]);
  };

  const handleImportAcknowledgement = async (event: FormEvent) => {
    event.preventDefault();
    if (!detail) return;
    setDetailError('');
    setAckImportNotice('');

    let parsedEnvelope: unknown;
    try {
      parsedEnvelope = JSON.parse(ackJsonInput.trim());
    } catch {
      setDetailError('محتوای JSON رسید امضاشده معتبر نیست.');
      return;
    }

    setTransitionBusy('ack-import');
    try {
      const csrf = await fetchCsrfToken();
      const response = await fetch(
        `/api/vendor/operational-commands/${encodeURIComponent(detail.id)}/acknowledgement/import`,
        {
          method: 'POST',
          credentials: 'same-origin',
          headers: {
            'Content-Type': 'application/json',
            'X-CSRF-TOKEN': csrf,
          },
          body: JSON.stringify(parsedEnvelope),
        },
      );
      if (!response.ok) throw new Error(await readErrorMessage(response));
      const ackResult = (await response.json()) as { persistedStatus: string; replayed: boolean };
      setAckJsonInput('');
      setAckImportNotice(
        ackResult.replayed
          ? 'این رسید قبلاً تأیید و ثبت شده بود (پاسخ یکتا بدون تغییر مجدد).'
          : `رسید امضاشده مشتری با موفقیت راستی‌آزمایی و با وضعیت «${STATUS_META[ackResult.persistedStatus]?.label ?? ackResult.persistedStatus}» ثبت شد.`,
      );
      await Promise.all([loadDetail(detail.id), loadSummary(), loadList()]);
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'ثبت رسید امضاشده ناموفق بود.');
    } finally {
      setTransitionBusy(null);
    }
  };

  const openWizardModal = () => {
    setWizardOpen(true);
    setWizardStep(1);
    setWizardError('');
    setSelectedCustomerId('');
    setSelectedInstallationId('');
    setSelectedCompanyRef('');
    setSelectedLicenseId('');
    setSupersedeOpen(false);
    setCommandAction('lock');
    setReasonCode('non_payment');
    setCustomReasonCode('');
    setReasonNote('');
    setReferenceDocument('');
    setLifetimeHours('24');
    setSensitiveConfirmed(false);
    void loadTargets('', '');
  };

  const closeWizardModal = () => {
    if (issuing) return;
    setWizardOpen(false);
  };

  const handleCustomerChange = (customerId: string) => {
    setSelectedCustomerId(customerId);
    setSelectedInstallationId('');
    setSelectedCompanyRef('');
    setSelectedLicenseId('');
    setSupersedeOpen(false);
    setWizardError('');
    void loadTargets(customerId, '');
  };

  const handleInstallationChange = (installationId: string) => {
    setSelectedInstallationId(installationId);
    setSelectedCompanyRef('');
    setSelectedLicenseId('');
    setSupersedeOpen(false);
    setWizardError('');
    void loadTargets(selectedCustomerId, installationId);
  };

  const handleSearchSubmit = (event: FormEvent) => {
    event.preventDefault();
    if (filterDates.hasInvalidDate) return;
    setPage(1);
    setAppliedSearch(searchInput.trim());
  };

  const resetFilters = () => {
    setSearchInput('');
    setAppliedSearch('');
    setStatusFilter('');
    setActionFilter('');
    setFromDateIso('');
    setToDateIso('');
    setPage(1);
  };

  const handleExport = async (item: Pick<CommandListItemDto, 'id' | 'installationCode' | 'sequence' | 'commandId'>) => {
    if (exportingId) return;
    setExportingId(item.id);
    setError('');
    setNotice('');
    try {
      const token = await fetchCsrfToken();
      const response = await fetch(`/api/vendor/operational-commands/${encodeURIComponent(item.id)}/export`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': token,
        },
        body: '{}',
      });
      if (!response.ok) {
        throw new Error(await readErrorMessage(response));
      }
      const blob = await response.blob();
      const fallback = `faranou-command-${item.installationCode}-seq${item.sequence}.json`;
      const filename = parseDownloadFilename(response.headers.get('Content-Disposition'), fallback);
      const url = URL.createObjectURL(blob);
      try {
        const anchor = document.createElement('a');
        anchor.href = url;
        anchor.download = filename;
        document.body.appendChild(anchor);
        anchor.click();
        anchor.remove();
      } finally {
        URL.revokeObjectURL(url);
      }
      setNotice(
        `فایل امضاشده (${filename}) دانلود شد. توجه: دانلود فایل به‌معنای اعمال سمت مشتری نیست.`,
      );
      await refreshAll();
    } catch (err) {
      const msg = err instanceof Error ? err.message : 'خروجی فایل امضاشده ناموفق بود.';
      if (detailId === item.id) {
        setDetailError(msg);
      } else {
        setError(msg);
      }
    } finally {
      setExportingId(null);
    }
  };

  const handleMarkDelivered = async () => {
    if (!detail || !canIssue || transitionBusy) return;
    setTransitionBusy('deliver');
    setDetailError('');
    try {
      const token = await fetchCsrfToken();
      const response = await fetch(`/api/vendor/operational-commands/${encodeURIComponent(detail.id)}/deliver`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': token,
        },
        body: JSON.stringify({
          rowVersion: detail.rowVersion,
          note: transitionNote.trim() || null,
        }),
      });
      if (!response.ok) throw new Error(await readErrorMessage(response));
      setTransitionNote('');
      setNotice('وضعیت فرمان به «تحویل‌شده (در انتظار اعمال سمت مشتری)» به‌روزرسانی شد.');
      await refreshAll();
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'ثبت تحویل فرمان ناموفق بود.');
    } finally {
      setTransitionBusy(null);
    }
  };

  const handleSupersede = async () => {
    if (!detail || !canIssue || transitionBusy) return;
    setTransitionBusy('supersede');
    setDetailError('');
    try {
      const token = await fetchCsrfToken();
      const response = await fetch(`/api/vendor/operational-commands/${encodeURIComponent(detail.id)}/supersede`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': token,
        },
        body: JSON.stringify({
          rowVersion: detail.rowVersion,
          note: transitionNote.trim() || null,
        }),
      });
      if (!response.ok) throw new Error(await readErrorMessage(response));
      setTransitionNote('');
      setConfirmSupersede(false);
      setNotice('فرمان در پنل فروشنده جایگزین/ابطال شد.');
      await refreshAll();
    } catch (err) {
      setDetailError(err instanceof Error ? err.message : 'ابطال/جایگزینی فرمان ناموفق بود.');
    } finally {
      setTransitionBusy(null);
    }
  };

  const resolvedReasonCode = reasonCode === '__custom__' ? customReasonCode.trim() : reasonCode;

  const validateStep1 = (): string | null => {
    if (!selectedCustomerId) return 'انتخاب مشتری الزامی است.';
    if (!selectedInstallationId) return 'انتخاب نصب معتبر برای مشتری الزامی است.';
    return null;
  };

  const validateStep2 = (): string | null => {
    if (!resolvedReasonCode || !REASON_CODE_REGEX.test(resolvedReasonCode)) {
      return 'کد دلیل معتبر وارد کنید (فقط حروف انگلیسی، ارقام، نقطه، خط تیره و زیرخط تا ۶۴ نویسه).';
    }
    const hours = Number(lifetimeHours);
    if (!Number.isInteger(hours) || hours < 1 || hours > (targets?.maxLifetimeHours ?? 72)) {
      return `مدت اعتبار باید عدد صحیح بین ۱ تا ${toPersianDigits(targets?.maxLifetimeHours ?? 72)} ساعت باشد.`;
    }
    if (reasonNote.trim().length > 500) {
      return 'توضیح تکمیلی نمی‌تواند بیشتر از ۵۰۰ نویسه باشد.';
    }
    if (referenceDocument.trim().length > 200) {
      return 'شماره سند مرجع نمی‌تواند بیشتر از ۲۰۰ نویسه باشد.';
    }
    return null;
  };

  const goNextStep = () => {
    setWizardError('');
    if (wizardStep === 1) {
      const err = validateStep1();
      if (err) {
        setWizardError(err);
        return;
      }
      setWizardStep(2);
    } else if (wizardStep === 2) {
      const err = validateStep2();
      if (err) {
        setWizardError(err);
        return;
      }
      setSensitiveConfirmed(false);
      setWizardStep(3);
    }
  };

  const handleIssueSubmit = async (event: FormEvent) => {
    event.preventDefault();
    if (issuingRef.current) return;

    const step1Err = validateStep1();
    const step2Err = validateStep2();
    if (step1Err || step2Err) {
      setWizardError(step1Err ?? step2Err ?? '');
      return;
    }
    if (!sensitiveConfirmed) {
      setWizardError('تأیید نهایی پیش از صدور فرمان امضاشده الزامی است.');
      return;
    }

    issuingRef.current = true;
    setIssuing(true);
    setWizardError('');
    try {
      const token = await fetchCsrfToken();
      const response = await fetch('/api/vendor/operational-commands', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: {
          'Content-Type': 'application/json',
          'X-CSRF-TOKEN': token,
        },
        body: JSON.stringify({
          customerId: selectedCustomerId,
          installationId: selectedInstallationId,
          action: commandAction,
          reasonCode: resolvedReasonCode,
          reasonNote: reasonNote.trim() || null,
          referenceDocument: referenceDocument.trim() || null,
          lifetimeHours: Number(lifetimeHours),
          companyReference: selectedCompanyRef || null,
          licenseId: selectedLicenseId || null,
          supersedeOpenCommands: supersedeOpen,
        }),
      });
      if (!response.ok) {
        throw new Error(await readErrorMessage(response));
      }
      const created = (await response.json()) as CommandDetailDto;
      setWizardOpen(false);
      setNotice(
        `فرمان ${created.action === 'lock' ? 'قفل' : 'رفع قفل'} با ترتیب #${toPersianDigits(created.sequence)} صادر و امضا شد. اکنون می‌توانید فایل امضاشده را برای تحویل آفلاین دانلود کنید.`,
      );
      setDetailId(created.id);
      setDetail(created);
      await Promise.all([loadSummary(), loadList()]);
    } catch (err) {
      setWizardError(err instanceof Error ? err.message : 'صدور فرمان عملیاتی ناموفق بود.');
    } finally {
      issuingRef.current = false;
      setIssuing(false);
    }
  };

  if (!canRead) {
    return (
      <InlineAlert variant="error" title="دسترسی مجاز نیست">
        حساب شما مجوز مشاهده فرمان‌های عملیاتی (<code>vendor.operational-commands.read</code>) را ندارد.
      </InlineAlert>
    );
  }

  const selectedCustomer = targets?.customers.find(c => c.id === selectedCustomerId);
  const selectedInstallation = targets?.installations.find(i => i.id === selectedInstallationId);
  const selectedCompany = targets?.companies.find(c => c.companyReference === selectedCompanyRef);
  const selectedLicense = targets?.licenses.find(l => l.id === selectedLicenseId);
  const matchingOpenCommands = (targets?.openCommands ?? []).filter(open => {
    const existingScope = open.companyReference ?? '';
    return existingScope === '' || selectedCompanyRef === '' || existingScope === selectedCompanyRef;
  });

  return (
    <section className="space-y-5" dir="rtl" aria-labelledby="vendor-opcmd-title">
      <div className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <span className="eyebrow">کنترل عملیاتی امضاشده و رسید رمزنگاری‌شده</span>
          <h1 id="vendor-opcmd-title" className="mt-1 text-xl font-extrabold text-[#0f2742]">
            مدیریت فرمان‌های عملیاتی مشتریان
          </h1>
          <p className="mt-1 text-sm text-slate-600">
            صدور، امضای رمزنگاری‌شده، تحویل آفلاین/آنلاین، راستی‌آزمایی رسیدهای امضاشده مشتری (ACK) و گزارش‌گیری وضعیت نصب‌ها و شرکت‌ها.
          </p>
        </div>
        <div className="flex flex-wrap items-center gap-2">
          <Button
            type="button"
            variant="outline"
            onClick={() => void refreshAll()}
            disabled={loading}
          >
            <RefreshCw className={`size-4 ${loading ? 'animate-spin' : ''}`} />
            <span>تازه‌سازی</span>
          </Button>
          {canIssue ? (
            <Button type="button" className="fn-primary-cta" onClick={openWizardModal}>
              <Plus className="size-4" />
              <span>صدور فرمان جدید</span>
            </Button>
          ) : null}
        </div>
      </div>

      {summary && !summary.readyToIssue ? (
        <InlineAlert variant="warning" title="امضای فرمان‌های عملیاتی در حالت Fail-Closed غیرفعال است">
          امضاکننده اختصاصی فرمان‌های عملیاتی یا Trust Store عمومی (<code>OperationalCommandSigningTrust:Keys</code>) روی سرور پیکربندی نشده است؛ تا تکمیل تنظیمات امنیتی میزبان، صدور فرمان جدید به صورت امن مسدود خواهد بود.
        </InlineAlert>
      ) : null}

      {notice ? (
        <InlineAlert variant="success">{notice}</InlineAlert>
      ) : null}

      {error ? (
        <InlineAlert variant="error" title="خطا در دریافت یا اجرای عملیات">
          {error}
        </InlineAlert>
      ) : null}

      {/* Summary KPI Cards */}
      <div className="grid gap-4 sm:grid-cols-2 lg:grid-cols-6">
        <Card className="metric">
          <CardContent>
            <span>کل فرمان‌های صادرشده</span>
            <b>{summary ? toPersianDigits(summary.totalCount) : '—'}</b>
            <small>
              {summary
                ? `قفل: ${toPersianDigits(summary.lockCount)} | رفع قفل: ${toPersianDigits(summary.unlockCount)}`
                : 'در حال بارگذاری شاخص‌ها…'}
            </small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>صادرشده (در انتظار تحویل)</span>
            <b>{summary ? toPersianDigits(summary.issuedCount) : '—'}</b>
            <small>معتبر و آماده برای تحویل</small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>در جریان / تحویل‌شده</span>
            <b>{summary ? toPersianDigits(summary.deliveredCount) : '—'}</b>
            <small>در انتظار رسید امضاشده مشتری</small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>اجراشده موفق (ACK)</span>
            <b className="text-emerald-700">{summary ? toPersianDigits(summary.appliedCount ?? 0) : '—'}</b>
            <small>تأییدشده با امضای دیجیتال مشتری</small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>ناموفق / ردشده</span>
            <b className="text-red-700">
              {summary ? toPersianDigits((summary.failedCount ?? 0) + (summary.rejectedCount ?? 0)) : '—'}
            </b>
            <small>
              {summary
                ? `خطا: ${toPersianDigits(summary.failedCount ?? 0)} | رد: ${toPersianDigits(summary.rejectedCount ?? 0)}`
                : '—'}
            </small>
          </CardContent>
        </Card>
        <Card className="metric">
          <CardContent>
            <span>منقضی / جایگزین‌شده</span>
            <b>
              {summary
                ? toPersianDigits(summary.expiredCount + summary.supersededCount)
                : '—'}
            </b>
            <small>
              {summary
                ? `منقضی: ${toPersianDigits(summary.expiredCount)} | جایگزین‌شده: ${toPersianDigits(summary.supersededCount)}`
                : '—'}
            </small>
          </CardContent>
        </Card>
      </div>

      {/* Timing & Operational Status Reports */}
      {summary ? (
        <Card>
          <CardHeader className="pb-3">
            <div className="flex flex-wrap items-center justify-between gap-3">
              <div>
                <CardTitle className="flex items-center gap-2 text-base">
                  <Activity className="size-4 text-[#0f2742]" />
                  <span>گزارش‌های وضعیت، زمان‌بندی اجرا و دلایل خطا</span>
                </CardTitle>
                <CardDescription>
                  میانگین زمان اجرای سمت مشتری:{' '}
                  <b>
                    {summary.averageExecutionMilliseconds != null
                      ? `${toPersianDigits(summary.averageExecutionMilliseconds)} میلی‌ثانیه`
                      : 'ثبت نشده'}
                  </b>
                  {' · '}
                  میانگین تأخیر تحویل:{' '}
                  <b>
                    {summary.averageDeliveryLatencySeconds != null
                      ? `${toPersianDigits(summary.averageDeliveryLatencySeconds)} ثانیه`
                      : 'ثبت نشده'}
                  </b>
                  {' · '}
                  میانگین تأخیر رسید (ACK):{' '}
                  <b>
                    {summary.averageAckLatencySeconds != null
                      ? `${toPersianDigits(summary.averageAckLatencySeconds)} ثانیه`
                      : 'ثبت نشده'}
                  </b>
                </CardDescription>
              </div>
              <div className="flex flex-wrap gap-1.5" role="tablist" aria-label="تب‌های گزارش عملیاتی">
                {(
                  [
                    ['installations', 'وضعیت به تفکیک نصب'],
                    ['companies', 'وضعیت به تفکیک شرکت'],
                    ['failures', 'دلایل خطا و ردشدن'],
                  ] as const
                ).map(([tabKey, label]) => (
                  <Button
                    key={tabKey}
                    type="button"
                    size="sm"
                    role="tab"
                    aria-selected={activeReportTab === tabKey}
                    variant={activeReportTab === tabKey ? 'default' : 'outline'}
                    onClick={() => setActiveReportTab(tabKey)}
                  >
                    {label}
                  </Button>
                ))}
              </div>
            </div>
          </CardHeader>
          <CardContent>
            {activeReportTab === 'installations' ? (
              (summary.installationStatuses?.length ?? 0) === 0 ? (
                <p className="text-xs text-slate-500">هنوز گزارشی برای نصب‌ها ثبت نشده است.</p>
              ) : (
                <div className="overflow-x-auto">
                  <table className="w-full text-right text-xs">
                    <thead>
                      <tr className="border-b border-slate-200 text-slate-600">
                        <th className="px-2 py-2">مشتری / نصب</th>
                        <th className="px-2 py-2">وضعیت کنترلی مؤثر</th>
                        <th className="px-2 py-2">کل / اجراشده / باز / ناموفق</th>
                        <th className="px-2 py-2">آخرین فرمان</th>
                      </tr>
                    </thead>
                    <tbody>
                      {summary.installationStatuses!.map(row => (
                        <tr key={row.installationId} className="border-b border-slate-100 last:border-0">
                          <td className="px-2 py-2">
                            <span className="font-semibold text-slate-900">{row.customerDisplayName}</span>
                            {' · '}
                            <span>{row.installationName}</span>
                            {' ('}
                            <span className="font-mono" dir="ltr">{row.installationCode}</span>
                            {')'}
                          </td>
                          <td className="px-2 py-2">
                            <span
                              className={
                                row.effectiveControlState === 'Locked'
                                  ? 'vw-badge vw-badge-danger'
                                  : 'vw-badge vw-badge-success'
                              }
                            >
                              {row.effectiveControlState === 'Locked' ? 'قفل‌شده' : 'فعال / آزاد'}
                            </span>
                          </td>
                          <td className="px-2 py-2">
                            {toPersianDigits(row.totalCommands)} / {toPersianDigits(row.appliedCommands)} /{' '}
                            {toPersianDigits(row.pendingCommands)} / {toPersianDigits(row.failedCommands)}
                          </td>
                          <td className="px-2 py-2 text-slate-600">{formatDateTime(row.lastCommandAtUtc)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )
            ) : activeReportTab === 'companies' ? (
              (summary.companyStatuses?.length ?? 0) === 0 ? (
                <p className="text-xs text-slate-500">فرمانی در سطح شرکت ثبت نشده است.</p>
              ) : (
                <div className="overflow-x-auto">
                  <table className="w-full text-right text-xs">
                    <thead>
                      <tr className="border-b border-slate-200 text-slate-600">
                        <th className="px-2 py-2">مشتری / نصب</th>
                        <th className="px-2 py-2">مرجع شرکت</th>
                        <th className="px-2 py-2">وضعیت کنترلی شرکت</th>
                        <th className="px-2 py-2">کل / اجراشده</th>
                      </tr>
                    </thead>
                    <tbody>
                      {summary.companyStatuses!.map(row => (
                        <tr
                          key={`${row.installationId}:${row.companyReference}`}
                          className="border-b border-slate-100 last:border-0"
                        >
                          <td className="px-2 py-2">
                            {row.customerDisplayName} · <span className="font-mono" dir="ltr">{row.installationCode}</span>
                          </td>
                          <td className="px-2 py-2 font-mono" dir="ltr">{row.companyReference}</td>
                          <td className="px-2 py-2">
                            <span
                              className={
                                row.effectiveControlState === 'Locked'
                                  ? 'vw-badge vw-badge-danger'
                                  : 'vw-badge vw-badge-success'
                              }
                            >
                              {row.effectiveControlState === 'Locked' ? 'قفل‌شده' : 'فعال / آزاد'}
                            </span>
                          </td>
                          <td className="px-2 py-2">
                            {toPersianDigits(row.totalCommands)} / {toPersianDigits(row.appliedCommands)}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )
            ) : (summary.failureReasons?.length ?? 0) === 0 ? (
              <p className="text-xs text-slate-500">تاکنون خطای اجرایی یا ردشدن در رسیدهای مشتری ثبت نشده است.</p>
            ) : (
              <ul className="space-y-1.5 text-xs">
                {summary.failureReasons!.map(item => (
                  <li
                    key={item.errorCode}
                    className="flex flex-wrap items-center justify-between gap-2 rounded-lg border border-slate-200 bg-slate-50 px-3 py-2"
                  >
                    <div>
                      <span className="font-bold text-slate-900">
                        {ACK_ERROR_LABELS[item.errorCode] ?? item.errorCode}
                      </span>
                      <span className="ms-2 font-mono text-[11px] text-slate-500" dir="ltr">
                        ({item.errorCode})
                      </span>
                    </div>
                    <span className="vw-badge vw-badge-danger">{toPersianDigits(item.count)} مورد</span>
                  </li>
                ))}
              </ul>
            )}
          </CardContent>
        </Card>
      ) : null}

      {/* Filter & Search Card */}
      <Card>
        <CardHeader className="pb-3">
          <CardTitle className="text-base">جستجو و فیلتر فرمان‌ها</CardTitle>
          <CardDescription>
            جستجو بر اساس مشتری، کد نصب، مرجع شرکت، شناسه فرمان یا سند مرجع و فیلتر بر اساس وضعیت، نوع فرمان و بازه تاریخ شمسی.
          </CardDescription>
        </CardHeader>
        <CardContent>
          <form onSubmit={handleSearchSubmit} className="grid gap-3 md:grid-cols-2 lg:grid-cols-6">
            <div className="lg:col-span-2">
              <label htmlFor="opcmd-search" className="mb-1 block text-xs font-bold text-slate-700">
                جستجو
              </label>
              <div className="relative">
                <input
                  id="opcmd-search"
                  type="text"
                  className="fn-input pe-9"
                  value={searchInput}
                  onChange={e => setSearchInput(e.target.value)}
                  placeholder="مشتری، کد نصب، CommandId یا سند مرجع…"
                />
                <Search className="pointer-events-none absolute top-1/2 left-3 size-4 -translate-y-1/2 text-slate-400" />
              </div>
            </div>

            <div>
              <label htmlFor="opcmd-status-filter" className="mb-1 block text-xs font-bold text-slate-700">
                وضعیت
              </label>
              <select
                id="opcmd-status-filter"
                className="fn-input"
                value={statusFilter}
                onChange={e => {
                  setStatusFilter(e.target.value);
                  setPage(1);
                }}
              >
                <option value="">همه وضعیت‌ها</option>
                <option value="Issued">صادرشده</option>
                <option value="Delivered">تحویل‌شده</option>
                <option value="Applied">اجراشده (ACK)</option>
                <option value="Failed">ناموفق</option>
                <option value="Rejected">ردشده</option>
                <option value="Expired">منقضی</option>
                <option value="Superseded">جایگزین‌شده</option>
              </select>
            </div>

            <div>
              <label htmlFor="opcmd-action-filter" className="mb-1 block text-xs font-bold text-slate-700">
                نوع فرمان
              </label>
              <select
                id="opcmd-action-filter"
                className="fn-input"
                value={actionFilter}
                onChange={e => {
                  setActionFilter(e.target.value);
                  setPage(1);
                }}
              >
                <option value="">همه نوع فرمان‌ها</option>
                <option value="lock">قفل (Lock)</option>
                <option value="unlock">رفع قفل (Unlock)</option>
              </select>
            </div>

            <div>
              <label htmlFor="opcmd-from-date" className="mb-1 block text-xs font-bold text-slate-700">
                از تاریخ صدور
              </label>
              <JalaliDateField
                id="opcmd-from-date"
                value={fromDateIso}
                onChange={val => {
                  setFromDateIso(val);
                  setPage(1);
                }}
                onValidityChange={filterDates.bind('from')}
                placeholder="مثلاً ۱۴۰۵/۰۹/۰۱"
              />
            </div>

            <div>
              <label htmlFor="opcmd-to-date" className="mb-1 block text-xs font-bold text-slate-700">
                تا تاریخ صدور
              </label>
              <JalaliDateField
                id="opcmd-to-date"
                value={toDateIso}
                onChange={val => {
                  setToDateIso(val);
                  setPage(1);
                }}
                onValidityChange={filterDates.bind('to')}
                placeholder="مثلاً ۱۴۰۵/۰۹/۳۰"
              />
            </div>

            <div>
              <label htmlFor="opcmd-company-filter" className="mb-1 block text-xs font-bold text-slate-700">
                فیلتر دامنه شرکت
              </label>
              <input
                id="opcmd-company-filter"
                type="text"
                className="fn-input"
                value={companyScopeFilter}
                onChange={e => {
                  setCompanyScopeFilter(e.target.value);
                  setPage(1);
                }}
                placeholder="مرجع شرکت یا __installation__"
              />
            </div>

            <div>
              <label htmlFor="opcmd-sort-by" className="mb-1 block text-xs font-bold text-slate-700">
                مرتب‌سازی
              </label>
              <select
                id="opcmd-sort-by"
                className="fn-input"
                value={`${sortBy}:${sortDir}`}
                onChange={e => {
                  const [nextBy, nextDir] = e.target.value.split(':') as [string, 'asc' | 'desc'];
                  setSortBy(nextBy);
                  setSortDir(nextDir);
                  setPage(1);
                }}
              >
                <option value="issuedAtUtc:desc">جدیدترین صدور</option>
                <option value="issuedAtUtc:asc">قدیمی‌ترین صدور</option>
                <option value="sequence:desc">شماره ترتیب (نزولی)</option>
                <option value="sequence:asc">شماره ترتیب (صعودی)</option>
                <option value="expiresAtUtc:asc">نزدیک‌ترین زمان انقضا</option>
                <option value="status:asc">وضعیت (الفبایی)</option>
              </select>
            </div>

            <div className="flex flex-wrap items-center gap-2 lg:col-span-6">
              <Button type="submit" size="sm" disabled={loading || filterDates.hasInvalidDate}>
                <Search className="size-3.5" />
                <span>اعمال جستجو</span>
              </Button>
              <Button
                type="button"
                variant="outline"
                size="sm"
                onClick={() => {
                  setCompanyScopeFilter('');
                  setSortBy('issuedAtUtc');
                  setSortDir('desc');
                  resetFilters();
                }}
                disabled={loading}
              >
                پاک‌سازی فیلترها
              </Button>
            </div>
          </form>
        </CardContent>
      </Card>

      {/* Commands Table */}
      <Card>
        <CardHeader className="pb-3">
          <CardTitle className="text-base">فهرست فرمان‌های عملیاتی</CardTitle>
          <CardDescription>
            ترتیب عددی (Sequence) برای هر نصب به‌صورت یکنواخت افزایشی توسط سرور تخصیص می‌یابد.
          </CardDescription>
        </CardHeader>
        <CardContent>
          {loading ? (
            <p role="status" className="flex items-center gap-2 py-8 text-sm text-slate-500">
              <Loader2 className="size-4 animate-spin" />
              <span>در حال دریافت فهرست فرمان‌ها…</span>
            </p>
          ) : !pageData || pageData.items.length === 0 ? (
            <div className="rounded-xl border border-dashed border-slate-200 bg-slate-50 p-8 text-center text-sm text-slate-500">
              فرمانی با این شرایط یافت نشد.
            </div>
          ) : (
            <>
              <div className="overflow-x-auto">
                <table className="w-full min-w-[920px] text-sm">
                  <thead>
                    <tr className="border-b border-slate-200 text-right text-xs text-slate-600">
                      <th scope="col" className="px-3 py-3 font-bold">ترتیب / شناسه</th>
                      <th scope="col" className="px-3 py-3 font-bold">مشتری و نصب</th>
                      <th scope="col" className="px-3 py-3 font-bold">نوع فرمان</th>
                      <th scope="col" className="px-3 py-3 font-bold">دلیل و مرجع</th>
                      <th scope="col" className="px-3 py-3 font-bold">وضعیت</th>
                      <th scope="col" className="px-3 py-3 font-bold">زمان صدور / انقضا</th>
                      <th scope="col" className="px-3 py-3 font-bold">صادرکننده</th>
                      <th scope="col" className="px-3 py-3 font-bold">عملیات</th>
                    </tr>
                  </thead>
                  <tbody>
                    {pageData.items.map(item => {
                      const statusMeta = STATUS_META[item.effectiveStatus] ?? {
                        label: item.effectiveStatus,
                        badgeClass: 'vw-badge',
                      };
                      return (
                        <tr key={item.id} className="border-b border-slate-100 last:border-0 hover:bg-slate-50/70">
                          <td className="px-3 py-3 align-top">
                            <div className="font-bold text-[#0f2742]">#{toPersianDigits(item.sequence)}</div>
                            <div className="mt-0.5 font-mono text-[11px] text-slate-500" dir="ltr" title={item.commandId}>
                              {item.commandId.slice(0, 8)}
                            </div>
                          </td>
                          <td className="px-3 py-3 align-top">
                            <div className="font-semibold text-slate-900">{item.customerDisplayName}</div>
                            <div className="mt-0.5 text-xs text-slate-600">
                              <span dir="ltr" className="font-mono">{item.customerReference}</span>
                              {' · '}
                              <span>{item.installationName}</span>
                              {' ('}
                              <span dir="ltr" className="font-mono">{item.installationCode}</span>
                              {')'}
                            </div>
                            {item.companyReference ? (
                              <div className="mt-0.5 text-[11px] text-slate-500">
                                محدوده شرکت:{' '}
                                <span dir="ltr" className="font-mono">{item.companyReference.slice(0, 12)}…</span>
                              </div>
                            ) : (
                              <div className="mt-0.5 text-[11px] text-slate-500">محدوده: کل نصب</div>
                            )}
                          </td>
                          <td className="px-3 py-3 align-top">
                            {item.action === 'lock' ? (
                              <span className="vw-badge vw-badge-danger">
                                <Lock className="size-3" />
                                <span>قفل (Lock)</span>
                              </span>
                            ) : (
                              <span className="vw-badge vw-badge-success">
                                <Unlock className="size-3" />
                                <span>رفع قفل (Unlock)</span>
                              </span>
                            )}
                          </td>
                          <td className="px-3 py-3 align-top">
                            <div className="font-medium text-slate-800">
                              {REASON_LABELS[item.reasonCode] ?? item.reasonCode}
                            </div>
                            <div className="mt-0.5 font-mono text-[11px] text-slate-500" dir="ltr">
                              {item.reasonCode}
                            </div>
                            {item.referenceDocument ? (
                              <div className="mt-0.5 text-[11px] text-slate-600">
                                سند: <span dir="ltr" className="font-mono">{item.referenceDocument}</span>
                              </div>
                            ) : null}
                          </td>
                          <td className="px-3 py-3 align-top">
                            <span className={statusMeta.badgeClass}>{statusMeta.label}</span>
                            {item.exportCount > 0 ? (
                              <div className="mt-1 text-[11px] text-slate-500">
                                دانلود آفلاین: {toPersianDigits(item.exportCount)} بار
                              </div>
                            ) : null}
                          </td>
                          <td className="px-3 py-3 align-top text-xs text-slate-700">
                            <div>صدور: {formatDateTime(item.issuedAtUtc)}</div>
                            <div className={item.isExpired ? 'mt-0.5 font-bold text-red-700' : 'mt-0.5 text-slate-500'}>
                              انقضا: {formatDateTime(item.expiresAtUtc)}
                            </div>
                          </td>
                          <td className="px-3 py-3 align-top text-xs text-slate-700">
                            {item.issuedByUserName}
                          </td>
                          <td className="px-3 py-3 align-top">
                            <div className="flex flex-wrap gap-1.5">
                              <Button
                                type="button"
                                size="sm"
                                variant="outline"
                                onClick={() => openDetailModal(item.id)}
                                aria-label={`جزئیات فرمان ${item.sequence}`}
                              >
                                <Eye className="size-3.5" />
                                <span>جزئیات</span>
                              </Button>
                              <Button
                                type="button"
                                size="sm"
                                variant="outline"
                                disabled={!item.canExport || exportingId === item.id}
                                onClick={() => void handleExport(item)}
                                title={
                                  item.canExport
                                    ? 'دانلود فایل JSON امضاشده برای تحویل آفلاین'
                                    : 'فرمان منقضی یا جایگزین‌شده قابل دانلود نیست'
                                }
                                aria-label={`دانلود فایل فرمان ${item.sequence}`}
                              >
                                {exportingId === item.id ? (
                                  <Loader2 className="size-3.5 animate-spin" />
                                ) : (
                                  <Download className="size-3.5" />
                                )}
                                <span>دانلود فایل</span>
                              </Button>
                            </div>
                          </td>
                        </tr>
                      );
                    })}
                  </tbody>
                </table>
              </div>

              {/* Pagination */}
              <div className="mt-4 flex flex-wrap items-center justify-between gap-3 border-t border-slate-200 pt-4 text-sm">
                <div className="flex items-center gap-2 text-slate-600">
                  <label htmlFor="opcmd-page-size" className="text-xs font-semibold">
                    تعداد در صفحه:
                  </label>
                  <select
                    id="opcmd-page-size"
                    className="h-9 rounded-lg border border-slate-300 bg-white px-2 text-xs"
                    value={pageSize}
                    onChange={e => {
                      setPageSize(Number(e.target.value));
                      setPage(1);
                    }}
                  >
                    <option value={10}>۱۰</option>
                    <option value={25}>۲۵</option>
                    <option value={50}>۵۰</option>
                  </select>
                  <span className="text-xs text-slate-500">
                    مجموع: {toPersianDigits(pageData.totalCount)} فرمان
                  </span>
                </div>

                <div className="flex items-center gap-2">
                  <span className="text-xs text-slate-600">
                    صفحه {toPersianDigits(pageData.page)} از {toPersianDigits(Math.max(1, pageData.totalPages))}
                  </span>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={!pageData.hasPreviousPage || loading}
                    onClick={() => setPage(prev => Math.max(1, prev - 1))}
                  >
                    <ChevronRight className="size-4" />
                    <span>قبلی</span>
                  </Button>
                  <Button
                    type="button"
                    size="sm"
                    variant="outline"
                    disabled={!pageData.hasNextPage || loading}
                    onClick={() => setPage(prev => prev + 1)}
                  >
                    <span>بعدی</span>
                    <ChevronLeft className="size-4" />
                  </Button>
                </div>
              </div>
            </>
          )}
        </CardContent>
      </Card>

      {/* Command Detail Modal */}
      <ModalDialog
        open={detailId !== null}
        title={detail ? `جزئیات فرمان عملیاتی #${toPersianDigits(detail.sequence)}` : 'جزئیات فرمان عملیاتی'}
        description="نمایش کامل مشخصات امضاشده، وضعیت واقعی سمت فروشنده و تاریخچه تغییر وضعیت."
        onClose={closeDetailModal}
        panelClassName="max-w-3xl max-h-[90vh] overflow-y-auto"
      >
        {detailLoading ? (
          <p role="status" className="flex items-center gap-2 py-6 text-sm text-slate-500">
            <Loader2 className="size-4 animate-spin" />
            <span>در حال بارگذاری جزئیات فرمان…</span>
          </p>
        ) : detailError && !detail ? (
          <InlineAlert variant="error">{detailError}</InlineAlert>
        ) : detail ? (
          <div className="space-y-4">
            {detailError ? <InlineAlert variant="error">{detailError}</InlineAlert> : null}

            {detail.isExpired ? (
              <InlineAlert variant="error" title="هشدار انقضای فرمان">
                مهلت اعتبار این فرمان در {formatDateTime(detail.expiresAtUtc)} به پایان رسیده است و سامانه مشتری آن را رد خواهد کرد. برای اعمال، یک فرمان جدید صادر کنید.
              </InlineAlert>
            ) : detail.isSuperseded ? (
              <InlineAlert variant="warning" title="هشدار جایگزینی / ابطال فرمان">
                این فرمان در پنل فروشنده جایگزین یا ابطال شده است و دیگر قابل دانلود نیست. اگر فایل آن پیش‌تر تحویل داده شده، برای تغییر وضعیت سمت مشتری حتماً فرمان جدید با ترتیب بالاتر صادر کنید.
              </InlineAlert>
            ) : (
              <InlineAlert variant="info" title="وضعیت واقعی سمت فروشنده">
                دانلود فایل یا ثبت وضعیت «تحویل‌شده» به‌معنای اعمال فرمان در سامانه مشتری نیست. تأییدیه قطعی اعمال فقط پس از دریافت و راستی‌آزمایی ACK امضاشده مشتری (فاز ۲) معتبر است.
              </InlineAlert>
            )}

            <dl className="fn-summary-list">
              <div className="fn-summary-row">
                <dt>شناسه فرمان (CommandId)</dt>
                <dd dir="ltr" className="font-mono text-xs">{detail.commandId}</dd>
              </div>
              <div className="fn-summary-row">
                <dt>نوع فرمان و ترتیب</dt>
                <dd>
                  {detail.action === 'lock' ? 'قفل (Lock)' : 'رفع قفل (Unlock)'} — ترتیب #{toPersianDigits(detail.sequence)}
                </dd>
              </div>
              <div className="fn-summary-row">
                <dt>وضعیت فعلی</dt>
                <dd>{STATUS_META[detail.effectiveStatus]?.label ?? detail.effectiveStatus}</dd>
              </div>
              <div className="fn-summary-row">
                <dt>مشتری</dt>
                <dd>
                  {detail.customerDisplayName} ({detail.customerLegalName}) — <span dir="ltr" className="font-mono">{detail.customerReference}</span>
                </dd>
              </div>
              <div className="fn-summary-row">
                <dt>نصب هدف</dt>
                <dd>
                  {detail.installationName} — <span dir="ltr" className="font-mono">{detail.installationCode}</span>
                </dd>
              </div>
              <div className="fn-summary-row">
                <dt>محدوده شرکت / لایسنس</dt>
                <dd>
                  {detail.companyReference ? (
                    <span dir="ltr" className="font-mono text-xs">{detail.companyReference}</span>
                  ) : 'کل نصب'}
                  {detail.licenseId ? (
                    <span>
                      {' · لایسنس '}
                      <span dir="ltr" className="font-mono text-xs">{detail.licenseId.slice(0, 8)}…</span>
                      {detail.licenseSequence ? ` (ترتیب ${toPersianDigits(detail.licenseSequence)})` : ''}
                    </span>
                  ) : null}
                </dd>
              </div>
              <div className="fn-summary-row">
                <dt>دلیل و سند مرجع</dt>
                <dd>
                  {REASON_LABELS[detail.reasonCode] ?? detail.reasonCode} ({detail.reasonCode})
                  {detail.referenceDocument ? ` · سند: ${detail.referenceDocument}` : ''}
                </dd>
              </div>
              {detail.reasonNote ? (
                <div className="fn-summary-row">
                  <dt>توضیح اپراتور</dt>
                  <dd>{detail.reasonNote}</dd>
                </div>
              ) : null}
              <div className="fn-summary-row">
                <dt>صادرکننده و زمان‌بندی</dt>
                <dd>
                  {detail.issuedByUserName} · صدور: {formatDateTime(detail.issuedAtUtc)} · انقضا: {formatDateTime(detail.expiresAtUtc)}
                </dd>
              </div>
              <div className="fn-summary-row">
                <dt>امضا و اثر انگشت SHA-256</dt>
                <dd className="text-left" dir="ltr">
                  <div className="font-mono text-xs">{detail.keyId} ({detail.algorithm})</div>
                  <div className="font-mono text-[11px] text-slate-500 break-all">{detail.payloadSha256}</div>
                </dd>
              </div>
              <div className="fn-summary-row">
                <dt>خروجی آفلاین</dt>
                <dd>
                  {detail.exportCount > 0
                    ? `${toPersianDigits(detail.exportCount)} بار (آخرین بار: ${detail.lastExportedAtUtc ? formatDateTime(detail.lastExportedAtUtc) : '—'})`
                    : 'هنوز دانلود نشده است'}
                </dd>
              </div>
            </dl>

            {/* Operational actions */}
            <div className="space-y-3 rounded-xl border border-slate-200 bg-slate-50 p-3">
              <div className="flex flex-wrap items-center gap-2">
                <Button
                  type="button"
                  className="fn-primary-cta"
                  disabled={!detail.canExport || exportingId === detail.id}
                  onClick={() => void handleExport(detail)}
                >
                  {exportingId === detail.id ? (
                    <Loader2 className="size-4 animate-spin" />
                  ) : (
                    <Download className="size-4" />
                  )}
                  <span>دانلود فایل فرمان امضاشده (.json)</span>
                </Button>

                {canIssue && detail.canMarkDelivered ? (
                  <Button
                    type="button"
                    variant="outline"
                    disabled={transitionBusy !== null}
                    onClick={() => void handleMarkDelivered()}
                  >
                    {transitionBusy === 'deliver' ? (
                      <Loader2 className="size-4 animate-spin" />
                    ) : (
                      <Send className="size-4" />
                    )}
                    <span>ثبت تحویل به مشتری</span>
                  </Button>
                ) : null}

                {canIssue && detail.canSupersede && !confirmSupersede ? (
                  <Button
                    type="button"
                    variant="outline"
                    disabled={transitionBusy !== null}
                    onClick={() => setConfirmSupersede(true)}
                  >
                    <XCircle className="size-4 text-red-700" />
                    <span>جایگزینی / ابطال در پنل</span>
                  </Button>
                ) : null}
              </div>

              {canIssue && (detail.canMarkDelivered || detail.canSupersede) ? (
                <div>
                  <label htmlFor="opcmd-transition-note" className="mb-1 block text-xs font-bold text-slate-700">
                    یادداشت عملیات تحویل یا ابطال (اختیاری)
                  </label>
                  <TextInput
                    id="opcmd-transition-note"
                    value={transitionNote}
                    onChange={e => setTransitionNote(e.target.value)}
                    maxLength={500}
                    placeholder="مثلاً تحویل‌شده از طریق تیکت پشتیبانی #۱۲۳۴"
                    disabled={transitionBusy !== null}
                  />
                </div>
              ) : null}

              {confirmSupersede && canIssue && detail.canSupersede ? (
                <InlineAlert variant="warning" title="تأیید ابطال/جایگزینی فرمان">
                  <p className="mb-2">
                    این فرمان در پنل فروشنده به وضعیت «جایگزین‌شده» تغییر می‌کند و دیگر قابل خروجی گرفتن نیست.
                  </p>
                  <div className="flex flex-wrap gap-2">
                    <Button
                      type="button"
                      size="sm"
                      variant="destructive"
                      disabled={transitionBusy !== null}
                      onClick={() => void handleSupersede()}
                    >
                      {transitionBusy === 'supersede' ? 'در حال ثبت…' : 'تأیید ابطال/جایگزینی'}
                    </Button>
                    <Button
                      type="button"
                      size="sm"
                      variant="outline"
                      disabled={transitionBusy !== null}
                      onClick={() => setConfirmSupersede(false)}
                    >
                      انصراف
                    </Button>
                  </div>
                </InlineAlert>
              ) : null}
            </div>

            {/* Signed Customer ACK & Execution Details */}
            {detail.acknowledgementResult || detail.hasSignedAcknowledgement ? (
              <div className="space-y-2 rounded-xl border border-emerald-200 bg-emerald-50/50 p-3 text-xs">
                <h3 className="flex items-center gap-1.5 text-sm font-bold text-emerald-900">
                  <ShieldCheck className="size-4" />
                  <span>جزئیات رسید امضاشده مشتری (ACK) و اجرای واقعی</span>
                </h3>
                <dl className="grid gap-1.5 sm:grid-cols-2">
                  <div>
                    <dt className="text-slate-500">نتیجه تأییدشده:</dt>
                    <dd className="font-bold text-slate-900">{detail.acknowledgementResult ?? '—'}</dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">شناسه رسید (AcknowledgementId):</dt>
                    <dd className="font-mono" dir="ltr">{detail.acknowledgementId ?? 'v1'}</dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">کلید امضای مشتری (SigningKeyId):</dt>
                    <dd className="font-mono" dir="ltr">{detail.acknowledgementKeyId ?? '—'}</dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">شناسه مستأجر (TenantId):</dt>
                    <dd className="font-mono" dir="ltr">{detail.acknowledgementTenantId ?? '—'}</dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">زمان پردازش واقعی:</dt>
                    <dd>
                      {detail.processingMilliseconds != null
                        ? `${toPersianDigits(detail.processingMilliseconds)} میلی‌ثانیه`
                        : '—'}
                    </dd>
                  </div>
                  <div>
                    <dt className="text-slate-500">زمان ثبت رسید در فروشنده:</dt>
                    <dd>{detail.acknowledgedAtUtc ? formatDateTime(detail.acknowledgedAtUtc) : '—'}</dd>
                  </div>
                  {detail.processingStartedAtUtc ? (
                    <div>
                      <dt className="text-slate-500">شروع پردازش سمت مشتری:</dt>
                      <dd>{formatDateTime(detail.processingStartedAtUtc)}</dd>
                    </div>
                  ) : null}
                  {detail.processingCompletedAtUtc ? (
                    <div>
                      <dt className="text-slate-500">پایان پردازش سمت مشتری:</dt>
                      <dd>{formatDateTime(detail.processingCompletedAtUtc)}</dd>
                    </div>
                  ) : null}
                  {detail.acknowledgementErrorCode ? (
                    <div className="sm:col-span-2">
                      <dt className="text-slate-500">کد خطای اعلامی مشتری:</dt>
                      <dd className="font-bold text-red-700">
                        {ACK_ERROR_LABELS[detail.acknowledgementErrorCode] ?? detail.acknowledgementErrorCode}{' '}
                        <span className="font-mono text-[11px]" dir="ltr">({detail.acknowledgementErrorCode})</span>
                      </dd>
                    </div>
                  ) : null}
                </dl>
              </div>
            ) : null}

            {/* Offline Signed ACK Import */}
            {canIssue && detail.canImportAcknowledgement ? (
              <form
                onSubmit={handleImportAcknowledgement}
                className="space-y-2 rounded-xl border border-slate-200 bg-white p-3"
              >
                <h3 className="flex items-center gap-1.5 text-sm font-bold text-[#0f2742]">
                  <Upload className="size-4" />
                  <span>بارگذاری رسید امضاشده آفلاین (ACK JSON)</span>
                </h3>
                <p className="text-xs text-slate-600">
                  در استقرارهای آفلاین، فایل JSON رسید امضاشده تولیدی سمت مشتری را بارگذاری یا جای‌گذاری کنید تا امضا، Trust Store و یکپارچگی آن روی سرور راستی‌آزمایی شود.
                </p>
                {ackImportNotice ? <InlineAlert variant="success">{ackImportNotice}</InlineAlert> : null}
                <input
                  type="file"
                  accept=".json,application/json"
                  className="block w-full text-xs text-slate-600"
                  onChange={async e => {
                    const file = e.target.files?.[0];
                    if (file) {
                      setAckJsonInput(await file.text());
                    }
                  }}
                />
                <textarea
                  className="fn-input min-h-[84px] font-mono text-xs"
                  dir="ltr"
                  value={ackJsonInput}
                  onChange={e => setAckJsonInput(e.target.value)}
                  placeholder='{"formatVersion":2,"keyId":"...","algorithm":"ECDSA-P256-SHA256","acknowledgementJson":"...","signatureBase64":"..."}'
                  aria-label="متن JSON رسید امضاشده مشتری"
                />
                <Button
                  type="submit"
                  size="sm"
                  variant="outline"
                  disabled={!ackJsonInput.trim() || transitionBusy !== null}
                >
                  {transitionBusy === 'ack-import' ? (
                    <Loader2 className="size-3.5 animate-spin" />
                  ) : (
                    <ShieldCheck className="size-3.5" />
                  )}
                  <span>راستی‌آزمایی و ثبت رسید امضاشده</span>
                </Button>
              </form>
            ) : null}

            {/* Transition History Timeline */}
            <div>
              <h3 className="mb-2 flex items-center gap-1.5 text-sm font-bold text-[#0f2742]">
                <Clock className="size-4" />
                <span>تاریخچه تغییر وضعیت</span>
              </h3>
              <ol className="space-y-2">
                {detail.history.map(entry => (
                  <li
                    key={entry.id}
                    className="rounded-lg border border-slate-200 bg-white px-3 py-2 text-xs"
                  >
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <span className="font-bold text-slate-900">
                        {HISTORY_EVENT_LABELS[entry.eventType] ?? entry.eventType}
                      </span>
                      <span className="text-slate-500">{formatDateTime(entry.occurredAtUtc)}</span>
                    </div>
                    <div className="mt-1 text-slate-600">
                      اپراتور: <b>{entry.actorUserName ?? 'سیستم'}</b>
                      {entry.fromStatus
                        ? ` · تغییر وضعیت: ${STATUS_META[entry.fromStatus]?.label ?? entry.fromStatus} ← ${STATUS_META[entry.toStatus]?.label ?? entry.toStatus}`
                        : ` · وضعیت: ${STATUS_META[entry.toStatus]?.label ?? entry.toStatus}`}
                    </div>
                    {entry.note ? <div className="mt-1 text-slate-500">توضیح: {entry.note}</div> : null}
                  </li>
                ))}
              </ol>
            </div>

            {/* Tamper-Evident Audit Viewer */}
            <div>
              <h3 className="mb-2 flex items-center gap-1.5 text-sm font-bold text-[#0f2742]">
                <ShieldCheck className="size-4" />
                <span>زنجیره ممیزی امنیتی (Audit Trail)</span>
              </h3>
              {auditLoading ? (
                <p className="text-xs text-slate-500">در حال بارگذاری رویدادهای ممیزی…</p>
              ) : auditItems.length === 0 ? (
                <p className="text-xs text-slate-500">رویداد ممیزی جداگانه‌ای برای نمایش وجود ندارد.</p>
              ) : (
                <ol className="space-y-1.5">
                  {auditItems.map(ev => (
                    <li
                      key={ev.id}
                      className="rounded-lg border border-slate-200 bg-slate-50 px-3 py-2 text-xs"
                    >
                      <div className="flex flex-wrap items-center justify-between gap-2">
                        <span className="font-mono font-bold text-slate-900" dir="ltr">
                          {ev.actionCode}
                        </span>
                        <span className="text-slate-500">{formatDateTime(ev.occurredAtUtc)}</span>
                      </div>
                      <div className="mt-0.5 font-mono text-[11px] text-slate-500" dir="ltr">
                        hash: {ev.eventHash.slice(0, 16)}… · prev: {ev.previousHash.slice(0, 16)}…
                      </div>
                    </li>
                  ))}
                </ol>
              )}
            </div>
          </div>
        ) : null}
      </ModalDialog>

      {/* Multi-Step Issuance Wizard Modal */}
      <ModalDialog
        open={wizardOpen}
        title="صدور فرمان عملیاتی امضاشده"
        description="انتخاب هدف، تنظیم دلیل و مدت اعتبار، و تأیید نهایی پیش از امضای رمزنگاری‌شده."
        onClose={closeWizardModal}
        panelClassName="max-w-2xl max-h-[90vh] overflow-y-auto"
      >
        <form onSubmit={handleIssueSubmit} className="space-y-4" noValidate>
          {/* Step Indicator */}
          <ol className="grid grid-cols-3 gap-2 text-center text-xs font-bold">
            {[
              [1, '۱. انتخاب هدف'],
              [2, '۲. فرمان و دلیل'],
              [3, '۳. پیش‌نمایش و تأیید'],
            ].map(([stepNum, label]) => (
              <li
                key={String(stepNum)}
                aria-current={wizardStep === stepNum ? 'step' : undefined}
                className={`rounded-lg border px-2 py-2 ${
                  wizardStep === stepNum
                    ? 'border-[#163554] bg-[#f0f6fb] text-[#0f2742]'
                    : wizardStep > Number(stepNum)
                      ? 'border-emerald-300 bg-emerald-50 text-emerald-800'
                      : 'border-slate-200 bg-slate-50 text-slate-500'
                }`}
              >
                {label}
              </li>
            ))}
          </ol>

          {targets && !targets.readyToIssue ? (
            <InlineAlert variant="warning" title="امضاکننده غیرفعال است">
              امضاکننده اختصاصی یا کلید عمومی معتبر پیکربندی نشده است؛ ثبت نهایی با خطای امن ۵۰۳ (Fail-Closed) متوقف می‌شود.
            </InlineAlert>
          ) : null}

          {wizardError ? (
            <InlineAlert variant="error" title="خطای اعتبارسنجی یا صدور">
              {wizardError}
            </InlineAlert>
          ) : null}

          {wizardStep === 1 ? (
            <div className="space-y-4">
              <FormField id="wiz-customer" label="مشتری تجاری" required>
                <select
                  className="fn-input"
                  value={selectedCustomerId}
                  onChange={e => handleCustomerChange(e.target.value)}
                  disabled={targetsLoading}
                >
                  <option value="">انتخاب مشتری…</option>
                  {(targets?.customers ?? []).map(c => (
                    <option key={c.id} value={c.id}>
                      {c.displayName} ({c.customerNumber})
                    </option>
                  ))}
                </select>
              </FormField>

              <FormField
                id="wiz-installation"
                label="نصب هدف (Installation)"
                required
                hint="فقط نصب‌های معتبر متعلق به مشتری انتخاب‌شده نمایش داده می‌شوند."
              >
                <select
                  className="fn-input"
                  value={selectedInstallationId}
                  onChange={e => handleInstallationChange(e.target.value)}
                  disabled={!selectedCustomerId || targetsLoading}
                >
                  <option value="">انتخاب نصب…</option>
                  {(targets?.installations ?? []).map(inst => (
                    <option key={inst.id} value={inst.id}>
                      {inst.name} ({inst.installationCode}) — {inst.environment}
                    </option>
                  ))}
                </select>
              </FormField>

              {selectedInstallationId ? (
                <div className="grid gap-4 sm:grid-cols-2">
                  <FormField
                    id="wiz-company"
                    label="محدوده شرکت (اختیاری)"
                    hint="خالی = کل نصب؛ یا یکی از شرکت‌های متصل به این نصب را انتخاب کنید."
                  >
                    <select
                      className="fn-input"
                      value={selectedCompanyRef}
                      onChange={e => setSelectedCompanyRef(e.target.value)}
                      disabled={targetsLoading}
                    >
                      <option value="">کل نصب (همه شرکت‌ها)</option>
                      {(targets?.companies ?? []).map(comp => (
                        <option key={comp.companyReference} value={comp.companyReference}>
                          {comp.displayName ? `${comp.displayName} (${comp.companyReference.slice(0, 8)}…)` : comp.companyReference}
                        </option>
                      ))}
                    </select>
                  </FormField>

                  <FormField
                    id="wiz-license"
                    label="مرجع لایسنس صادرشده (اختیاری)"
                    hint="فقط لایسنس‌های صادرشده همین نصب قابل انتخاب‌اند."
                  >
                    <select
                      className="fn-input"
                      value={selectedLicenseId}
                      onChange={e => setSelectedLicenseId(e.target.value)}
                      disabled={targetsLoading}
                    >
                      <option value="">بدون اتصال به لایسنس خاص</option>
                      {(targets?.licenses ?? []).map(lic => (
                        <option key={lic.id} value={lic.id}>
                          {lic.licenseNumber} (ترتیب {toPersianDigits(lic.lastIssuedSequence)})
                        </option>
                      ))}
                    </select>
                  </FormField>
                </div>
              ) : null}

              {matchingOpenCommands.length > 0 ? (
                <InlineAlert variant="warning" title="فرمان باز فعال در این محدوده وجود دارد">
                  <p className="mb-2">
                    تعداد {toPersianDigits(matchingOpenCommands.length)} فرمان باز و منقضی‌نشده برای این نصب و محدوده ثبت شده است (آخرین ترتیب: #{toPersianDigits(matchingOpenCommands[0]!.sequence)}).
                  </p>
                  <label className="flex cursor-pointer items-start gap-2 text-xs font-bold">
                    <input
                      type="checkbox"
                      className="mt-1"
                      checked={supersedeOpen}
                      onChange={e => setSupersedeOpen(e.target.checked)}
                    />
                    <span>
                      فرمان‌های باز قبلی این محدوده به‌صورت هم‌زمان جایگزین (Superseded) شوند
                    </span>
                  </label>
                </InlineAlert>
              ) : null}
            </div>
          ) : null}

          {wizardStep === 2 ? (
            <div className="space-y-4">
              <div>
                <span className="mb-2 block text-xs font-bold text-slate-700">
                  نوع فرمان عملیاتی <span className="text-red-700">*</span>
                </span>
                <div className="grid gap-3 sm:grid-cols-2">
                  <label
                    className={`flex cursor-pointer items-start gap-3 rounded-xl border p-3 ${
                      commandAction === 'lock'
                        ? 'border-red-400 bg-red-50/70'
                        : 'border-slate-200 bg-white'
                    }`}
                  >
                    <input
                      type="radio"
                      name="opcmd-action"
                      value="lock"
                      checked={commandAction === 'lock'}
                      onChange={() => {
                        setCommandAction('lock');
                        if (reasonCode === 'payment_settled') setReasonCode('non_payment');
                      }}
                    />
                    <div>
                      <div className="flex items-center gap-1.5 text-sm font-bold text-red-900">
                        <Lock className="size-4" />
                        <span>قفل عملیاتی (Lock)</span>
                      </div>
                      <p className="mt-1 text-xs text-slate-600">
                        محدودسازی دسترسی عملیاتی در سامانه مشتری پس از اعمال فرمان.
                      </p>
                    </div>
                  </label>

                  <label
                    className={`flex cursor-pointer items-start gap-3 rounded-xl border p-3 ${
                      commandAction === 'unlock'
                        ? 'border-emerald-400 bg-emerald-50/70'
                        : 'border-slate-200 bg-white'
                    }`}
                  >
                    <input
                      type="radio"
                      name="opcmd-action"
                      value="unlock"
                      checked={commandAction === 'unlock'}
                      onChange={() => {
                        setCommandAction('unlock');
                        if (reasonCode === 'non_payment') setReasonCode('payment_settled');
                      }}
                    />
                    <div>
                      <div className="flex items-center gap-1.5 text-sm font-bold text-emerald-900">
                        <Unlock className="size-4" />
                        <span>رفع قفل (Unlock)</span>
                      </div>
                      <p className="mt-1 text-xs text-slate-600">
                        بازگشایی و بازگشت به وضعیت عادی پس از رفع علت تعلیق.
                      </p>
                    </div>
                  </label>
                </div>
              </div>

              <div className="grid gap-4 sm:grid-cols-2">
                <FormField id="wiz-reason-code" label="کد دلیل (ReasonCode)" required>
                  <select
                    className="fn-input"
                    value={reasonCode}
                    onChange={e => setReasonCode(e.target.value)}
                  >
                    {(targets?.standardReasonCodes ?? Object.keys(REASON_LABELS)).map(code => (
                      <option key={code} value={code}>
                        {REASON_LABELS[code] ? `${REASON_LABELS[code]} (${code})` : code}
                      </option>
                    ))}
                    <option value="__custom__">کد دلیل سفارشی…</option>
                  </select>
                </FormField>

                <FormField
                  id="wiz-lifetime"
                  label="مدت اعتبار (ساعت)"
                  required
                  hint={`حداقل ۱ و حداکثر ${toPersianDigits(targets?.maxLifetimeHours ?? 72)} ساعت`}
                >
                  <TextInput
                    type="number"
                    min={1}
                    max={targets?.maxLifetimeHours ?? 72}
                    value={lifetimeHours}
                    onChange={e => setLifetimeHours(e.target.value)}
                    dir="ltr"
                  />
                </FormField>
              </div>

              {reasonCode === '__custom__' ? (
                <FormField
                  id="wiz-custom-reason"
                  label="کد دلیل سفارشی (لاتین)"
                  required
                  hint="حروف انگلیسی، ارقام، نقطه، خط تیره یا زیرخط (حداکثر ۶۴ نویسه)."
                >
                  <TextInput
                    dir="ltr"
                    maxLength={64}
                    value={customReasonCode}
                    onChange={e => setCustomReasonCode(e.target.value)}
                    placeholder="custom_reason_code"
                  />
                </FormField>
              ) : null}

              <FormField id="wiz-reference-doc" label="شماره سند یا تیکت مرجع (اختیاری)">
                <TextInput
                  maxLength={200}
                  value={referenceDocument}
                  onChange={e => setReferenceDocument(e.target.value)}
                  placeholder="مثلاً INV-1405-0092 یا TICKET-442"
                />
              </FormField>

              <FormField id="wiz-reason-note" label="توضیح تکمیلی اپراتور (اختیاری)">
                <textarea
                  id="wiz-reason-note"
                  className="fn-input min-h-20 py-2"
                  maxLength={500}
                  value={reasonNote}
                  onChange={e => setReasonNote(e.target.value)}
                  placeholder="شرح مستند علت صدور این فرمان (در Payload امضاشده ثبت می‌شود)…"
                />
              </FormField>
            </div>
          ) : null}

          {wizardStep === 3 ? (
            <div className="space-y-4">
              <InlineAlert
                variant={commandAction === 'lock' ? 'error' : 'info'}
                title={
                  commandAction === 'lock'
                    ? 'پیش‌نمایش نهایی فرمان حساس قفل (Lock)'
                    : 'پیش‌نمایش نهایی فرمان رفع قفل (Unlock)'
                }
              >
                پس از تأیید، بسته فرمان به‌صورت غیرقابل‌تغییر امضا و در زنجیره ممیزی ثبت می‌شود.
              </InlineAlert>

              <dl className="fn-summary-list">
                <div className="fn-summary-row">
                  <dt>مشتری</dt>
                  <dd>
                    {selectedCustomer
                      ? `${selectedCustomer.displayName} (${selectedCustomer.customerNumber})`
                      : selectedCustomerId}
                  </dd>
                </div>
                <div className="fn-summary-row">
                  <dt>نصب هدف</dt>
                  <dd>
                    {selectedInstallation
                      ? `${selectedInstallation.name} (${selectedInstallation.installationCode})`
                      : selectedInstallationId}
                  </dd>
                </div>
                <div className="fn-summary-row">
                  <dt>محدوده</dt>
                  <dd>
                    {selectedCompany
                      ? `${selectedCompany.displayName ?? selectedCompany.companyReference}`
                      : 'کل نصب (همه شرکت‌ها)'}
                  </dd>
                </div>
                {selectedLicense ? (
                  <div className="fn-summary-row">
                    <dt>لایسنس مرجع</dt>
                    <dd>
                      {selectedLicense.licenseNumber} (ترتیب {toPersianDigits(selectedLicense.lastIssuedSequence)})
                    </dd>
                  </div>
                ) : null}
                <div className="fn-summary-row">
                  <dt>نوع فرمان</dt>
                  <dd className={commandAction === 'lock' ? 'text-red-700' : 'text-emerald-700'}>
                    {commandAction === 'lock' ? 'قفل عملیاتی (Lock)' : 'رفع قفل (Unlock)'}
                  </dd>
                </div>
                <div className="fn-summary-row">
                  <dt>دلیل و مدت اعتبار</dt>
                  <dd>
                    {REASON_LABELS[resolvedReasonCode] ?? resolvedReasonCode} ({resolvedReasonCode}) · {toPersianDigits(lifetimeHours)} ساعت
                  </dd>
                </div>
                {referenceDocument.trim() ? (
                  <div className="fn-summary-row">
                    <dt>سند مرجع</dt>
                    <dd dir="ltr" className="font-mono text-xs">{referenceDocument.trim()}</dd>
                  </div>
                ) : null}
                {reasonNote.trim() ? (
                  <div className="fn-summary-row">
                    <dt>توضیح تکمیلی</dt>
                    <dd>{reasonNote.trim()}</dd>
                  </div>
                ) : null}
                {supersedeOpen ? (
                  <div className="fn-summary-row">
                    <dt>جایگزینی فرمان‌های باز</dt>
                    <dd className="text-amber-700">بله — فرمان‌های باز قبلی جایگزین (Superseded) می‌شوند</dd>
                  </div>
                ) : null}
              </dl>

              <label
                className={`fn-checkbox-row ${sensitiveConfirmed ? 'fn-checkbox-row-checked' : ''}`}
              >
                <input
                  type="checkbox"
                  checked={sensitiveConfirmed}
                  onChange={e => setSensitiveConfirmed(e.target.checked)}
                  disabled={issuing}
                />
                <span>
                  <span className="fn-checkbox-title">
                    صحت هدف، نوع فرمان و دلیل را بررسی کرده‌ام و صدور فرمان امضاشده را تأیید می‌کنم.
                  </span>
                  <span className="fn-checkbox-desc">
                    این اقدام با هویت کاربری شما در زنجیره هش Audit ثبت خواهد شد.
                  </span>
                </span>
              </label>
            </div>
          ) : null}

          <div className="flex flex-wrap items-center justify-between gap-2 border-t border-slate-200 pt-3">
            <div className="flex gap-2">
              <Button type="button" variant="outline" onClick={closeWizardModal} disabled={issuing}>
                انصراف
              </Button>
              {wizardStep > 1 ? (
                <Button
                  type="button"
                  variant="outline"
                  onClick={() => {
                    setWizardError('');
                    setWizardStep(prev => (prev === 3 ? 2 : 1));
                  }}
                  disabled={issuing}
                >
                  مرحله قبل
                </Button>
              ) : null}
            </div>

            {wizardStep < 3 ? (
              <Button type="button" className="fn-primary-cta" onClick={goNextStep} disabled={targetsLoading}>
                مرحله بعد
              </Button>
            ) : (
              <Button
                type="submit"
                className="fn-primary-cta"
                disabled={issuing || !sensitiveConfirmed}
              >
                {issuing ? (
                  <>
                    <Loader2 className="size-4 animate-spin" />
                    <span>در حال امضا و صدور…</span>
                  </>
                ) : (
                  <>
                    <FileCheck2 className="size-4" />
                    <span>امضا و صدور نهایی فرمان</span>
                  </>
                )}
              </Button>
            )}
          </div>
        </form>
      </ModalDialog>
    </section>
  );
}
