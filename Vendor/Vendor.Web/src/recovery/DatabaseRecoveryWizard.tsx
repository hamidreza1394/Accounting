import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Button } from '@/components/ui/button';
import {
  CheckboxField,
  FormField,
  InlineAlert,
  PasswordInput,
  TextInput,
  WizardStepper,
} from '@/components/ui/form-primitives';
import { VendorAuthShell } from '../auth/VendorAuthShell';

const BASE_PATH = '/api/system/database-recovery';

type RecoveryStage = {
  stage: string;
  status: string;
  code: string;
  message: string;
  ddlCapable?: boolean | null;
};

type SchemaSummary = {
  state: string;
  appliedCount: number;
  pendingCount: number;
  reviewRequiredCount: number;
};

type DiagnoseResponse = {
  stages: RecoveryStage[];
  schema: SchemaSummary | null;
};

type SavedStatus = {
  hasSavedConnection?: boolean;
  hasSavedMigrationConnection?: boolean;
  updatedAtUtc?: string | null;
  readable?: boolean;
  storeUnreadable?: boolean;
  revision?: number;
};

type Feedback = { variant: 'error' | 'warning' | 'success' | 'info'; text: string };

const STEPS = [
  { step: 1, title: 'عیب‌یابی اتصال', subtitle: 'چهار مرحلهٔ واقعی SQL' },
  { step: 2, title: 'اتصال Runtime', subtitle: 'کم‌اختیار و رمزنگاری‌شده' },
  { step: 3, title: 'هویت Migration', subtitle: 'مجزا و فقط روی همین دیتابیس' },
  { step: 4, title: 'اعمال Migration', subtitle: 'فقط migrationهای ایمن' },
] as const;

const STAGE_ORDER = ['network', 'authentication', 'database_access', 'schema_permissions'] as const;

const STAGE_LABELS: Record<string, string> = {
  network: '۱. شبکه و دسترسی به سرور SQL',
  authentication: '۲. احراز هویت SQL (تفکیک خطای ورود از شبکه)',
  database_access: '۳. دسترسی واقعی به دیتابیس هدف',
  schema_permissions: '۴. ساختار و مجوزهای Schema',
};

function stageStatusBadge(status: string): string {
  if (status === 'succeeded') return 'موفق';
  if (status === 'failed') return 'ناموفق';
  return 'اجرا نشد';
}

function schemaStateLabel(state: string): string {
  switch (state) {
    case 'UpToDate':
      return 'به‌روز و هم‌خوان با برنامه';
    case 'UpdateRequired':
      return 'دارای Migration معلق (وضعیت UpdateRequired)';
    case 'ReviewRequired':
      return 'نیازمند بازبینی دستی مدیر دیتابیس (ReviewRequired)';
    case 'Unsafe':
      return 'دیتابیس خالی یا بدون تاریخچهٔ معتبر Vendor (Unsafe)';
    default:
      return 'وضعیت ساختار هنوز خوانده نشد (Unavailable)';
  }
}

function formatPosixShellArg(value: string): string {
  if (value.length > 0 && /^[A-Za-z0-9_.-]+$/.test(value)) {
    return value;
  }
  return `'${value.replace(/'/g, "'\\''")}'`;
}

async function readJsonBody(response: Response): Promise<Record<string, unknown>> {
  try {
    const body: unknown = await response.json();
    if (body !== null && typeof body === 'object' && !Array.isArray(body)) {
      return body as Record<string, unknown>;
    }
  } catch {
    // Fall through to a fixed Persian message.
  }
  return {};
}

function persianUserMessage(data: Record<string, unknown>, fallback: string): string {
  return typeof data.userMessage === 'string' && data.userMessage.trim().length > 0
    ? data.userMessage
    : fallback;
}

type DatabaseRecoveryWizardProps = {
  onClose: () => void;
};

/**
 * Four-step Persian RTL pre-login database recovery wizard (lazy chunk).
 * Passwords and challenge stay ONLY in React state (browser memory) and are never persisted to storage.
 * All requests go to same-origin loopback pre-login endpoints with CSRF + setup challenge headers.
 */
