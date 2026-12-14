import { useCallback, useEffect, useState, type FormEvent } from 'react';
import {
  Activity,
  CheckCircle2,
  Download,
  FileSearch,
  Lock,
  Mail,
  RefreshCw,
  Send,
  ShieldAlert,
  Unlock,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from '@/components/ui/card';
import {
  FormField,
  InlineAlert,
  ModalDialog,
  PasswordInput,
  TextInput,
  type AlertVariant,
} from '@/components/ui/form-primitives';
import { formatDateTime } from '@/lib/jalali';
import { toPersianDigits } from '@/lib/persian';
import { commonStatusMessage, fetchAntiforgeryToken, GET_INIT, readErrorBody } from '@/lib/vendorApi';

export type SecurityOpsTab = 'lockouts' | 'audit' | 'smtp' | 'readiness';

type LockoutAccountRow = {
  id: string;
  userName: string;
  emailMasked: string;
  isEnabled: boolean;
  isLockedOut: boolean;
  lockoutEndUtc: string | null;
  remainingSeconds: number;
  failedAttemptsCurrentWindow: number;
  trueLockCount30d: number;
  lastLockReason: string | null;
  lastLockedAtUtc: string | null;
};

type LockoutEventRow = {
  id: string;
  userId: string;
  userName: string;
  reasonCode: string;
  authMethod: string;
  failedAttemptCount: number;
  progressiveLevel: number;
  startedAtUtc: string;
  endsAtUtc: string;
  durationSeconds: number;
  clientIpMasked: string | null;
  deviceSummary: string | null;
  status: 'ActiveLock' | 'Unlocked' | 'Expired';
  unlockedAtUtc: string | null;
  unlockedByAdmin: string | null;
  unlockMethod: string | null;
  unlockReason: string | null;
};

type AuditEventRow = {
  id: string;
  occurredAtUtc: string;
  actorUserId: string | null;
  actorUserName: string;
  actionCode: string;
  category: string;
  subjectType: string | null;
  subjectId: string | null;
  correlationId: string | null;
  previousHashPrefix: string;
  eventHashPrefix: string;
};

type AuditIntegritySnapshot = {
  verifiedAtUtc: string;
  isValid: boolean;
  eventCount: number;
  headHashPrefix: string | null;
  failureCode: string | null;
  checkpointSinkConfigured: boolean;
  lastCheckpointVerifiedAtUtc: string | null;
  lastCheckpointFailureType: string | null;
};

type SmtpDeliveryLogRow = {
  id: string;
  createdAtUtc: string;
  category: string;
  recipientMasked: string;
  status: string;
  durationMs: number;
  errorCode: string | null;
};

type SystemSubsystemReadiness = {
  code: string;
  title: string;
  status: string;
  mode: string;
  summary: string;
  lastVerifiedAtUtc?: string | null;
  // Only on `signing_infrastructure` (Development automatic signing). Never contains a PIN or private key.
  phase?: string;
  toolInstalled?: boolean;
  tokenPresent?: boolean;
  keysPresent?: boolean;
  pkcs11Connected?: boolean;
  restartRequired?: boolean;
  lastHealthCheckUtc?: string | null;
  lastErrorCode?: string | null;
  lastError?: string | null;
  recoveryAttempts?: number;
  lastRecoveryUtc?: string | null;
  publicKeys?: { purpose: string; keyId: string; active: boolean; sha256Fingerprint: string }[];
};

const LOCK_REASON_LABELS: Record<string, string> = {
  password_failures: 'تلاش‌های ناموفق گذرواژه',
  totp_failures: 'کدهای ناموفق Authenticator',
  recovery_code_failures: 'کدهای ناموفق بازیابی MFA',
  email_otp_failures: 'کدهای ناموفق ایمیل',
  identity_lockout: 'قفل امنیتی حساب',
};

const AUDIT_CATEGORY_LABELS: Record<string, string> = {
  authentication: 'احراز هویت و نشست‌ها',
  smtp: 'تنظیمات و اعلان ایمیل',
  approvals: 'چهارچشمی و تأییدها',
  licensing: 'صدور مجوز و راه‌اندازی',
  commercial: 'عملیات تجاری و مشتریان',
};

async function readOpsError(response: Response, fallback: string): Promise<string> {
  let body = await readErrorBody(response);
  if (typeof body.userMessage === 'string' && body.userMessage.trim()) return body.userMessage;
  if (typeof body.message === 'string' && body.message.trim()) return body.message;
  if (typeof body.errorCode === 'string' && body.errorCode.trim()) {
    body = { ...body, error: body.errorCode };
  }
  if (typeof body.error === 'string') {
    if (body.error === 'plaintext_smtp_forbidden_in_production') {
      return 'ارسال ایمیل بدون رمزنگاری TLS در محیط عملیاتی (Production) مجاز نیست.';
    }
    if (body.error === 'invalid_unlock_reason') {
      return 'ثبت دلیل مدیریتی معتبر (حداقل ۵ نویسه) برای بازگشایی قفل حساب الزامی است.';
    }
    if (body.error === 'concurrency_conflict') {
      return 'این تنظیمات هم‌زمان توسط مدیر دیگری تغییر کرده است؛ صفحه را تازه‌سازی کنید.';
    }
  }
  return commonStatusMessage(response.status) ?? fallback;
}

export function VendorSecurityOperations({
  permissions,
  initialTab,
}: {
  permissions: string[];
  initialTab?: SecurityOpsTab | undefined;
}) {
  const canManageAdmins = permissions.includes('vendor.administrators.manage');
  const canReadAudit = permissions.includes('vendor.audit.read');

  const resolvedDefaultTab: SecurityOpsTab = initialTab
    ? initialTab
    : canManageAdmins
      ? 'lockouts'
      : canReadAudit
        ? 'audit'
        : 'readiness';

  const [tab, setTab] = useState<SecurityOpsTab>(resolvedDefaultTab);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [feedback, setFeedback] = useState<{ variant: AlertVariant; message: string } | null>(null);

  // PR-2 Lockout state
  const [lockSummary, setLockSummary] = useState({
    currentlyLockedAccounts: 0,
    lockoutsLast24h: 0,
    lockoutsLast7d: 0,
    manualUnlocksLast30d: 0,
  });
  const [lockAccounts, setLockAccounts] = useState<LockoutAccountRow[]>([]);
  const [lockEvents, setLockEvents] = useState<LockoutEventRow[]>([]);
  const [unlockTarget, setUnlockTarget] = useState<LockoutAccountRow | null>(null);
  const [unlockReason, setUnlockReason] = useState('');

  // PR-4 Audit state
  const [auditEvents, setAuditEvents] = useState<AuditEventRow[]>([]);
  const [auditPage, setAuditPage] = useState(1);
  const [auditTotal, setAuditTotal] = useState(0);
  const [auditCategory, setAuditCategory] = useState('');
  const [auditSearch, setAuditSearch] = useState('');
  const [auditIntegrity, setAuditIntegrity] = useState<AuditIntegritySnapshot | null>(null);

  // PR-5 SMTP state
  const [smtpEnvName, setSmtpEnvName] = useState('');
  const [allowPlaintextDev, setAllowPlaintextDev] = useState(false);
  const [smtpEffectiveSource, setSmtpEffectiveSource] = useState('unconfigured');
  const [smtpEnabled, setSmtpEnabled] = useState(false);
  const [smtpHost, setSmtpHost] = useState('');
  const [smtpPort, setSmtpPort] = useState('587');
  const [smtpSecurityMode, setSmtpSecurityMode] = useState('StartTls');
  const [smtpUserName, setSmtpUserName] = useState('');
  const [smtpNewPassword, setSmtpNewPassword] = useState('');
  const [smtpClearPassword, setSmtpClearPassword] = useState(false);
  const [smtpHasSavedPassword, setSmtpHasSavedPassword] = useState(false);
  const [smtpFromAddress, setSmtpFromAddress] = useState('');
  const [smtpFromDisplayName, setSmtpFromDisplayName] = useState('Faranou Vendor Control Plane');
  const [smtpTimeoutSeconds, setSmtpTimeoutSeconds] = useState('15');
  const [smtpRowVersion, setSmtpRowVersion] = useState<string | null>(null);
  const [smtpTestRecipient, setSmtpTestRecipient] = useState('');
  const [smtpLogs, setSmtpLogs] = useState<SmtpDeliveryLogRow[]>([]);

  // PR-9 System Readiness state
  const [readinessEnv, setReadinessEnv] = useState('');
  const [readinessHealth, setReadinessHealth] = useState('');
  const [readinessSubsystems, setReadinessSubsystems] = useState<SystemSubsystemReadiness[]>([]);

  const loadLockouts = useCallback(async () => {
    if (!canManageAdmins) return;
    setLoading(true);
    try {
      const res = await fetch('/api/admin/security/lockouts?page=1&pageSize=25', GET_INIT);
      if (!res.ok) throw new Error(await readOpsError(res, 'بارگذاری گزارش قفل حساب‌ها انجام نشد.'));
      const body = (await res.json()) as {
        summary: typeof lockSummary;
        accounts: LockoutAccountRow[];
        events: { items: LockoutEventRow[] };
      };
      setLockSummary(body.summary);
      setLockAccounts(body.accounts);
      setLockEvents(body.events.items);
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'خطا در بارگذاری وضعیت قفل حساب‌ها.' });
    } finally {
      setLoading(false);
    }
  }, [canManageAdmins]);

  const loadAudit = useCallback(async () => {
    if (!canReadAudit) return;
    setLoading(true);
    try {
      const params = new URLSearchParams({
        page: String(auditPage),
        pageSize: '25',
      });
      if (auditCategory) params.set('category', auditCategory);
      if (auditSearch.trim()) params.set('search', auditSearch.trim());

      const [eventsRes, integrityRes] = await Promise.all([
        fetch(`/api/admin/audit/events?${params.toString()}`, GET_INIT),
        fetch('/api/admin/audit/integrity', GET_INIT),
      ]);
      if (!eventsRes.ok) throw new Error(await readOpsError(eventsRes, 'بارگذاری رخدادهای Audit انجام نشد.'));
      const eventsBody = (await eventsRes.json()) as { totalCount: number; items: AuditEventRow[] };
      setAuditEvents(eventsBody.items);
      setAuditTotal(eventsBody.totalCount);

      if (integrityRes.ok) {
        setAuditIntegrity((await integrityRes.json()) as AuditIntegritySnapshot);
      }
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'خطا در بارگذاری دفتر ممیزی امنیتی.' });
    } finally {
      setLoading(false);
    }
  }, [auditCategory, auditPage, auditSearch, canReadAudit]);

  const loadSmtp = useCallback(async () => {
    if (!canManageAdmins) return;
    setLoading(true);
    try {
      const res = await fetch('/api/admin/smtp', GET_INIT);
      if (!res.ok) throw new Error(await readOpsError(res, 'بارگذاری تنظیمات SMTP انجام نشد.'));
      const body = (await res.json()) as {
        environmentName: string;
        allowPlaintextDevSmtp: boolean;
        effectiveSource: string;
        configuration: {
          enabled: boolean;
          smtpHost: string;
          smtpPort: number;
          securityMode: string;
          userName: string;
          hasSavedPassword: boolean;
          fromAddress: string;
          fromDisplayName: string;
          timeoutSeconds: number;
          rowVersion: string | null;
        };
        deliveryLogs: SmtpDeliveryLogRow[];
      };
      setSmtpEnvName(body.environmentName);
      setAllowPlaintextDev(body.allowPlaintextDevSmtp);
      setSmtpEffectiveSource(body.effectiveSource);
      setSmtpEnabled(body.configuration.enabled);
      setSmtpHost(body.configuration.smtpHost);
      setSmtpPort(String(body.configuration.smtpPort));
      setSmtpSecurityMode(body.configuration.securityMode);
      setSmtpUserName(body.configuration.userName);
      setSmtpHasSavedPassword(body.configuration.hasSavedPassword);
      setSmtpFromAddress(body.configuration.fromAddress);
      setSmtpFromDisplayName(body.configuration.fromDisplayName);
      setSmtpTimeoutSeconds(String(body.configuration.timeoutSeconds));
      setSmtpRowVersion(body.configuration.rowVersion);
      setSmtpNewPassword('');
      setSmtpClearPassword(false);
      setSmtpLogs(body.deliveryLogs);
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'خطا در بارگذاری تنظیمات SMTP.' });
    } finally {
      setLoading(false);
    }
  }, [canManageAdmins]);

  const loadReadiness = useCallback(async () => {
    setLoading(true);
    try {
      const res = await fetch('/api/admin/system-readiness', GET_INIT);
      if (!res.ok) throw new Error(await readOpsError(res, 'بارگذاری وضعیت آمادگی عملیاتی انجام نشد.'));
      const body = (await res.json()) as {
        environmentName: string;
        overallHealth: string;
        subsystems: SystemSubsystemReadiness[];
      };
      setReadinessEnv(body.environmentName);
      setReadinessHealth(body.overallHealth);
      setReadinessSubsystems(body.subsystems);
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'خطا در بارگذاری آمادگی زیرساخت.' });
    } finally {
      setLoading(false);
    }
  }, []);

  useEffect(() => {
    if (tab === 'lockouts') void loadLockouts();
    else if (tab === 'audit') void loadAudit();
    else if (tab === 'smtp') void loadSmtp();
    else void loadReadiness();
  }, [tab, loadLockouts, loadAudit, loadSmtp, loadReadiness]);

  async function submitAdminUnlock(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (!unlockTarget || busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch(`/api/admin/security/lockouts/${encodeURIComponent(unlockTarget.id)}/unlock`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({ reason: unlockReason.trim() }),
      });
      if (!res.ok) throw new Error(await readOpsError(res, 'بازگشایی قفل حساب انجام نشد.'));
      setUnlockTarget(null);
      setUnlockReason('');
      setFeedback({ variant: 'success', message: 'قفل حساب مدیر انتخاب‌شده با ثبت در زنجیره ممیزی باز شد.' });
      await loadLockouts();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'بازگشایی قفل انجام نشد.' });
    } finally {
      setBusy(false);
    }
  }

  async function handleExportAuditCsv() {
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/admin/audit/export', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({
          category: auditCategory || null,
          search: auditSearch.trim() || null,
        }),
      });
      if (!res.ok) throw new Error(await readOpsError(res, 'خروجی CSV دفتر ممیزی ایجاد نشد.'));
      const blob = await res.blob();
      const url = URL.createObjectURL(blob);
      const link = document.createElement('a');
      link.href = url;
      link.download = 'vendor-security-audit.csv';
      document.body.appendChild(link);
      link.click();
      link.remove();
      URL.revokeObjectURL(url);
      setFeedback({ variant: 'success', message: 'فایل گزارش امنیتی CSV (سازگار با Excel و ایمن در برابر Formula Injection) دانلود شد.' });
      await loadAudit();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'تولید خروجی گزارش ناموفق بود.' });
    } finally {
      setBusy(false);
    }
  }

  async function handleSaveSmtp(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/admin/smtp', {
        method: 'PUT',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({
          enabled: smtpEnabled,
          smtpHost: smtpHost.trim(),
          smtpPort: Number(smtpPort) || 587,
          securityMode: smtpSecurityMode,
          userName: smtpUserName.trim() || null,
          newPassword: smtpNewPassword || null,
          clearPassword: smtpClearPassword,
          fromAddress: smtpFromAddress.trim(),
          fromDisplayName: smtpFromDisplayName.trim(),
          timeoutSeconds: Number(smtpTimeoutSeconds) || 15,
          rowVersion: smtpRowVersion,
        }),
      });
      if (!res.ok) throw new Error(await readOpsError(res, 'ذخیره تنظیمات SMTP انجام نشد.'));
      setFeedback({ variant: 'success', message: 'تنظیمات SMTP به صورت رمزنگاری‌شده (Data Protection) ذخیره شد.' });
      await loadSmtp();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'ذخیره تنظیمات SMTP ناموفق بود.' });
    } finally {
      setBusy(false);
    }
  }

  async function handleTestSmtpConnection() {
    if (busy) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/admin/smtp/test-connection', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'X-CSRF-TOKEN': csrf },
      });
      if (!res.ok) throw new Error(await readOpsError(res, 'اجرای تست اتصال SMTP انجام نشد.'));
      const body = (await res.json()) as { succeeded: boolean; durationMs: number; errorCode: string | null };
      setFeedback({
        variant: body.succeeded ? 'success' : 'error',
        message: body.succeeded
          ? `اتصال به سرور SMTP و دست‌دهی امنیتی در ${toPersianDigits(body.durationMs)} میلی‌ثانیه تأیید شد.`
          : `تست اتصال SMTP ناموفق بود (کد خطا: ${body.errorCode ?? 'unknown'}).`,
      });
      await loadSmtp();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'تست اتصال SMTP ناموفق بود.' });
    } finally {
      setBusy(false);
    }
  }

  async function handleSendTestEmail() {
    if (busy || !smtpTestRecipient.trim()) return;
    setBusy(true);
    setFeedback(null);
    try {
      const csrf = await fetchAntiforgeryToken();
      const res = await fetch('/api/admin/smtp/send-test', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({ recipientEmail: smtpTestRecipient.trim() }),
      });
      if (!res.ok) throw new Error(await readOpsError(res, 'ارسال ایمیل آزمایشی انجام نشد.'));
      const body = (await res.json()) as { succeeded: boolean; durationMs: number; errorCode: string | null };
      setFeedback({
        variant: body.succeeded ? 'success' : 'error',
        message: body.succeeded
          ? `ایمیل آزمایشی بدون داده محرمانه در ${toPersianDigits(body.durationMs)} میلی‌ثانیه ارسال شد.`
          : `ارسال ایمیل آزمایشی ناموفق بود (کد خطا: ${body.errorCode ?? 'unknown'}).`,
      });
      await loadSmtp();
    } catch (err) {
      setFeedback({ variant: 'error', message: err instanceof Error ? err.message : 'ارسال ایمیل آزمایشی ناموفق بود.' });
    } finally {
      setBusy(false);
    }
  }

  return (
    <section aria-labelledby="vendor-sec-ops-heading" dir="rtl" className="space-y-5">
      <div className="page-heading">
        <div>
          <span className="eyebrow">حاکمیت امنیت، ممیزی و زیرساخت</span>
          <h1 id="vendor-sec-ops-heading">عملیات امنیتی، ممیزی و آمادگی عملیاتی</h1>
          <p>
            مدیریت قفل حساب‌ها، کاوش زنجیره هش Audit با خروجی CSV، پیکربندی رمزنگاری‌شده SMTP و پایش آمادگی امضاکننده و زیرساخت.
          </p>
        </div>
        <Button
          type="button"
          variant="outline"
          size="sm"
          onClick={() => {
            if (tab === 'lockouts') void loadLockouts();
            else if (tab === 'audit') void loadAudit();
            else if (tab === 'smtp') void loadSmtp();
            else void loadReadiness();
          }}
          disabled={loading || busy}
        >
          <RefreshCw className={`size-4 ${loading ? 'animate-spin' : ''}`} />
          <span>تازه‌سازی</span>
        </Button>
      </div>

      <div className="fn-tab-strip" role="tablist" aria-label="بخش‌های عملیات امنیتی">
        {canManageAdmins ? (
          <button
            type="button"
            role="tab"
            aria-selected={tab === 'lockouts'}
            className={`fn-tab-btn ${tab === 'lockouts' ? 'fn-tab-btn-active' : ''}`}
            onClick={() => { setTab('lockouts'); setFeedback(null); }}
          >
            <Lock className="size-4" />
            <span>مدیریت قفل حساب‌ها</span>
          </button>
        ) : null}
        {canReadAudit ? (
          <button
            type="button"
            role="tab"
            aria-selected={tab === 'audit'}
            className={`fn-tab-btn ${tab === 'audit' ? 'fn-tab-btn-active' : ''}`}
            onClick={() => { setTab('audit'); setFeedback(null); }}
          >
            <FileSearch className="size-4" />
            <span>گزارش‌های امنیتی و Audit</span>
          </button>
        ) : null}
        {canManageAdmins ? (
          <button
            type="button"
            role="tab"
            aria-selected={tab === 'smtp'}
            className={`fn-tab-btn ${tab === 'smtp' ? 'fn-tab-btn-active' : ''}`}
            onClick={() => { setTab('smtp'); setFeedback(null); }}
          >
            <Mail className="size-4" />
            <span>تنظیمات SMTP و اعلان‌ها</span>
          </button>
        ) : null}
        <button
          type="button"
          role="tab"
          aria-selected={tab === 'readiness'}
          className={`fn-tab-btn ${tab === 'readiness' ? 'fn-tab-btn-active' : ''}`}
          onClick={() => { setTab('readiness'); setFeedback(null); }}
        >
          <Activity className="size-4" />
          <span>آمادگی عملیاتی زیرساخت</span>
        </button>
      </div>

      {feedback ? <InlineAlert variant={feedback.variant}>{feedback.message}</InlineAlert> : null}

      {/* TAB 1: LOCKOUTS (PR-2) */}
      {tab === 'lockouts' && canManageAdmins ? (
        <div className="space-y-5">
          <div className="metrics">
            <Card className="metric">
              <CardContent>
                <span>حساب‌های قفل‌شده فعلی</span>
                <b className={lockSummary.currentlyLockedAccounts > 0 ? 'text-red-700' : 'green'}>
                  {toPersianDigits(lockSummary.currentlyLockedAccounts)}
                </b>
                <small>قفل پلکانی فعال (۱۵ دقیقه تا ۱۲ ساعت)</small>
              </CardContent>
            </Card>
            <Card className="metric">
              <CardContent>
                <span>رخداد قفل در ۲۴ ساعت اخیر</span>
                <b>{toPersianDigits(lockSummary.lockoutsLast24h)}</b>
                <small>محافظت در برابر Brute-Force</small>
              </CardContent>
            </Card>
            <Card className="metric">
              <CardContent>
                <span>رخداد قفل در ۷ روز اخیر</span>
                <b>{toPersianDigits(lockSummary.lockoutsLast7d)}</b>
                <small>پایش روند تلاش‌های ناموفق</small>
              </CardContent>
            </Card>
            <Card className="metric">
              <CardContent>
                <span>بازگشایی مدیریتی (۳۰ روز)</span>
                <b>{toPersianDigits(lockSummary.manualUnlocksLast30d)}</b>
                <small>با ثبت دلیل و شناسه مدیر</small>
              </CardContent>
            </Card>
          </div>

          <Card>
            <CardHeader>
              <CardTitle>وضعیت قفل و تلاش‌های ناموفق حساب‌های مدیران</CardTitle>
              <CardDescription>
                تفکیک دقیق تعداد تلاش‌های ناموفق جاری از تعداد واقعی دفعات قفل شدن حساب در ۳۰ روز گذشته.
              </CardDescription>
            </CardHeader>
            <CardContent>
              <div className="table-wrap">
                <table className="vendor-table">
                  <thead>
                    <tr>
                      <th scope="col">نام کاربری</th>
                      <th scope="col">ایمیل (پوشش‌دار)</th>
                      <th scope="col">وضعیت قفل</th>
                      <th scope="col">تلاش ناموفق جاری</th>
                      <th scope="col">دفعات قفل (۳۰ روز)</th>
                      <th scope="col">آخرین علت قفل</th>
                      <th scope="col">عملیات</th>
                    </tr>
                  </thead>
                  <tbody>
                    {lockAccounts.map(acc => (
                      <tr key={acc.id}>
                        <td className="font-semibold" dir="ltr">{acc.userName}</td>
                        <td dir="ltr">{acc.emailMasked}</td>
                        <td>
                          {acc.isLockedOut ? (
                            <span className="status danger">
                              قفل تا {acc.lockoutEndUtc ? formatDateTime(acc.lockoutEndUtc) : ''}
                            </span>
                          ) : (
                            <span className="status ok">آزاد</span>
                          )}
                        </td>
                        <td>{toPersianDigits(acc.failedAttemptsCurrentWindow)}</td>
                        <td>{toPersianDigits(acc.trueLockCount30d)}</td>
                        <td>{acc.lastLockReason ? (LOCK_REASON_LABELS[acc.lastLockReason] ?? acc.lastLockReason) : '—'}</td>
                        <td>
                          {acc.isLockedOut || acc.failedAttemptsCurrentWindow > 0 ? (
                            <Button
                              type="button"
                              variant="outline"
                              size="sm"
                              onClick={() => {
                                setUnlockTarget(acc);
                                setUnlockReason('');
                              }}
                              disabled={busy}
                            >
                              <Unlock className="size-3.5" />
                              <span>بازگشایی قفل</span>
                            </Button>
                          ) : (
                            <span className="text-xs text-slate-400">بدون محدودیت</span>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>تاریخچه کامل قفل و بازگشایی حساب‌ها</CardTitle>
              <CardDescription>
                شامل علت قفل، سطح پلکانی، مدت، IP پوشش‌دار، خلاصه مرورگر و مشخصات مدیر بازکننده قفل.
              </CardDescription>
            </CardHeader>
            <CardContent>
              {lockEvents.length === 0 ? (
                <p className="text-sm text-slate-500">هیچ رخداد قفل حسابی ثبت نشده است.</p>
              ) : (
                <div className="table-wrap">
                  <table className="vendor-table">
                    <thead>
                      <tr>
                        <th scope="col">حساب</th>
                        <th scope="col">علت / روش</th>
                        <th scope="col">سطح پلکانی</th>
                        <th scope="col">زمان شروع</th>
                        <th scope="col">مدت (دقیقه)</th>
                        <th scope="col">مبدأ (پوشش‌دار)</th>
                        <th scope="col">وضعیت و بازگشایی</th>
                      </tr>
                    </thead>
                    <tbody>
                      {lockEvents.map(ev => (
                        <tr key={ev.id}>
                          <td dir="ltr">{ev.userName}</td>
                          <td>{LOCK_REASON_LABELS[ev.reasonCode] ?? ev.reasonCode} ({ev.authMethod})</td>
                          <td>سطح {toPersianDigits(ev.progressiveLevel)}</td>
                          <td>{formatDateTime(ev.startedAtUtc)}</td>
                          <td>{toPersianDigits(Math.round(ev.durationSeconds / 60))}</td>
                          <td dir="ltr">{ev.clientIpMasked ?? '—'} · {ev.deviceSummary ?? ''}</td>
                          <td>
                            {ev.status === 'Unlocked'
                              ? `باز شده (${ev.unlockedByAdmin ?? ev.unlockMethod ?? ''}) ${ev.unlockReason ? `— ${ev.unlockReason}` : ''}`
                              : ev.status === 'ActiveLock'
                                ? 'در حال قفل'
                                : 'منقضی‌شده'}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </CardContent>
          </Card>
        </div>
      ) : null}

      {/* TAB 2: SECURITY AUDIT (PR-4) */}
      {tab === 'audit' && canReadAudit ? (
        <div className="space-y-5">
          {auditIntegrity ? (
            <Card>
              <CardContent className="flex flex-wrap items-center justify-between gap-4 pt-5">
                <div className="flex items-start gap-3">
                  {auditIntegrity.isValid ? (
                    <CheckCircle2 className="size-6 shrink-0 text-emerald-700 mt-0.5" />
                  ) : (
                    <ShieldAlert className="size-6 shrink-0 text-red-700 mt-0.5" />
                  )}
                  <div>
                    <strong className="block text-sm text-slate-900">
                      {auditIntegrity.isValid
                        ? `یکپارچگی زنجیره رمزنگاری SHA-256 تأیید شد (${toPersianDigits(auditIntegrity.eventCount)} رخداد بدون دستکاری)`
                        : `هشدار نقض زنجیره ممیزی (${auditIntegrity.failureCode ?? 'unknown'})`}
                    </strong>
                    <span className="text-xs text-slate-600">
                      سرشاخه فعلی (Head Hash): <code dir="ltr">{auditIntegrity.headHashPrefix ?? '—'}…</code> | وضعیت مقصد Checkpoint مستقل:{' '}
                      {auditIntegrity.checkpointSinkConfigured ? 'پیکربندی‌شده' : 'صرفاً زنجیره دیتابیس (OperationalPending)'}
                    </span>
                  </div>
                </div>
                <Button type="button" variant="outline" onClick={() => void handleExportAuditCsv()} disabled={busy}>
                  <Download className="size-4" />
                  <span>خروجی CSV / Excel</span>
                </Button>
              </CardContent>
            </Card>
          ) : null}

          <Card>
            <CardHeader>
              <CardTitle>دفتر ممیزی امنیتی و عملیاتی (Append-Only Hash Chain)</CardTitle>
              <CardDescription>
                فیلتر سمت سرور بر اساس دسته‌بندی یا عبارت کلیدی؛ عاری از هرگونه رمز، کلید خصوصی یا توکن خام.
              </CardDescription>
            </CardHeader>
            <CardContent className="space-y-4">
              <div className="grid gap-3 md:grid-cols-3">
                <FormField id="audit-filter-category" label="دسته‌بندی رخداد">
                  <select
                    id="audit-filter-category"
                    className="vendor-select w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm"
                    value={auditCategory}
                    onChange={e => {
                      setAuditCategory(e.target.value);
                      setAuditPage(1);
                    }}
                  >
                    <option value="">همه دسته‌بندی‌ها</option>
                    <option value="authentication">احراز هویت، MFA و نشست‌ها</option>
                    <option value="smtp">تنظیمات و اعلان ایمیل (SMTP)</option>
                    <option value="licensing">صدور مجوز، راه‌اندازی و ابطال</option>
                    <option value="approvals">تصمیم‌گیری درخواست‌ها</option>
                    <option value="commercial">مشتریان، قراردادها و فروش</option>
                  </select>
                </FormField>
                <FormField id="audit-filter-search" label="جستجو در کد عملیات / شناسه موضوع / CorrelationId">
                  <TextInput
                    dir="ltr"
                    value={auditSearch}
                    onChange={e => {
                      setAuditSearch(e.target.value);
                      setAuditPage(1);
                    }}
                    placeholder="vendor.auth.totp"
                  />
                </FormField>
                <div className="flex items-end">
                  <Button type="button" variant="outline" onClick={() => void loadAudit()} disabled={loading}>
                    اعمال فیلتر
                  </Button>
                </div>
              </div>

              <div className="table-wrap">
                <table className="vendor-table">
                  <thead>
                    <tr>
                      <th scope="col">زمان ثبت</th>
                      <th scope="col">دسته</th>
                      <th scope="col">کد عملیات</th>
                      <th scope="col">عامل (مدیر)</th>
                      <th scope="col">موجودیت هدف</th>
                      <th scope="col">پیشوند هش زنجیره</th>
                    </tr>
                  </thead>
                  <tbody>
                    {auditEvents.map(ev => (
                      <tr key={ev.id}>
                        <td>{formatDateTime(ev.occurredAtUtc)}</td>
                        <td>{AUDIT_CATEGORY_LABELS[ev.category] ?? ev.category}</td>
                        <td dir="ltr" className="font-mono text-xs">{ev.actionCode}</td>
                        <td dir="ltr">{ev.actorUserName}</td>
                        <td dir="ltr" className="text-xs">
                          {ev.subjectType ? `${ev.subjectType}:${ev.subjectId ?? ''}` : '—'}
                        </td>
                        <td dir="ltr" className="font-mono text-xs text-slate-500">{ev.eventHashPrefix}…</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>

              <div className="flex items-center justify-between text-xs text-slate-600">
                <span>مجموع رخدادهای منطبق: {toPersianDigits(auditTotal)}</span>
                <div className="flex gap-2">
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={auditPage <= 1 || loading}
                    onClick={() => setAuditPage(p => Math.max(1, p - 1))}
                  >
                    قبلی
                  </Button>
                  <Button
                    type="button"
                    variant="outline"
                    size="sm"
                    disabled={auditPage * 25 >= auditTotal || loading}
                    onClick={() => setAuditPage(p => p + 1)}
                  >
                    بعدی
                  </Button>
                </div>
              </div>
            </CardContent>
          </Card>
        </div>
      ) : null}

      {/* TAB 3: SMTP & NOTIFICATIONS (PR-5) */}
      {tab === 'smtp' && canManageAdmins ? (
        <div className="space-y-5">
          <Card>
            <CardHeader>
              <CardTitle>پیکربندی رمزنگاری‌شده سرور ایمیل (SMTP)</CardTitle>
              <CardDescription>
                محیط جاری: <strong dir="ltr">{smtpEnvName || 'Production'}</strong> | منبع فعال: <strong dir="ltr">{smtpEffectiveSource}</strong> | گذرواژه SMTP با کلید Data Protection (<code dir="ltr">Faranou.Vendor.SmtpSecret.v1</code>) رمزنگاری شده و هرگز به مرورگر بازگردانده نمی‌شود.
              </CardDescription>
            </CardHeader>
            <CardContent className="space-y-4">
              <form className="space-y-4" onSubmit={handleSaveSmtp}>
                <label className="flex items-center gap-2.5 text-sm font-medium text-slate-900 cursor-pointer">
                  <input
                    type="checkbox"
                    checked={smtpEnabled}
                    onChange={e => setSmtpEnabled(e.target.checked)}
                    disabled={busy}
                  />
                  <span>فعال‌سازی ارسال ایمیل‌های بازیابی و هشدارهای امنیتی</span>
                </label>

                <div className="grid gap-4 md:grid-cols-3">
                  <FormField id="smtp-host" label="نشانی سرور SMTP" required={smtpEnabled}>
                    <TextInput
                      dir="ltr"
                      value={smtpHost}
                      onChange={e => setSmtpHost(e.target.value)}
                      placeholder="smtp.company.example"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="smtp-port" label="پورت" required={smtpEnabled}>
                    <TextInput
                      dir="ltr"
                      inputMode="numeric"
                      value={smtpPort}
                      onChange={e => setSmtpPort(e.target.value)}
                      placeholder="587"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="smtp-security-mode" label="حالت امنیت انتقال (TLS)">
                    <select
                      id="smtp-security-mode"
                      className="vendor-select w-full rounded-lg border border-slate-300 bg-white px-3 py-2 text-sm"
                      value={smtpSecurityMode}
                      onChange={e => setSmtpSecurityMode(e.target.value)}
                      disabled={busy}
                    >
                      <option value="StartTls">STARTTLS (پیشنهادی — پورت 587)</option>
                      <option value="ImplicitTls">Implicit TLS / SSL (پورت 465)</option>
                      {allowPlaintextDev ? (
                        <option value="NoneDevOnly">بدون TLS (صرفاً محیط Development / Testing)</option>
                      ) : null}
                    </select>
                  </FormField>
                </div>

                <div className="grid gap-4 md:grid-cols-2">
                  <FormField id="smtp-username" label="نام کاربری احراز هویت SMTP">
                    <TextInput
                      dir="ltr"
                      autoComplete="off"
                      value={smtpUserName}
                      onChange={e => setSmtpUserName(e.target.value)}
                      placeholder="noreply@company.example"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField
                    id="smtp-password"
                    label="گذرواژه جدید SMTP"
                    hint={
                      smtpHasSavedPassword
                        ? 'یک گذرواژه رمزنگاری‌شده ذخیره شده است (••••••••). در صورت خالی گذاشتن، مقدار فعلی حفظ می‌شود.'
                        : 'هنوز گذرواژه‌ای ذخیره نشده است.'
                    }
                  >
                    <PasswordInput
                      autoComplete="new-password"
                      value={smtpNewPassword}
                      onChange={e => setSmtpNewPassword(e.target.value)}
                      placeholder={smtpHasSavedPassword ? '•••••••• (بدون تغییر)' : 'گذرواژه سرور ایمیل'}
                      disabled={busy || smtpClearPassword}
                    />
                  </FormField>
                </div>

                {smtpHasSavedPassword ? (
                  <label className="flex items-center gap-2 text-xs text-slate-600 cursor-pointer">
                    <input
                      type="checkbox"
                      checked={smtpClearPassword}
                      onChange={e => setSmtpClearPassword(e.target.checked)}
                      disabled={busy}
                    />
                    <span>حذف گذرواژه ذخیره‌شده فعلی</span>
                  </label>
                ) : null}

                <div className="grid gap-4 md:grid-cols-3">
                  <FormField id="smtp-from-address" label="نشانی ایمیل فرستنده" required={smtpEnabled}>
                    <TextInput
                      dir="ltr"
                      type="email"
                      value={smtpFromAddress}
                      onChange={e => setSmtpFromAddress(e.target.value)}
                      placeholder="vendor-security@company.example"
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="smtp-from-display" label="نام نمایشی فرستنده">
                    <TextInput
                      value={smtpFromDisplayName}
                      onChange={e => setSmtpFromDisplayName(e.target.value)}
                      disabled={busy}
                    />
                  </FormField>
                  <FormField id="smtp-timeout" label="مهلت زمانی اتصال (ثانیه)">
                    <TextInput
                      dir="ltr"
                      inputMode="numeric"
                      value={smtpTimeoutSeconds}
                      onChange={e => setSmtpTimeoutSeconds(e.target.value)}
                      disabled={busy}
                    />
                  </FormField>
                </div>

                <div className="flex flex-wrap items-center gap-3 pt-1">
                  <Button type="submit" disabled={busy}>
                    ذخیره تنظیمات رمزنگاری‌شده SMTP
                  </Button>
                  <Button type="button" variant="outline" onClick={() => void handleTestSmtpConnection()} disabled={busy}>
                    تست اتصال سرور SMTP
                  </Button>
                </div>
              </form>

              <div className="border-t border-slate-200 pt-4">
                <div className="flex flex-wrap items-end gap-3">
                  <div className="min-w-72 flex-1">
                    <FormField id="smtp-test-recipient" label="ارسال ایمیل آزمایشی به نشانی گیرنده">
                      <TextInput
                        dir="ltr"
                        type="email"
                        value={smtpTestRecipient}
                        onChange={e => setSmtpTestRecipient(e.target.value)}
                        placeholder="security-team@company.example"
                        disabled={busy}
                      />
                    </FormField>
                  </div>
                  <Button
                    type="button"
                    variant="outline"
                    onClick={() => void handleSendTestEmail()}
                    disabled={busy || !smtpTestRecipient.trim()}
                  >
                    <Send className="size-4" />
                    <span>ارسال ایمیل آزمایشی</span>
                  </Button>
                </div>
              </div>
            </CardContent>
          </Card>

          <Card>
            <CardHeader>
              <CardTitle>تاریخچه تست اتصال و تحویل ایمیل (بدون داده محرمانه)</CardTitle>
            </CardHeader>
            <CardContent>
              {smtpLogs.length === 0 ? (
                <p className="text-sm text-slate-500">هنوز هیچ تراکنش ایمیلی ثبت نشده است.</p>
              ) : (
                <div className="table-wrap">
                  <table className="vendor-table">
                    <thead>
                      <tr>
                        <th scope="col">زمان</th>
                        <th scope="col">نوع پیام</th>
                        <th scope="col">گیرنده (پوشش‌دار)</th>
                        <th scope="col">وضعیت</th>
                        <th scope="col">مدت (ms)</th>
                        <th scope="col">کد خطا</th>
                      </tr>
                    </thead>
                    <tbody>
                      {smtpLogs.map(log => (
                        <tr key={log.id}>
                          <td>{formatDateTime(log.createdAtUtc)}</td>
                          <td dir="ltr">{log.category}</td>
                          <td dir="ltr">{log.recipientMasked}</td>
                          <td>
                            <span className={log.status === 'Sent' ? 'status ok' : 'status danger'}>
                              {log.status}
                            </span>
                          </td>
                          <td>{toPersianDigits(log.durationMs)}</td>
                          <td dir="ltr">{log.errorCode ?? '—'}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </CardContent>
          </Card>
        </div>
      ) : null}

      {/* TAB 4: SYSTEM OPERATIONAL READINESS (PR-9) */}
      {tab === 'readiness' ? (
        <div className="space-y-4">
          <InlineAlert variant="info" title={`پایش صادقانه زیرساخت عملیاتی (${readinessEnv || 'Server'} — سلامت کلی: ${readinessHealth || '—'})`}>
            موارد نیازمند سخت‌افزار واقعی HSM، اجرای Key Ceremony روی میزبان مقصد یا ذخیره‌گاه مستقل Checkpoint بدون شبیه‌سازی ساختگی به صورت شفاف با وضعیت <code dir="ltr">OperationalPending</code> یا <code dir="ltr">GateClosedByPolicy</code> نمایش داده می‌شوند.
          </InlineAlert>
          <div className="grid gap-4 md:grid-cols-2">
            {readinessSubsystems.map(sub => (
              <Card key={sub.code}>
                <CardHeader>
                  <div className="flex items-start justify-between gap-2">
                    <CardTitle className="text-base">{sub.title}</CardTitle>
                    <span
                      className={
                        sub.status === 'Ready' || sub.status === 'SoftwareProtectedReady'
                          ? 'status ok'
                          : sub.status === 'Degraded'
                            ? 'status danger'
                            : 'status'
                      }
                    >
                      {sub.status}
                    </span>
                  </div>
                  <CardDescription dir="ltr">Mode: {sub.mode}</CardDescription>
                </CardHeader>
                <CardContent>
                  <p className="text-sm leading-7 text-slate-700">{sub.summary}</p>
                  {sub.code === 'signing_infrastructure' ? (
                    <div className="mt-3 space-y-2 text-sm" data-testid="signing-infrastructure-details">
                      <ul className="grid grid-cols-2 gap-1">
                        <li>ابزار SoftHSM2: {sub.toolInstalled ? 'نصب‌شده' : 'نصب نشده'}</li>
                        <li>Token: {sub.tokenPresent ? 'موجود' : 'ناموجود'}</li>
                        <li>کلیدها: {sub.keysPresent ? 'ساخته‌شده' : 'ناموجود'}</li>
                        <li>اتصال PKCS#11: {sub.pkcs11Connected ? 'برقرار' : 'قطع'}</li>
                        <li>تلاش بازیابی: {sub.recoveryAttempts ?? 0}</li>
                        <li>آخرین بررسی سلامت: {sub.lastHealthCheckUtc ?? '—'}</li>
                      </ul>
                      {sub.lastError ? (
                        <p className="text-red-700">آخرین خطا{sub.lastErrorCode ? <> (<code dir="ltr">{sub.lastErrorCode}</code>)</> : null}: {sub.lastError}</p>
                      ) : null}
                      {sub.publicKeys?.length ? (
                        <ul dir="ltr" className="font-mono text-xs">
                          {sub.publicKeys.map(key => (
                            <li key={key.keyId}>{key.keyId}{key.active ? '' : ' (retired)'} — sha256:{key.sha256Fingerprint}</li>
                          ))}
                        </ul>
                      ) : null}
                    </div>
                  ) : null}
                </CardContent>
              </Card>
            ))}
          </div>
        </div>
      ) : null}

      {/* Admin Unlock Modal */}
      <ModalDialog
        open={Boolean(unlockTarget)}
        onClose={() => setUnlockTarget(null)}
        title="بازگشایی مدیریتی قفل حساب"
        description={
          unlockTarget
            ? `بازگشایی قفل حساب «${unlockTarget.userName}» نیازمند ثبت دلیل رسمی در دفتر ممیزی است.`
            : 'ثبت دلیل رسمی بازگشایی قفل در دفتر ممیزی الزامی است.'
        }
      >
        <form className="space-y-4" onSubmit={submitAdminUnlock}>
          <FormField id="admin-unlock-reason" label="دلیل بازگشایی قفل" required hint="حداقل ۵ نویسه؛ در زنجیره ممیزی ثبت می‌شود.">
            <TextInput
              required
              minLength={5}
              maxLength={300}
              value={unlockReason}
              onChange={e => setUnlockReason(e.target.value)}
              placeholder="مثال: تأیید هویت تلفنی مدیر و رفع خطای ورود کلید"
              disabled={busy}
            />
          </FormField>
          <div className="flex justify-end gap-2">
            <Button type="button" variant="ghost" onClick={() => setUnlockTarget(null)} disabled={busy}>
              انصراف
            </Button>
            <Button type="submit" disabled={busy || unlockReason.trim().length < 5}>
              تأیید و بازگشایی قفل
            </Button>
          </div>
        </form>
      </ModalDialog>
    </section>
  );
}

export default VendorSecurityOperations;