export function DatabaseRecoveryWizard({ onClose }: DatabaseRecoveryWizardProps) {
  const [step, setStep] = useState(1);
  const [busy, setBusy] = useState(false);
  const [requestToken, setRequestToken] = useState('');
  const [savedStatus, setSavedStatus] = useState<SavedStatus | null>(null);
  const [loadNotice, setLoadNotice] = useState<Feedback | null>(null);

  const [challenge, setChallenge] = useState('');
  const [server, setServer] = useState('localhost');
  const [database, setDatabase] = useState('');
  const [authMode, setAuthMode] = useState<'sql' | 'integrated'>('sql');
  const [userName, setUserName] = useState('');
  const [password, setPassword] = useState('');

  const [diagnoseFeedback, setDiagnoseFeedback] = useState<Feedback | null>(null);
  const [diagnosis, setDiagnosis] = useState<DiagnoseResponse | null>(null);

  const [confirmSave, setConfirmSave] = useState(false);
  const [saveFeedback, setSaveFeedback] = useState<Feedback | null>(null);
  const [runtimeSaved, setRuntimeSaved] = useState(false);
  const [replaceUnreadableStore, setReplaceUnreadableStore] = useState(false);

  const [setupUserName, setSetupUserName] = useState('');
  const [setupPassword, setSetupPassword] = useState('');
  const [migrationUserName, setMigrationUserName] = useState('');
  const [migrationPassword, setMigrationPassword] = useState('');
  const [confirmPrepare, setConfirmPrepare] = useState(false);
  const [prepareFeedback, setPrepareFeedback] = useState<Feedback | null>(null);
  const [migrationSaved, setMigrationSaved] = useState(false);

  const [confirmApply, setConfirmApply] = useState(false);
  const [backupAcknowledged, setBackupAcknowledged] = useState(false);
  const [applyFeedback, setApplyFeedback] = useState<Feedback | null>(null);
  const [applySummary, setApplySummary] = useState<{
    outcome: string;
    errorCode: string | null;
    migrations: string[];
    restartTargetUnchanged: boolean;
    restartTargetServer: string | null;
    restartTargetDatabase: string | null;
  } | null>(null);

  // Snapshot reviewed for an exact (server, database) target and bound to its committed revision.
  const [diagnosedTarget, setDiagnosedTarget] = useState<{ server: string; database: string } | null>(null);
  const [reviewedSnapshot, setReviewedSnapshot] = useState<{ server: string; database: string; revision: number } | null>(null);
  const [statusStale, setStatusStale] = useState(false);
  const [statusNotice, setStatusNotice] = useState<Feedback | null>(null);
  const committedTargetRef = useRef<{ server: string; database: string; revision: number } | null>(null);
  const inputVersionRef = useRef(0);

  // On explicit user opening of the wizard ONLY: fetch antiforgery token and saved-connection flags.
  useEffect(() => {
    let active = true;
    (async () => {
      try {
        const antiforgeryResponse = await fetch(`${BASE_PATH}/antiforgery`, {
          method: 'GET',
          credentials: 'same-origin',
          cache: 'no-store',
        });
        if (antiforgeryResponse.ok) {
          const data = await readJsonBody(antiforgeryResponse);
          if (active && typeof data.requestToken === 'string') {
            setRequestToken(data.requestToken);
          }
        } else if (active) {
          const data = await readJsonBody(antiforgeryResponse);
          setLoadNotice({
            variant: 'warning',
            text: persianUserMessage(
              data,
              'این ویزارد فقط از مرورگر همین سرور (loopback / localhost) باز می‌شود. صفحه را روی سرور و با آدرس https://localhost باز کنید.',
            ),
          });
        }
      } catch {
        if (active) {
          setLoadNotice({
            variant: 'warning',
            text: 'ارتباط با مسیر محلی بازیابی برقرار نشد؛ بررسی کنید مرورگر روی خود سرور و با آدرس https://localhost باز شده است.',
          });
        }
      }

      try {
        const statusResponse = await fetch(`${BASE_PATH}/status`, {
          method: 'GET',
          credentials: 'same-origin',
          cache: 'no-store',
        });
        if (statusResponse.ok) {
          const data = (await statusResponse.json()) as SavedStatus;
          if (active) {
            setSavedStatus(data);
            setRuntimeSaved(data.hasSavedConnection === true);
            setMigrationSaved(data.hasSavedMigrationConnection === true);
          }
        }
      } catch {
        // Non-fatal: status flags are informative only.
      }
    })();
    return () => {
      active = false;
    };
  }, []);

  type RefreshTrigger = 'mount' | 'diagnose' | 'save' | 'prepare' | 'manual';

  function statusRefreshFailureText(after: RefreshTrigger): string {
    if (after === 'save') {
      return 'اتصال Runtime ذخیره شد، اما خواندن وضعیت (/status) پس از ذخیره ناموفق بود؛ بنابراین snapshot این مقصد با نسخهٔ تازه تأیید نشده است. تا بازخوانی موفق /status و تأیید نسخه، گزینه‌های وابسته (آماده‌سازی و اعمال Migration) غیرفعال هستند و هیچ نسخهٔ قدیمی ارسال نمی‌شود؛ برای تلاش مجدد فقط خواندن وضعیت، دکمهٔ «تازه‌سازی وضعیت (/status)» را بزنید.';
    }
    if (after === 'prepare') {
      return 'هویت Migration آماده شد، اما خواندن وضعیت (/status) پس از آماده‌سازی ناموفق بود؛ نسخهٔ جدید تأیید نشده و ارسال درخواست با نسخهٔ قبلی (revision قبلی) ممنوع است. آماده‌سازی و اعمال Migration تا بازخوانی موفق /status غیرفعال‌اند؛ دکمهٔ «تازه‌سازی وضعیت (/status)» فقط /status را می‌خواند و درخواست آماده‌سازی یا اعمال را تکرار نمی‌کند.';
    }
    return 'خواندن وضعیت بازیابی (/status) ناموفق بود (پاسخ غیرموفق یا قطع ارتباط)؛ وضعیت فعلی مخزن و نسخهٔ revision تأییدشده نیست. تا بازخوانی موفق /status، گام‌های وابسته به نسخه (آماده‌سازی و اعمال Migration) غیرفعال می‌مانند؛ با دکمهٔ «تازه‌سازی وضعیت (/status)» فقط وضعیت خوانده می‌شود.';
  }

  async function refreshStatus(options: { after?: RefreshTrigger; inputVersion?: number } = {}): Promise<boolean> {
    const after = options.after ?? 'manual';
    const clearDependentState = () => {
      setReviewedSnapshot(null);
      setConfirmPrepare(false);
      setConfirmApply(false);
      setBackupAcknowledged(false);
    };

    try {
      const statusResponse = await fetch(`${BASE_PATH}/status`, {
        method: 'GET',
        credentials: 'same-origin',
        cache: 'no-store',
      });
      if (!statusResponse.ok) {
        setReviewedSnapshot(null);
        setStatusStale(true);
        setStatusNotice({ variant: 'error', text: statusRefreshFailureText(after) });
        return false;
      }

      const data = (await readJsonBody(statusResponse)) as SavedStatus;
      if (typeof data.revision !== 'number' || !Number.isFinite(data.revision) || data.revision < 0) {
        setReviewedSnapshot(null);
        setStatusStale(true);
        setStatusNotice({ variant: 'warning', text: statusRefreshFailureText(after) });
        return false;
      }

      // Sync informative saved flags (thread [10]); NEVER bind data.revision to uncommitted inputs.
      setSavedStatus(data);
      setMigrationSaved(data.hasSavedMigrationConnection === true);
      if (data.hasSavedConnection !== undefined) setRuntimeSaved(data.hasSavedConnection === true);

      if (options.inputVersion !== undefined && inputVersionRef.current !== options.inputVersion) {
        return false;
      }

      if (data.readable === false) {
        committedTargetRef.current = null;
        clearDependentState();
        setStatusStale(true);
        setStatusNotice({
          variant: 'warning',
          text: 'پروندهٔ ذخیرهٔ بازیابی خوانا نیست (readable=false)؛ snapshot قابل اعتمادی وجود ندارد و گام‌های ۳ و ۴ غیرفعال‌اند.',
        });
        return false;
      }

      const committed = committedTargetRef.current;
      if (committed === null) {
        // Only a snapshot bound to THIS wizard's own verified Save/Prepare commit may unlock Prepare/Apply.
        // /status alone carries no target identity (6 non-secret fields only), so its revision is NEVER adopted here.
        setReviewedSnapshot(null);
        setStatusStale(false);
        if (after === 'manual') {
          setStatusNotice({
            variant: 'info',
            text: 'وضعیت از /status خوانده شد، اما این ویزارد هیچ نسخهٔ ذخیره/آماده‌شدهٔ تأییدشده‌ای برای مقصد فعلی ندارد و revision مخزن بدون مرور و ذخیرهٔ این مقصد به آن نسبت داده نمی‌شود. برای فعال شدن گام‌های ۳ و ۴، مقصد را در همین فرم عیب‌یابی و در گام ۲ ذخیره کنید.',
          });
        } else if (after !== 'mount') {
          setStatusNotice(null);
        }
        return false;
      }

      const inputsStillMatchCommitted = server.trim() === committed.server && database.trim() === committed.database;
      if (!inputsStillMatchCommitted) {
        committedTargetRef.current = null;
        clearDependentState();
        setDiagnosis(null);
        setDiagnosedTarget(null);
        setStatusStale(false);
        setStatusNotice({
          variant: 'warning',
          text: 'مقصد (Server/Database) با مقصدی که ذخیره و مرور شده است یکسان نیست؛ snapshot و تأییدهای قبلی باطل شدند. مقصد موردنظر را دوباره عیب‌یابی و ذخیره کنید.',
        });
        return false;
      }

      if (data.revision !== committed.revision || (after === 'save' && data.hasSavedConnection !== true)) {
        // Store moved on (e.g., another wizard wrote a different target B). Invalidate instead of adopting its revision.
        committedTargetRef.current = null;
        clearDependentState();
        setDiagnosis(null);
        setDiagnosedTarget(null);
        setStatusStale(false);
        setStatusNotice({
          variant: 'warning',
          text: `نسخهٔ مخزن بازیابی (${data.revision}) با نسخهٔ ثبت‌شده توسط همین نشست (${committed.revision}) یکسان نیست؛ ممکن است ویزارد یا فرایند دیگری مقصد دیگری را ذخیره کرده باشد. snapshot و تأییدهای قبلی باطل شدند و revision مخزن بدون مرور به این مقصد نسبت داده نمی‌شود. لطفاً مقصد موردنظر را دوباره عیب‌یابی و در گام ۲ ذخیره کنید و تأییدهای جدید را فعال کنید.`,
        });
        return false;
      }

      setReviewedSnapshot({ server: committed.server, database: committed.database, revision: data.revision });
      setStatusStale(false);
      setStatusNotice(null);
      return true;
    } catch {
      setReviewedSnapshot(null);
      setStatusStale(true);
      setStatusNotice({ variant: 'error', text: statusRefreshFailureText(after) });
      return false;
    }
  }

  async function runManualStatusRefresh() {
    setBusy(true);
    try {
      await refreshStatus({ after: 'manual' });
    } finally {
      setBusy(false);
    }
  }

  function clearStaleDiagnosis() {
    inputVersionRef.current += 1;
    committedTargetRef.current = null;
    setDiagnosis(null);
    setDiagnoseFeedback(null);
    setDiagnosedTarget(null);
    setReviewedSnapshot(null);
    setStatusStale(false);
    setStatusNotice(null);
    setConfirmSave(false);
    setConfirmPrepare(false);
    setConfirmApply(false);
    setBackupAcknowledged(false);
    setApplySummary(null);
    setSaveFeedback(null);
    setPrepareFeedback(null);
    setApplyFeedback(null);
  }
  async function postPreLogin(
    path: string,
    payload: unknown,
    options?: { tolerateBodyReadFailure?: boolean },
  ): Promise<{ ok: boolean; status: number; data: Record<string, unknown> }> {
    const response = await fetch(`${BASE_PATH}${path}`, {
      method: 'POST',
      credentials: 'same-origin',
      cache: 'no-store',
      headers: {
        'Content-Type': 'application/json',
        'X-Faranou-Setup-Challenge': challenge.trim(),
        'X-CSRF-TOKEN': requestToken,
      },
      body: JSON.stringify(payload),
    });
    // Mutations (Save, Prepare, Apply) can change the store or run SQL side effects before returning the body;
    // if reading that JSON body rejects, propagate so callers enter uncertain-outcome handling instead of clean !ok (#50).
    // Informative reads such as /diagnose pass tolerateBodyReadFailure and keep tolerant JSON fallback.
    const data = options?.tolerateBodyReadFailure
      ? await readJsonBody(response)
      : ((await response.json()) as Record<string, unknown>);
    return { ok: response.ok, status: response.status, data };
  }

  async function runDiagnose() {
    const startInputVersion = inputVersionRef.current;
    const targetServer = server.trim();
    const targetDatabase = database.trim();
    setBusy(true);
    setDiagnosis(null);
    setDiagnoseFeedback(null);
    setDiagnosedTarget(null);
    setReviewedSnapshot(null);
    try {
      const { ok, data } = await postPreLogin('/diagnose', {
        server: targetServer,
        database: targetDatabase,
        authMode,
        userName: authMode === 'sql' ? userName.trim() : null,
        password: authMode === 'sql' ? password : null,
        runtimeUserName: userName.trim() || null,
      }, { tolerateBodyReadFailure: true });
      if (inputVersionRef.current !== startInputVersion) {
        return;
      }
      if (!ok) {
        setDiagnoseFeedback({
          variant: 'error',
          text: persianUserMessage(data, 'عیب‌یابی از مسیر بازیابی انجام نشد؛ چالش کنسول، Origin و آدرس localhost را بررسی کنید.'),
        });
        return;
      }

      const stagesItems: unknown[] = Array.isArray(data.stages) ? data.stages : [];
      const hasValidStages = stagesItems.length === STAGE_ORDER.length
        && stagesItems.every(item => {
          if (item === null || typeof item !== 'object' || Array.isArray(item)) {
            return false;
          }
          const stage = (item as Record<string, unknown>).stage;
          return typeof stage === 'string' && STAGE_ORDER.some(known => known === stage);
        })
        && STAGE_ORDER.every(known =>
          stagesItems.some(item => (item as Record<string, unknown>).stage === known));
      if (!hasValidStages) {
        // /diagnose tolerates body-read failure (never throws into SQL-mutation uncertainty) but an empty/unreadable or
        // incomplete HTTP 200 body ({}, {stages:[]}, {stages:[null]}, [{stage:''}], unknown ids, [{stage:'network'}] alone
        // or four duplicate 'network' items) must NEVER be recorded as a reviewed diagnosis or set diagnosedTarget:
        // all four STAGE_ORDER names must each be present once in 4 items of non-array objects with a known stage name.
        setDiagnoseFeedback({
          variant: 'error',
          text: 'بدنهٔ پاسخ عیب‌یابی خوانا یا معتبر نبود (فهرست مراحل عیب‌یابی دریافت نشد)؛ هیچ نتیجهٔ عیب‌یابی و هیچ مقصد مرورشده‌ای ثبت نشد و گام‌های ۳ و ۴ بدون عیب‌یابی موفق فعال نمی‌شوند. دوباره دکمهٔ «اجرای عیب‌یابی چهارمرحله‌ای» را بزنید یا سرویس Vendor را بررسی کنید.',
        });
        return;
      }

      const stagesRaw = Array.isArray(data.stages) ? data.stages : [];
      const stages: RecoveryStage[] = [];
      for (const raw of stagesRaw) {
        if (raw !== null && typeof raw === 'object') {
          const item = raw as Record<string, unknown>;
          stages.push({
            stage: typeof item.stage === 'string' ? item.stage : '',
            status: typeof item.status === 'string' ? item.status : 'not_reached',
            code: typeof item.code === 'string' ? item.code : 'schema_state_unavailable',
            message: typeof item.message === 'string' ? item.message : '',
            ddlCapable: typeof item.ddlCapable === 'boolean' ? item.ddlCapable : null,
          });
        }
      }
      const schemaRaw = data.schema;
      let schema: SchemaSummary | null = null;
      if (schemaRaw !== null && typeof schemaRaw === 'object' && !Array.isArray(schemaRaw)) {
        const s = schemaRaw as Record<string, unknown>;
        schema = {
          state: typeof s.state === 'string' ? s.state : 'Unavailable',
          appliedCount: typeof s.appliedCount === 'number' ? s.appliedCount : 0,
          pendingCount: typeof s.pendingCount === 'number' ? s.pendingCount : 0,
          reviewRequiredCount: typeof s.reviewRequiredCount === 'number' ? s.reviewRequiredCount : 0,
        };
      }
      setDiagnosis({ stages, schema });
      setDiagnosedTarget({ server: targetServer, database: targetDatabase });
      await refreshStatus({
        after: 'diagnose',
        inputVersion: startInputVersion,
      });
    } catch {
      setDiagnoseFeedback({
        variant: 'error',
        text: 'ارتباط با سرور بازیابی محلی قطع شد؛ سرویس Vendor روی همین سرور را بررسی کنید.',
      });
    } finally {
      setBusy(false);
    }
  }

  async function saveRuntimeConnection() {
    const saveServer = server.trim();
    const saveDb = database.trim();
    setBusy(true);
    setSaveFeedback(null);
    try {
      const { ok, data } = await postPreLogin('/connection/save', {
        server: saveServer,
        database: saveDb,
        authMode,
        userName: authMode === 'sql' ? userName.trim() : null,
        password: authMode === 'sql' ? password : null,
        confirmSave,
        replaceUnreadableStore,
      });
      if (!ok) {
        setSaveFeedback({
          variant: 'error',
          text: persianUserMessage(data, 'اتصال Runtime ذخیره نشد؛ دسترسی و کم‌اختیار بودن حساب را بررسی کنید.'),
        });
        return;
      }
      const message = typeof data.message === 'string' ? data.message : 'اتصال Runtime ذخیره شد.';
      setSaveFeedback({ variant: 'success', text: message });
      setReplaceUnreadableStore(false);
      committedTargetRef.current = typeof data.revision === 'number' && Number.isFinite(data.revision)
        ? { server: saveServer, database: saveDb, revision: data.revision }
        : null;
      await refreshStatus({ after: 'save' });
    } catch {
      // Server may have committed .dat before the HTTP response was lost: never claim "was not saved".
      committedTargetRef.current = null;
      setReviewedSnapshot(null);
      setConfirmSave(false);
      setConfirmPrepare(false);
      setConfirmApply(false);
      setBackupAcknowledged(false);
      setStatusStale(true);
      setSaveFeedback({
        variant: 'error',
        text: `نتیجهٔ ذخیرهٔ اتصال Runtime مشخص نیست؛ پاسخ سرویس در حین بازگشت گم شد و ممکن است اتصال در مخزن ذخیره شده باشد. در صورت نبودن اتصال صریح VendorDb ممکن است Restart اتصال ذخیره‌شده را بارگذاری کند، اما این را مدرک موفقیت نگیرید و نه فرض بر عدم ذخیره کنید؛ پیش از ادامه باید مقصد ذخیره‌شدهٔ «${saveDb}» (روی سرور «${saveServer}») هم‌تراز شود: دکمهٔ «تازه‌سازی وضعیت (/status)» را بزنید، مقصد فعلی مخزن را بررسی و دوباره مرور و تأیید کنید.`,
      });
    } finally {
      setBusy(false);
    }
  }

  async function prepareMigrationIdentity() {
    if (!hasValidSnapshot || reviewedSnapshot === null) {
      setPrepareFeedback({
        variant: 'error',
        text: 'برای آماده‌سازی هویت Migration ابتدا همان مقصد (Server/Database) را عیب‌یابی و ذخیره کنید و وضعیت بازیابی (/status) را با موفقیت تازه‌سازی کنید تا snapshot و نسخه (revision) معتبر داشته باشید؛ هیچ درخواستی با نسخهٔ قدیمی ارسال نشد.',
      });
      return;
    }
    const targetServer = reviewedSnapshot.server;
    const targetDatabase = reviewedSnapshot.database;
    setBusy(true);
    setPrepareFeedback(null);
    try {
      const { ok, status, data } = await postPreLogin('/migration-identity/prepare', {
        server: targetServer,
        database: targetDatabase,
        setupUserName: setupUserName.trim(),
        setupPassword,
        useWindowsSetupAuth: false,
        migrationUserName: migrationUserName.trim() || null,
        migrationPassword: migrationPassword.length > 0 ? migrationPassword : null,
        confirmPrepareMigrationIdentity: confirmPrepare,
        expectedRevision: reviewedSnapshot.revision,
      });
      if (!ok) {
        setPrepareFeedback({
          variant: 'error',
          text: persianUserMessage(data, 'هویت Migration آماده نشد؛ توضیح فارسی سرور و گام ۲ (ذخیرهٔ اتصال Runtime) را بررسی کنید.'),
        });
        if (status === 409) {
          committedTargetRef.current = null;
          setReviewedSnapshot(null);
          setDiagnosis(null);
          setDiagnosedTarget(null);
          setConfirmPrepare(false);
          setConfirmApply(false);
          setBackupAcknowledged(false);
          setStatusStale(false);
          setStatusNotice({
            variant: 'warning',
            text: 'درخواست ذخیرهٔ اتصال Migration در مخزن به دلیل تغییر نسخه یا مغایرت مقصد (409) رد شد؛ نسخهٔ قبلی و snapshot این مقصد باطل شدند و گزینه‌های وابسته غیرفعال‌اند. برای خواندن وضعیت تازه دکمهٔ «تازه‌سازی وضعیت (/status)» را بزنید و سپس مقصد را دوباره مرور و تأیید کنید. دربارهٔ هرگونه تغییر جزئی یا ساخته‌شدن هویت در SQL پیش از رد ذخیرهٔ مخزن، دقیقاً دستورالعمل پیام سرور (هم‌ترازی / Reconciliation) در این گام را دنبال کنید.',
          });
        }
        return;
      }
      const message = typeof data.message === 'string' ? data.message : 'هویت Migration آماده شد.';
      setPrepareFeedback({ variant: 'success', text: message });
      committedTargetRef.current = typeof data.revision === 'number' && Number.isFinite(data.revision)
        ? { server: targetServer, database: targetDatabase, revision: data.revision }
        : null;
      await refreshStatus({ after: 'prepare' });
    } catch {
      // Cancellation/disconnect after SQL side effects cannot be assumed clean: warn about SQL changes & unsaved password and invalidate snapshot.
      committedTargetRef.current = null;
      setReviewedSnapshot(null);
      setDiagnosis(null);
      setDiagnosedTarget(null);
      setConfirmSave(false);
      setConfirmPrepare(false);
      setConfirmApply(false);
      setBackupAcknowledged(false);
      setStatusStale(true);
      setPrepareFeedback({
        variant: 'error',
        text: `ارتباط در میانهٔ آماده‌سازی قطع شد یا درخواست لغو شد. تغییرهای SQL ممکن است انجام شده باشند ولی گذرواژهٔ تولیدشده یا چرخانده‌شده در مخزن ذخیره نشده باشد. پیش از هر تلاش مجدد از DBA بخواهید وضعیت Login و گذرواژهٔ Migration را روی مقصد مرورشدهٔ اولیه «${targetDatabase}» (سرور «${targetServer}») بررسی و هماهنگ کند؛ بازیابی روی مقصد دیگر آن را اصلاح نمی‌کند. سپس وضعیت (/status) را تازه‌سازی کنید و مقصد را دوباره مرور و تأیید کنید.`,
      });
    } finally {
      // Match step1-password-storage-note contract: DBA password lives in browser memory only for that single
      // execution — clear it when Prepare settles (success, !ok or catch) so retries require re-entry.
      setSetupPassword('');
      setBusy(false);
    }
  }

  async function applyMigrations() {
    if (!hasValidSnapshot || reviewedSnapshot === null) {
      setApplyFeedback({
        variant: 'error',
        text: 'برای اعمال Migration باید snapshot معتبر و تازه‌سازی‌شدهٔ همین مقصد (Server/Database و نسخهٔ revision) در دسترس باشد؛ هیچ درخواستی ارسال نشد.',
      });
      return;
    }
    setBusy(true);
    setApplyFeedback(null);
    setApplySummary(null);
    try {
      const { ok, status, data } = await postPreLogin('/migrations/apply', {
        server: reviewedSnapshot.server,
        database: reviewedSnapshot.database,
        confirmApplyMigrations: confirmApply,
        backupAcknowledged,
        expectedRevision: reviewedSnapshot.revision,
      });
      if (!ok) {
        setApplyFeedback({
          variant: 'error',
          text: persianUserMessage(data, 'اعمال Migration رد شد یا انجام نشد؛ اتصال Runtime و هویت Migration ذخیره‌شده را در گام‌های ۲ و ۳ بررسی کنید.'),
        });
        if (status === 409) {
          committedTargetRef.current = null;
          setReviewedSnapshot(null);
          setDiagnosis(null);
          setDiagnosedTarget(null);
          setConfirmApply(false);
          setBackupAcknowledged(false);
          setStatusStale(false);
          setStatusNotice({
            variant: 'warning',
            text: 'درخواست اعمال Migration به دلیل مغایرت نسخه (revision) یا مقصد با مخزن ذخیره‌شده (409) رد شد و هیچ DDL اجرا نشد؛ درخواست اعمال به‌طور خودکار تکرار نشد. snapshot و تأیید اعمال باطل شدند. برای ادامه وضعیت (/status) را با دکمهٔ «تازه‌سازی وضعیت (/status)» بازخوانی کنید و مقصد را دوباره عیب‌یابی، ذخیره و با تأیید تازه مرور کنید.',
          });
        }
        return;
      }
      const outcome = typeof data.outcome === 'string' ? data.outcome : '';
      const migrations = Array.isArray(data.migrations)
        ? data.migrations.filter((item): item is string => typeof item === 'string')
        : [];
      // Older responses / tests omit restartTargetUnchanged; missing means unchanged (default true on server record).
      const restartTargetUnchanged = data.restartTargetUnchanged !== false;
      const restartTargetServer = typeof data.restartTargetServer === 'string' ? data.restartTargetServer : null;
      const restartTargetDatabase = typeof data.restartTargetDatabase === 'string' ? data.restartTargetDatabase : null;
      setApplySummary({
        outcome,
        errorCode: typeof data.errorCode === 'string' ? data.errorCode : null,
        migrations,
        restartTargetUnchanged,
        restartTargetServer,
        restartTargetDatabase,
      });
      const message = typeof data.message === 'string' ? data.message : 'نتیجهٔ اجرای اعمال Migration دریافت شد.';
      const positive = outcome === 'Applied' || outcome === 'NothingToDo';
      if (!restartTargetUnchanged) {
        // SQL outcome on the old reviewed DB stays truthful, but this is NOT restart readiness for the new store target.
        committedTargetRef.current = null;
        setReviewedSnapshot(null);
        setConfirmApply(false);
        setBackupAcknowledged(false);
        setApplyFeedback({ variant: 'warning', text: message });
      } else {
        setApplyFeedback({ variant: positive ? 'success' : 'warning', text: message });
      }
    } catch {
      setApplyFeedback({ variant: 'error', text: 'فرایند اعمال Migration به علت قطع ارتباط محلی کامل گزارش نشد.' });
    } finally {
      setBusy(false);
    }
  }

  const hasValidSnapshot =
    reviewedSnapshot !== null &&
    !statusStale &&
    diagnosis !== null &&
    diagnosedTarget !== null &&
    reviewedSnapshot.server === server.trim() &&
    reviewedSnapshot.database === database.trim() &&
    diagnosedTarget.server === reviewedSnapshot.server &&
    diagnosedTarget.database === reviewedSnapshot.database &&
    reviewedSnapshot.revision >= 0;

  let stepBody: ReactNode;
  if (step === 1) {
    stepBody = (
      <section dir="rtl" className="space-y-4" aria-label="گام اول عیب‌یابی دیتابیس">
        <h2 className="text-base font-bold text-slate-900">گام ۱ — عیب‌یابی چهارمرحله‌ای اتصال دیتابیس</h2>
        <div className="grid gap-3 sm:grid-cols-2">
          <FormField id="diag-server" label="سرور SQL Server" required>
            <TextInput dir="ltr" value={server} onChange={event => { clearStaleDiagnosis(); setServer(event.target.value); }} disabled={busy} />
          </FormField>
          <FormField id="diag-database" label="نام دیتابیس Vendor" required>
            <TextInput
              dir="ltr"
              value={database}
              onChange={event => { clearStaleDiagnosis(); setDatabase(event.target.value); }}
              placeholder="VendorDatabaseName"
              disabled={busy}
            />
          </FormField>
        </div>
        <FormField id="diag-auth-mode" label="روش احراز هویت برای عیب‌یابی">
          <select
            className="fn-input"
            value={authMode}
            onChange={event => { clearStaleDiagnosis(); setAuthMode(event.target.value === 'integrated' ? 'integrated' : 'sql'); }}
            disabled={busy}
          >
            <option value="sql">احراز هویت SQL Server (نام کاربری و گذرواژه)</option>
            <option value="integrated">احراز هویت یکپارچه ویندوز (Integrated)</option>
          </select>
        </FormField>
        {authMode === 'sql' ? (
          <div className="grid gap-3 sm:grid-cols-2">
            <FormField id="diag-username" label="نام کاربری اتصال" required>
              <TextInput dir="ltr" autoComplete="off" value={userName} onChange={event => { clearStaleDiagnosis(); setUserName(event.target.value); }} disabled={busy} />
            </FormField>
            <FormField id="diag-password" label="گذرواژه اتصال" required>
              <PasswordInput
                autoComplete="off"
                value={password}
                onChange={event => { clearStaleDiagnosis(); setPassword(event.target.value); }}
                toggleLabelShow="نمایش گذرواژه اتصال"
                toggleLabelHide="پنهان کردن گذرواژه اتصال"
                disabled={busy}
              />
            </FormField>
          </div>
        ) : null}

        <Button type="button" className="w-full" onClick={runDiagnose} disabled={busy}>
          {busy ? 'در حال اجرای آزمون‌های SQL…' : 'اجرای عیب‌یابی چهارمرحله‌ای'}
        </Button>

        {diagnoseFeedback ? <InlineAlert variant={diagnoseFeedback.variant}>{diagnoseFeedback.text}</InlineAlert> : null}

        {diagnosis ? (
          <div className="space-y-3" aria-label="نتایج چهار مرحلهٔ عیب‌یابی">
            {STAGE_ORDER.map(stageId => {
              const item = diagnosis.stages.find(entry => entry.stage === stageId);
              if (!item) return null;
              return (
                <div key={stageId} className="rounded-md border border-slate-200 bg-white p-3">
                  <div className="flex flex-wrap items-center justify-between gap-2">
                    <strong className="text-sm text-slate-800">{STAGE_LABELS[stageId]}</strong>
                    <span
                      className={
                        item.status === 'succeeded'
                          ? 'rounded bg-emerald-100 px-2 py-0.5 text-xs font-semibold text-emerald-800'
                          : item.status === 'failed'
                            ? 'rounded bg-red-100 px-2 py-0.5 text-xs font-semibold text-red-800'
                            : 'rounded bg-slate-100 px-2 py-0.5 text-xs font-semibold text-slate-700'
                      }
                    >
                      {stageStatusBadge(item.status)}
                    </span>
                  </div>
                  {item.message ? <p className="mt-1 text-xs leading-6 text-slate-700">{item.message}</p> : null}
                  <div className="mt-1 flex flex-wrap items-center gap-x-4 text-xs text-slate-600">
                    <code dir="ltr" className="font-mono">{item.code}</code>
                    {stageId === 'schema_permissions' && item.ddlCapable !== null && item.ddlCapable !== undefined ? (
                      <span>{item.ddlCapable ? 'توانایی تغییر ساختار (DDL): دارد' : 'توانایی تغییر ساختار (DDL): ندارد (کم‌اختیار)'}</span>
                    ) : null}
                  </div>
                </div>
              );
            })}
            {diagnosis.schema ? (
              <p className="rounded bg-slate-50 p-3 text-xs text-slate-700">
                وضعیت کلی Schema: {schemaStateLabel(diagnosis.schema.state)} — تعداد اعمال‌شده: {diagnosis.schema.appliedCount}،
                در انتظار: {diagnosis.schema.pendingCount}، نیازمند بازبینی: {diagnosis.schema.reviewRequiredCount}.
              </p>
            ) : null}
          </div>
        ) : null}

        <div className="space-y-2 rounded-md bg-slate-50 p-3 text-xs leading-6 text-slate-700">
          <p>
            <strong>تفکیک مجوزها:</strong> حساب Runtime برنامه کم‌اختیار باید با نقش‌های سطح دیتابیس{' '}
            <code dir="ltr">db_datareader</code> و <code dir="ltr">db_datawriter</code> اجرا شود. برای هویت Migration نیز صرفاً
            نقش <code dir="ltr">db_ddladmin</code> برای جدول تاریخچه <code dir="ltr">__EFMigrationsHistory</code> کافی نیست و
            باید کنار آن <code dir="ltr">db_datareader</code> و <code dir="ltr">db_datawriter</code> هم فقط در همین دیتابیس داده
            شوند؛ نقش سطح سرور به هیچ حساب بازیابی داده نمی‌شود و توانایی DDL حساب جدا از دسترسی Runtime گزارش می‌شود.
          </p>
          <p>
            وضعیت <code dir="ltr">ReviewRequired</code> توسط برنامه و تابع <code dir="ltr">ApplyAsync</code> رد می‌شود و هرگز خودکار
            اعمال نمی‌شود؛ اجرای این migrationها نیازمند بازبینی و اقدام دستی مدیر دیتابیس (DBA) است. برای مشاهدهٔ گزارش
            فقط‌گزارش روی سرور از فرمان <code dir="ltr">database-status</code> استفاده کنید و پیش از هر اجرای دستی از
            دیتابیس پشتیبان بگیرید.
          </p>
          <p>
            دیتابیس خالی یا تأییدنشده (<code dir="ltr">Unsafe</code>) هرگز توسط مسیر بازیابی و <code dir="ltr">ApplyAsync</code>{' '}
            مقداردهی اولیه نمی‌شود. ساخت دیتابیس تازه فقط از طریق فرایند رسمی راه‌اندازی یا با بازبینی DBA و فرمان رسمی EF انجام می‌شود:
          </p>
          <p>
            <code dir="ltr">dotnet ef database update --project Vendor/Vendor.Persistence --startup-project Vendor/Vendor.Host --context VendorDbContext</code>
          </p>
          <p>
            هشدار DBA: اسکریپت مربوط به شناسه <code dir="ltr">20261128161909</code> حاوی SQL دستی و غیرتراکنشی در تاریخچهٔ پروژه
            است؛ اجرای اسکریپت‌های دستی خارج از فرایند رسمی EF توسط DBA باید با بررسی کامل گام‌به‌گام و پشتیبان پیش از تغییر انجام شود.
          </p>
          <p data-testid="step1-password-storage-note">
            فقط <strong>گذرواژهٔ موقت DBA</strong> (که در گام ۳ برای آماده‌سازی هویت Migration وارد می‌کنید) موقتاً و فقط برای همان اجرا در حافظهٔ مرورگر و حافظهٔ همین پروسهٔ سرور باقی می‌ماند و هرگز روی دیسک ذخیره نمی‌شود، لاگ نمی‌شود و به مرورگر برگردانده نمی‌شود. برخلاف آن، <strong>اتصال Runtime</strong> (گام ۲) و پس از گام ۳ <strong>اتصال Migration و گذرواژهٔ آن</strong> برای استفادهٔ پروسهٔ سرویس پس از Restart با رمزنگاری ASP.NET Core Data Protection در پروندهٔ باینری <code dir="ltr">connection-settings.dat</code> روی دیسک ذخیره می‌شوند (متن باز روی دیسک نوشته نمی‌شود و هیچ‌یک از این موارد نیز در <code dir="ltr">localStorage</code> یا <code dir="ltr">sessionStorage</code> مرورگر ذخیره نمی‌شوند).
          </p>
        </div>

        <div className="flex justify-end">
          <Button type="button" variant="outline" onClick={() => setStep(2)}>
            گام بعد: ثبت اتصال Runtime
          </Button>
        </div>
      </section>
    );
  } else if (step === 2) {
    stepBody = (
      <section dir="rtl" className="space-y-4" aria-label="گام دوم ذخیره اتصال Runtime">
        <h2 className="text-base font-bold text-slate-900">گام ۲ — ذخیرهٔ امن اتصال Runtime کم‌اختیار</h2>
        <p className="text-xs leading-6 text-slate-700">
          اتصال Runtime با رمزنگاری ASP.NET Core Data Protection در پروندهٔ باینری <code dir="ltr">.dat</code> (نه <code dir="ltr">.json</code>)
          خارج از پوشهٔ <code dir="ltr">wwwroot</code> و با مجوز مالک فقط <code dir="ltr">0600</code> و پوشه <code dir="ltr">0700</code> به شکل اتمیک
          ذخیره می‌شود. حساب Runtime باید فقط نقش‌های کم‌اختیار <code dir="ltr">db_datareader</code> و{' '}
          <code dir="ltr">db_datawriter</code> (سطح دیتابیس) داشته باشد؛ سرور از ذخیرهٔ حساب‌های <code dir="ltr">sysadmin</code>،{' '}
          <code dir="ltr">db_owner</code> یا <code dir="ltr">db_ddladmin</code> به‌عنوان Runtime جلوگیری می‌کند.
        </p>
        <div className="grid gap-3 sm:grid-cols-2">
          <FormField id="save-server" label="سرور SQL اتصال Runtime" required>
            <TextInput dir="ltr" value={server} onChange={event => { clearStaleDiagnosis(); setServer(event.target.value); }} disabled={busy} />
          </FormField>
          <FormField id="save-database" label="دیتابیس اتصال Runtime" required>
            <TextInput dir="ltr" value={database} onChange={event => { clearStaleDiagnosis(); setDatabase(event.target.value); }} disabled={busy} />
          </FormField>
        </div>
        <FormField id="save-auth-mode" label="روش احراز هویت Runtime">
          <select
            className="fn-input"
            value={authMode}
            onChange={event => { clearStaleDiagnosis(); setAuthMode(event.target.value === 'integrated' ? 'integrated' : 'sql'); }}
            disabled={busy}
          >
            <option value="sql">احراز هویت SQL Server</option>
            <option value="integrated">احراز هویت یکپارچه ویندوز</option>
          </select>
        </FormField>
        {authMode === 'sql' ? (
          <div className="grid gap-3 sm:grid-cols-2">
            <FormField id="save-username" label="نام کاربری Runtime" required>
              <TextInput dir="ltr" autoComplete="off" value={userName} onChange={event => { clearStaleDiagnosis(); setUserName(event.target.value); }} disabled={busy} />
            </FormField>
            <FormField id="save-password" label="گذرواژه Runtime" required>
              <PasswordInput
                autoComplete="off"
                value={password}
                onChange={event => { clearStaleDiagnosis(); setPassword(event.target.value); }}
                toggleLabelShow="نمایش گذرواژه Runtime"
                toggleLabelHide="پنهان کردن گذرواژه Runtime"
                disabled={busy}
              />
            </FormField>
          </div>
        ) : null}
        <p className="text-xs leading-6 text-slate-600">
          ثبت رخداد بازیابی در زنجیرهٔ Audit دیتابیس فقط زمانی انجام می‌شود که دیتابیس قابل اتصال باشد؛ در غیر این صورت
          حالت موفقیت‌آمیز، یک رکورد محلی بدون هیچ گذرواژه یا رشتهٔ اتصال در فایل <code dir="ltr">.audit</code> مجاور با مجوز{' '}
          <code dir="ltr">0600</code> ثبت می‌شود.
        </p>
        {savedStatus?.storeUnreadable === true ? (
          <div className="space-y-2 rounded-md bg-amber-50 p-3 text-xs text-amber-950">
            <p className="leading-6">
              پروندهٔ اتصال ذخیره‌شده (.dat) رمزگشایی یا خوانده نشد (<code dir="ltr">readable=false</code> — احتمالاً کلید Data Protection متفاوت یا دادهٔ خراب). این فایل خودکار حذف نمی‌شود. برای جایگزینی آن باید تأیید زیر را فعال کنید: فایل قبلی با یک نام جایگزین در همان پوشه (مجوز <code dir="ltr">0600</code>) قرنطینه نگه‌داشته می‌شود و اتصال Migration قدیمی پاک می‌شود. خطاهای مجوز پوشه یا I/O هرگز با این گزینه نادیده گرفته نمی‌شوند.
            </p>
            <CheckboxField
              id="confirm-replace-unreadable"
              checked={replaceUnreadableStore}
              onCheckedChange={setReplaceUnreadableStore}
              label="تأیید می‌کنم پروندهٔ غیرقابل‌خواندن قرنطینه شده و با این اتصال Runtime تازه جایگزین شود (اتصال Migration قبلی پاک می‌شود)"
            />
          </div>
        ) : null}
        <p className="text-xs leading-6 text-slate-700">
          <strong>تقدم پیکربندی صریح:</strong> اگر <code dir="ltr">ConnectionStrings:VendorDb</code> صریح در تنظیمات سرویس ست شده باشد، ذخیرهٔ این اتصال و Restart به‌تنهایی آن را عوض نمی‌کند؛ باید مقدار صریح را به مقصد درست تغییر دهید یا عمداً آن را خالی/حذف کنید تا مقدار فایل بازیابی بارگذاری شود.
        </p>
        <CheckboxField
          id="confirm-save-runtime"
          checked={confirmSave}
          onCheckedChange={setConfirmSave}
          label="تأیید می‌کنم این اتصال Runtime کم‌اختیار ذخیره و رمزنگاری شود"
          description="ذخیره فقط با تیک تأیید صریح انجام می‌شود."
        />
        <Button type="button" className="w-full" onClick={saveRuntimeConnection} disabled={busy || !confirmSave || (savedStatus?.storeUnreadable === true && !replaceUnreadableStore)}>
          {busy ? 'در حال بررسی و ذخیره…' : 'ذخیرهٔ اتصال Runtime'}
        </Button>
        {saveFeedback ? <InlineAlert variant={saveFeedback.variant}>{saveFeedback.text}</InlineAlert> : null}
        {runtimeSaved ? (
          <p className="text-xs font-semibold text-emerald-800">اتصال Runtime در این نشست بازیابی ثبت شد.</p>
        ) : null}
        <div className="flex flex-wrap items-center justify-between gap-2">
          <Button type="button" variant="ghost" onClick={() => setStep(1)}>
            بازگشت به گام ۱
          </Button>
          <Button type="button" variant="outline" onClick={() => setStep(3)}>
            گام بعد: هویت Migration
          </Button>
        </div>
      </section>
    );
  } else if (step === 3) {
    stepBody = (
      <section dir="rtl" className="space-y-4" aria-label="گام سوم هویت Migration">
        <h2 className="text-base font-bold text-slate-900">گام ۳ — آماده‌سازی هویت جداگانهٔ Migration</h2>
        <p className="text-xs leading-6 text-slate-700">
          هویت Migration فقط روی <strong>همان دیتابیس</strong> اتصال Runtime ذخیره‌شده در گام ۲ و با نام کاربری <strong>متفاوت از
          کاربر Runtime</strong> ساخته یا آماده می‌شود و هرگز خودکار اجرا نمی‌شود (فقط با تأیید صریح شما). نقش‌های داده‌شده دقیقاً
          نقش‌های سطح دیتابیس <code dir="ltr">db_ddladmin</code>، <code dir="ltr">db_datareader</code> و{' '}
          <code dir="ltr">db_datawriter</code> هستند تا علاوه بر تغییر ساختار بتواند <code dir="ltr">__EFMigrationsHistory</code> را
          بخواند و بنویسد. این نقش‌ها سطح سرور ندارند و هویت نمی‌تواند <code dir="ltr">db_owner</code> یا نقش‌های امنیتی سرور داشته باشد.
        </p>
        <p className="text-xs leading-6 text-slate-700">
          برای همین login محدودیت <code dir="ltr">DENY VIEW ANY DATABASE</code> اعمال می‌شود تا فهرست سایر دیتابیس‌ها را نبیند، در
          حالی که می‌تواند مستقیم به دیتابیس هدف متصل شود. برای Login تازه گذرواژهٔ تصادفی قوی توسط برنامه ساخته می‌شود و گذرواژهٔ
          Login موجود بدون اثبات قبلی تغییر نمی‌کند. در صورت خطا فقط Login ساخته‌شده در همین اجرا حذف (Rollback) می‌شود.
        </p>
        <p className="text-xs leading-6 text-slate-700">
          اطلاعات مدیر برای اتصال <strong>موقت</strong> به دیتابیس سیستمی <code dir="ltr">master</code> استفاده می‌شود و هرگز ذخیره،
          لاگ یا به مرورگر برگردانده نمی‌شود. اتصال Runtime در این مرحله هرگز ارتقای مجوز نمی‌گیرد.
        </p>
        <div className="grid gap-3 sm:grid-cols-2">
          <FormField id="prep-server" label="سرور هدف (همان سرور گام ۲)" required>
            <TextInput dir="ltr" value={server} onChange={event => { clearStaleDiagnosis(); setServer(event.target.value); }} disabled={busy} />
          </FormField>
          <FormField id="prep-database" label="دیتابیس هدف (همان دیتابیس گام ۲)" required>
            <TextInput dir="ltr" value={database} onChange={event => { clearStaleDiagnosis(); setDatabase(event.target.value); }} disabled={busy} />
          </FormField>
        </div>
        <div data-testid="sql-setup-auth-required-note" className="rounded-md bg-sky-50 p-3 text-xs leading-6 text-sky-950">
          <p>
            <strong>الزام احراز هویت SQL برای مدیر (DBA):</strong> آماده‌سازی هویت Migration در این پنل فقط با نام کاربری و گذرواژهٔ یک حساب مدیریتی SQL (DBA) انجام می‌شود؛ نام کاربری SQL مدیر و گذرواژهٔ مدیر هر دو الزامی هستند.
          </p>
          <p>
            این پنل از احراز هویت یکپارچهٔ ویندوز (حساب سرویس ویندوز) پشتیبانی نمی‌کند و گزینه‌ای برای آن ارائه نمی‌دهد تا هویت Migration حتماً یک Login نام‌دار مجزا از Runtime باشد. گذرواژهٔ مدیر فقط برای این اتصال موقت به <code dir="ltr">master</code> استفاده می‌شود و هرگز در مخزن بازیابی ذخیره نمی‌شود.
          </p>
        </div>
        <div className="grid gap-3 sm:grid-cols-2">
          <FormField id="prep-setup-user" label="نام کاربری مدیر SQL (DBA — الزامی)" required>
            <TextInput
              dir="ltr"
              autoComplete="off"
              value={setupUserName}
              onChange={event => setSetupUserName(event.target.value)}
              disabled={busy}
            />
          </FormField>
          <FormField id="prep-setup-password" label="گذرواژه مدیر SQL (ذخیره نمی‌شود — الزامی)" required>
            <PasswordInput
              autoComplete="off"
              value={setupPassword}
              onChange={event => setSetupPassword(event.target.value)}
              toggleLabelShow="نمایش گذرواژه مدیر موقت"
              toggleLabelHide="پنهان کردن گذرواژه مدیر موقت"
              disabled={busy}
            />
          </FormField>
        </div>
        <FormField
          id="prep-migration-user"
          label="نام Login برای هویت Migration (اختیاری)"
          hint="خالی بگذارید تا نام Login اختصاصی همین دیتابیس به‌صورت قطعی ساخته شود تا با دیتابیس دیگری روی همین سرور SQL به اشتراک گذاشته نشود؛ باید با نام حساب Runtime متفاوت باشد"
        >
          <TextInput
            dir="ltr"
            autoComplete="off"
            placeholder="خالی = Login اختصاصی این دیتابیس (FaranouVendorMigrator_...)"
            value={migrationUserName}
            onChange={event => setMigrationUserName(event.target.value)}
            disabled={busy}
          />
        </FormField>
        <FormField id="prep-migration-password" label="گذرواژه هویت Migration (اختیاری — خالی یعنی ساخت تصادفی امن)">
          <PasswordInput
            autoComplete="off"
            value={migrationPassword}
            onChange={event => setMigrationPassword(event.target.value)}
            toggleLabelShow="نمایش گذرواژه Migration"
            toggleLabelHide="پنهان کردن گذرواژه Migration"
            disabled={busy}
          />
        </FormField>
        <CheckboxField
          id="confirm-prepare-migration"
          checked={confirmPrepare}
          onCheckedChange={setConfirmPrepare}
          label="تأیید صریح می‌دهم که هویت Migration با مجوزهای محدود روی همین دیتابیس آماده شود"
        />
        <Button type="button" className="w-full" onClick={prepareMigrationIdentity} disabled={busy || !confirmPrepare || !hasValidSnapshot}>
          {busy ? 'در حال آماده‌سازی هویت Migration…' : 'آماده‌سازی هویت Migration'}
        </Button>
        {prepareFeedback ? <InlineAlert variant={prepareFeedback.variant}>{prepareFeedback.text}</InlineAlert> : null}
        {migrationSaved ? (
          <p className="text-xs font-semibold text-emerald-800">اتصال هویت Migration در مخزن رمزنگاری‌شده ثبت شده است.</p>
        ) : null}
        <div className="flex flex-wrap items-center justify-between gap-2">
          <Button type="button" variant="ghost" onClick={() => setStep(2)}>
            بازگشت به گام ۲
          </Button>
          <Button type="button" variant="outline" onClick={() => setStep(4)}>
            گام بعد: اعمال Migration
          </Button>
        </div>
      </section>
    );
  } else {
    stepBody = (
      <section dir="rtl" className="space-y-4" aria-label="گام چهارم اعمال Migration">
        <h2 className="text-base font-bold text-slate-900">گام ۴ — اعمال ایمن Migrationهای مجاز</h2>
        <p className="text-xs leading-6 text-slate-700">
          این مرحله فقط با تأیید صریح و فقط با اجرای رسمی <code dir="ltr">VendorSchemaService.ApplyAsync</code> اعمال می‌شود. ابتدا
          یکی بودن دقیق مقصد بین اتصال Runtime و اتصال Migration (نام سرور، <code dir="ltr">DB_NAME()</code> و شناسه{' '}
          <code dir="ltr">service_broker_guid</code>) اثبات می‌شود و سپس فقط Migrationهایی اعمال می‌شوند که در فهرست مجاز و ایمن
          هستند و دیتابیس در وضعیت <code dir="ltr">UpdateRequired</code> قرار دارد. اتصال DDL هرگز با حساب Runtime انجام نمی‌شود.
        </p>
        <div className="space-y-2 rounded-md bg-amber-50 p-3 text-xs leading-6 text-amber-950">
          <p data-testid="db-status-handoff-note">
            وضعیت <code dir="ltr">ReviewRequired</code> و دیتابیس خالی یا تأییدنشده (<code dir="ltr">Unsafe</code>) هرگز توسط{' '}
            <code dir="ltr">ApplyAsync</code> اعمال نمی‌شوند. برای بازبینی دستی DBA فرمان زیر با گزینهٔ{' '}
            <code dir="ltr">--use-recovery-target</code> را در ترمینال سرور اجرا کنید: این گزینه باعث می‌شود دستور فقط‌گزارش اتصال Runtime مقصد بازیابی را از مخزن رمزنگاری‌شدهٔ بازیابی بخواند و بررسی کند، حتی اگر{' '}
            <code dir="ltr">VendorDb</code> (<code dir="ltr">ConnectionStrings:VendorDb</code>) صریح محیط به مقصد دیگری اشاره کند (اولویت صریح محیط فقط برای این اجرای دستور نادیده گرفته می‌شود و بدون خالی کردن پیکربندی سرویس یا گذاشتن رمز در خط فرمان انجام می‌شود؛ اگر با{' '}
            <code dir="ltr">--expect-server</code> و <code dir="ltr">--expect-database</code> ناهماهنگی داشت، پیش از باز کردن اتصال SQL با کد خروج ۵ می‌ایستد).
            توجه محیط Production: باید پیش از اجرای این فرمان (و پیش از Restart سرویس) متغیر{' '}
            <code dir="ltr">FARANO_VENDOR_DataProtection__KeysDirectory</code> (<code dir="ltr">DataProtection:KeysDirectory</code>) به یک{' '}
            <strong>مسیر کامل و قطعی</strong> (fully qualified و پایدار) روی کلیدهای همان سرویس اشاره کند؛ فقط بارگذار استور در این حالت بدون پرتاب استثنا رد می‌شود، اما خود فرمان <code dir="ltr">database-status</code> و میزبان Production در محیط Production از راه‌اندازی رد می‌شوند.
          </p>
          <p>
            برای نصب اولیهٔ یک دیتابیس خالی فقط از فرایند رسمی Setup یا اجرای رسمی EF توسط DBA استفاده کنید:
          </p>
          <p>
            <code dir="ltr">dotnet ef database update --project Vendor/Vendor.Persistence --startup-project Vendor/Vendor.Host --context VendorDbContext</code>
          </p>
          <p>
            هشدار اسکریپت غیرتراکنشی: migration با شناسه <code dir="ltr">20261128161909</code> شامل دستور SQL اجراشونده خارج از یک
            تراکنش تضمین‌شده است؛ هرگونه اجرای اسکریپت دستی به DBA واگذار می‌شود و باید با پشتیبان‌گیری کامل انجام شود.
          </p>
        </div>
        {savedStatus ? (
          <p className="text-xs text-slate-600" data-testid="saved-status-summary">
            وضعیت ذخیره: اتصال Runtime {savedStatus.hasSavedConnection === true ? 'ذخیره شده' : 'ذخیره نشده است'} — اتصال Migration {savedStatus.hasSavedMigrationConnection === true ? 'ذخیره شده' : 'ذخیره نشده است'}.
          </p>
        ) : null}
        <p className="text-xs leading-6 text-slate-600">
          فرمان فقط‌گزارش برای بررسی مقصد بازیابی ذخیره‌شده (بدون گذاشتن رمز در خط فرمان و با قفل تطبیق سرور/دیتابیس مرورشده):
          <br />
          <code dir="ltr" data-testid="db-status-handoff-command">
            {`dotnet run --project Vendor/Vendor.Host -- database-status --use-recovery-target --expect-server=${formatPosixShellArg(reviewedSnapshot?.server ?? (server.trim() || 'SQL_SERVER'))} --expect-database=${formatPosixShellArg(reviewedSnapshot?.database ?? (database.trim() || 'DB_NAME'))}`}
          </code>
        </p>
        <p className="text-xs leading-6 text-slate-600">
          کنترل سمت سرور <code dir="ltr">SchemaUpdate:Mode</code>: در حالت <code dir="ltr">Off</code> اعمال از این مسیر رد می‌شود؛ در حالت{' '}
          <code dir="ltr">Confirm</code> علاوه بر تأیید صریح تیک گواهی پشتیبان‌گیری هم لازم است.
        </p>
        <CheckboxField
          id="confirm-backup-migrations"
          checked={backupAcknowledged}
          onCheckedChange={setBackupAcknowledged}
          label="گواهی می‌کنم از دیتابیس مقصد پشتیبان‌گیری مناسب تهیه شده است (الزامی در حالت SchemaUpdate:Mode=Confirm)"
        />
        <CheckboxField
          id="confirm-apply-migrations"
          checked={confirmApply}
          onCheckedChange={setConfirmApply}
          label="تأیید می‌کنم فقط Migrationهای ایمن مجاز طبق قواعد VendorSchemaService اعمال شوند"
        />
        <Button type="button" className="w-full" onClick={applyMigrations} disabled={busy || !confirmApply || !hasValidSnapshot}>
          {busy ? 'در حال بررسی مقصد و اعمال Migration…' : 'اعمال Migrationهای مجاز'}
        </Button>
        {applyFeedback ? <InlineAlert variant={applyFeedback.variant}>{applyFeedback.text}</InlineAlert> : null}
        {applySummary && !applySummary.restartTargetUnchanged ? (
          <div
            role="alert"
            data-testid="restart-target-changed-warning"
            className="rounded border border-amber-300 bg-amber-50 p-3 text-sm leading-7 text-amber-950"
          >
            <p className="font-semibold">
              هشدار: مقصد اتصال Runtime ذخیره‌شده برای Restart در میانهٔ اعمال Migration تغییر کرده است؛ این اجرا آمادگی مقصد جدید را برای Restart تأیید نمی‌کند.
            </p>
            <p>
              عملیات SQL فقط برای دیتابیس مرورشدهٔ قبلی اجرا یا بررسی شد و هرگز روی مقصد جدیدی اعمال نشد. مقصد فعلی ذخیره‌شده برای بارگذاری پس از Restart: سرور{' '}
              <code dir="ltr">{applySummary.restartTargetServer ?? 'نامشخص'}</code> و دیتابیس{' '}
              <code dir="ltr">{applySummary.restartTargetDatabase ?? 'نامشخص'}</code>.
              {' '}پیش از Restart سرویس اصلی، این مقصد جدید را در گام‌های ۲ تا ۴ ویزارد دوباره عیب‌یابی، ذخیره، مرور و (در صورت نیاز) روی همان مقصد جدید اعمال Migration کنید. اتصال صریح <code dir="ltr">ConnectionStrings:VendorDb</code> در تنظیمات نیز همچنان اولویت دارد.
            </p>
          </div>
        ) : null}
        {applySummary ? (
          <div className="rounded bg-slate-50 p-3 text-xs text-slate-700">
            نتیجه:{' '}
            {applySummary.outcome === 'Applied'
              ? 'اعمال شد'
              : applySummary.outcome === 'NothingToDo'
                ? 'دیتابیس از قبل به‌روز بود (اعمالی لازم نبود)'
                : applySummary.outcome === 'Refused'
                  ? 'رد شد (بازبینی یا اجرای دستی لازم است)'
                  : 'ناموفق'}
            {!applySummary.restartTargetUnchanged ? (
              <p className="mt-1 font-semibold text-amber-900">این نتیجه فقط برای مقصد مرورشدهٔ قبلی صادق است و به معنای آمادگی مقصد فعلی برای Restart نیست.</p>
            ) : null}
            {applySummary.errorCode ? (
              <span>
                {' '} — کد: <code dir="ltr" className="font-mono">{applySummary.errorCode}</code>
              </span>
            ) : null}
            {applySummary.migrations.length > 0 ? <p className="mt-1">تعداد Migration اعمال‌شده: {applySummary.migrations.length}</p> : null}
          </div>
        ) : null}
        <div className="flex flex-wrap items-center justify-between gap-2">
          <Button type="button" variant="ghost" onClick={() => setStep(3)}>
            بازگشت به گام ۳
          </Button>
          <Button type="button" onClick={onClose}>
            بستن ویزارد و بازگشت به ورود
          </Button>
        </div>
      </section>
    );
  }

  return (
    <VendorAuthShell
      eyebrow="بازیابی محلی اتصال دیتابیس Vendor"
      title="بازیابی اتصال دیتابیس"
      subtitle="مسیر بازیابی پیش از ورود فقط برای اپراتور روی همان سرور و با کد امنیتی چاپ‌شده در کنسول سرویس در دسترس است."
      wideForm
      footerNote={
        <div className="space-y-3 text-center text-xs text-slate-600">
          <p>
            برای عملکرد کوکی ضدجعل با پیشوند <code dir="ltr">__Host-</code> و ویژگی <code dir="ltr">Secure</code> بهتر است ویزارد را
            در مرورگر خود سرور با آدرس <code dir="ltr">https://localhost</code> باز کنید.
          </p>
          <Button type="button" variant="ghost" onClick={onClose}>
            بازگشت به صفحهٔ ورود
          </Button>
        </div>
      }
    >
      <div dir="rtl" className="space-y-5">
        {loadNotice ? <InlineAlert variant={loadNotice.variant}>{loadNotice.text}</InlineAlert> : null}
        <FormField
          id="recovery-challenge"
          label="چالش بازیابی چاپ‌شده در کنسول سرور"
          hint="کد امنیتی که هنگام راه‌اندازی سرویس یک‌بار در کنسول همین فرایند چاپ شده است."
          required
        >
          <PasswordInput
            autoComplete="off"
            dir="ltr"
            value={challenge}
            onChange={event => setChallenge(event.target.value)}
            toggleLabelShow="نمایش چالش کنسول"
            toggleLabelHide="پنهان کردن چالش کنسول"
          />
        </FormField>

        <div className="space-y-2 rounded-md bg-slate-50 p-3" data-testid="recovery-snapshot-panel">
          <p className="text-xs leading-6 text-slate-700" data-testid="reviewed-snapshot-state" data-valid={hasValidSnapshot ? 'true' : 'false'}>
            {hasValidSnapshot && reviewedSnapshot
              ? `اسنپ‌شات مرورشده و تأییدشده فعال است: مقصد ${reviewedSnapshot.server} / ${reviewedSnapshot.database} با نسخهٔ ${reviewedSnapshot.revision}.`
              : 'اسنپ‌شات معتبر برای این مقصد فعال نیست؛ تا عیب‌یابی و تازه‌سازی موفق وضعیت، گام‌های ۳ و ۴ اجرا نمی‌شوند.'}
          </p>
          {statusNotice ? (
            <div data-testid="status-refresh-alert">
              <InlineAlert variant={statusNotice.variant}>{statusNotice.text}</InlineAlert>
            </div>
          ) : null}
          <Button type="button" variant="outline" onClick={runManualStatusRefresh} disabled={busy} data-testid="refresh-status-button">
            تازه‌سازی وضعیت (/status)
          </Button>
        </div>

        <WizardStepper steps={STEPS} currentStep={step} />
        {stepBody}
      </div>
    </VendorAuthShell>
  );
}
