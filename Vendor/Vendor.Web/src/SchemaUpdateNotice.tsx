import { useCallback, useEffect, useRef, useState } from 'react';
import { Button } from '@/components/ui/button';
import { InlineAlert, ModalDialog } from '@/components/ui/form-primitives';
import {
  GET_INIT,
  errorCodeOf,
  fetchAntiforgeryToken,
  readErrorBody,
} from '@/lib/vendorApi';
import { toPersianDigits } from '@/lib/persian';

/** Shape of GET /api/system/schema (D-129). The server never sends connection data or exception text. */
export type SchemaStatusDto = {
  mode: 'Off' | 'Confirm' | 'Auto';
  state: 'UpToDate' | 'UpdateRequired' | 'Unsafe' | 'ReviewRequired' | 'Unavailable';
  /** Migration ids; only filled for users with vendor.administrators.manage, otherwise `[]`. */
  pending: string[];
  /** Always correct, independent of permission; never derive the count from `pending.length`. */
  pendingCount: number;
  canApply: boolean;
  failureCode: string | null;
  lastApply: { atUtc: string; trigger: string; migrations: string[]; migrationCount: number } | null;
};

/** Polling while an automatic startup migration is running: every 3 s, at most 20 attempts (about one minute). */
const POLL_INTERVAL_MS = 3000;
const POLL_MAX_ATTEMPTS = 20;
/** Minimum gap between refreshes triggered by returning to the tab/section. */
const FOCUS_REFRESH_THROTTLE_MS = 2000;

const DISMISS_KEY = 'vendor.schema.lastApply.dismissed';

const APPLY_ERROR_MESSAGES: Record<string, string> = {
  ddl_permission_denied:
    'کاربر اتصال دیتابیس اجازهٔ تغییر ساختار ندارد. اتصال مخصوص Migration را تنظیم کنید یا دستور EF را دستی اجرا کنید.',
  migration_failed: 'به‌روزرسانی دیتابیس ناموفق بود. جزئیات در لاگ سرور ثبت شده است.',
  database_not_proven_vendor:
    'این دیتابیس به‌عنوان دیتابیس Vendor تأیید نشد؛ به‌روزرسانی انجام نشد.',
  schema_state_unavailable: 'وضعیت دیتابیس خوانده نشد؛ اتصال را بررسی کنید.',
  migration_target_mismatch:
    'اتصال Migration به دیتابیسی غیر از دیتابیس Vendor برنامه اشاره می‌کند؛ هیچ تغییری اعمال نشد. تنظیم VendorMigrationDb را اصلاح کنید.',
  migration_target_unproven:
    'هویت دیتابیس مقصد Migration قابل اثبات نبود؛ برای ایمنی هیچ تغییری اعمال نشد.',
  migration_target_unavailable:
    'اتصال Migration باز نشد؛ هیچ تغییری اعمال نشد. تنظیم VendorMigrationDb و دسترسی شبکه را بررسی کنید.',
  destructive_migration_requires_review:
    'تغییر در انتظار ممکن است داده را حذف یا بازنویسی کند و از پنل اعمال نمی‌شود؛ مدیر پایگاه داده باید آن را دستی بررسی و اجرا کند.',
  migration_verification_failed:
    'پس از اجرا هنوز Migration در انتظار باقی مانده است؛ دیتابیس را بررسی کنید و لاگ سرور را ببینید.',
  migration_target_rejected:
    'ورود یا دسترسی اتصال Migration رد شد (کاربر، رمز یا دیتابیس نادرست)؛ هیچ تغییری اعمال نشد. تنظیم VendorMigrationDb را اصلاح کنید.',
  migration_runtime_not_updated:
    'Migration اجرا شد ولی دیتابیسی که برنامه می‌خواند هنوز به‌روز نیست؛ احتمالاً اتصال Migration به دیتابیس دیگری اشاره می‌کند. فوراً تنظیم VendorMigrationDb و دیتابیس‌ها را بررسی کنید.',
  schema_update_not_allowed: 'به‌روزرسانی از داخل پنل در این محیط مجاز نیست.',
  confirmation_required: 'تأیید و گواهی تهیهٔ نسخهٔ پشتیبان لازم است.',
  invalid_antiforgery_token: 'توکن امنیتی نامعتبر است؛ صفحه را تازه کنید.',
};

const FAILURE_MESSAGES: Record<string, string> = {
  ddl_permission_denied:
    'به‌روزرسانی خودکار دیتابیس انجام نشد، چون کاربر اتصال اجازهٔ تغییر ساختار ندارد.',
  migration_failed: 'به‌روزرسانی خودکار دیتابیس ناموفق بود؛ لاگ سرور را بررسی کنید.',
  database_not_proven_vendor:
    'دیتابیس به‌عنوان دیتابیس Vendor تأیید نشد؛ به‌روزرسانی خودکار انجام نمی‌شود.',
  schema_state_unavailable: 'وضعیت دیتابیس خوانده نشد؛ اتصال را بررسی کنید.',
  migration_target_mismatch:
    'اتصال Migration به دیتابیسی غیر از دیتابیس Vendor برنامه اشاره می‌کند؛ هیچ تغییری اعمال نشد.',
  migration_target_unproven:
    'هویت دیتابیس مقصد Migration قابل اثبات نبود؛ هیچ تغییری اعمال نشد.',
  migration_target_unavailable: 'اتصال Migration باز نشد؛ هیچ تغییری اعمال نشد.',
  destructive_migration_requires_review:
    'تغییر در انتظار ممکن است داده را حذف یا بازنویسی کند؛ فقط به‌صورت دستی و با بررسی مدیر پایگاه داده اعمال می‌شود.',
  migration_verification_failed:
    'پس از اجرای خودکار هنوز Migration در انتظار باقی مانده است؛ دیتابیس و لاگ سرور را بررسی کنید.',
  migration_target_rejected:
    'ورود یا دسترسی اتصال Migration رد شد؛ هیچ تغییری اعمال نشد. تنظیم VendorMigrationDb را اصلاح کنید.',
  migration_runtime_not_updated:
    'Migration اجرا شد ولی دیتابیسی که برنامه می‌خواند هنوز به‌روز نیست؛ تنظیم VendorMigrationDb را فوراً بررسی کنید.',
};

function readDismissed(): string | null {
  try {
    return window.sessionStorage.getItem(DISMISS_KEY);
  } catch {
    // Storage can be unavailable (privacy mode); the notice then simply reappears on reload.
    return null;
  }
}

function writeDismissed(value: string) {
  try {
    window.sessionStorage.setItem(DISMISS_KEY, value);
  } catch {
    // Light per-viewer convenience only.
  }
}

type Props = {
  /** Called after a confirmed update succeeded so the host page can reload its data. */
  onApplied?: () => void;
};

/**
 * Explains a database that is behind the application and, in Development, asks the authorised administrator to
 * confirm the update. In Production the server updates on its own; this component then only reports that it
 * happened (or why it could not). The status is never kept across mounts: a fresh mount always fetches again.
 */
export function SchemaUpdateNotice({ onApplied }: Props) {
  const [status, setStatus] = useState<SchemaStatusDto | null>(null);
  const [dialogOpen, setDialogOpen] = useState(false);
  const [backupConfirmed, setBackupConfirmed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [done, setDone] = useState(false);
  const [auditMissing, setAuditMissing] = useState(false);
  const [pollExhausted, setPollExhausted] = useState(false);
  const [dismissed, setDismissed] = useState<string | null>(() => readDismissed());
  const lifeRef = useRef<AbortController | null>(null);
  const inFlightRef = useRef(false);
  const lastFetchAtRef = useRef(0);

  /** One request at a time; the result is dropped (no setState) once the component is unmounted. */
  const refresh = useCallback(async () => {
    const life = lifeRef.current;
    if (!life || life.signal.aborted || inFlightRef.current) return;
    inFlightRef.current = true;
    lastFetchAtRef.current = Date.now();
    try {
      const response = await fetch('/api/system/schema', { ...GET_INIT, signal: life.signal });
      if (!response.ok || life.signal.aborted) return;
      const body = (await response.json()) as Partial<SchemaStatusDto> | null;
      if (life.signal.aborted) return;
      // Accept only a well-formed status; anything else (older host, proxy page) keeps the notice hidden.
      if (!body || typeof body.state !== 'string' || !Array.isArray(body.pending)) return;
      const lastApply = body.lastApply
        ? {
            ...body.lastApply,
            migrations: Array.isArray(body.lastApply.migrations) ? body.lastApply.migrations : [],
            migrationCount: typeof body.lastApply.migrationCount === 'number'
              ? body.lastApply.migrationCount
              : (Array.isArray(body.lastApply.migrations) ? body.lastApply.migrations.length : 0),
          }
        : null;
      setStatus({
        mode: body.mode ?? 'Off',
        state: body.state,
        pending: body.pending,
        pendingCount: typeof body.pendingCount === 'number' ? body.pendingCount : body.pending.length,
        canApply: body.canApply === true,
        failureCode: body.failureCode ?? null,
        lastApply,
      });
    } catch {
      // The notice is advisory; an unreachable status endpoint (or an abort on unmount) must never break the panel.
    } finally {
      if (lifeRef.current === life) inFlightRef.current = false;
    }
  }, []);

  useEffect(() => {
    const life = new AbortController();
    lifeRef.current = life;
    void refresh();
    return () => {
      life.abort();
      inFlightRef.current = false;
    };
  }, [refresh]);

  // Returning to this view (tab visible / window focused) must not leave stale "update required" text.
  useEffect(() => {
    function onReturn() {
      if (document.visibilityState === 'hidden') return;
      if (Date.now() - lastFetchAtRef.current < FOCUS_REFRESH_THROTTLE_MS) return;
      void refresh();
    }
    window.addEventListener('focus', onReturn);
    document.addEventListener('visibilitychange', onReturn);
    return () => {
      window.removeEventListener('focus', onReturn);
      document.removeEventListener('visibilitychange', onReturn);
    };
  }, [refresh]);

  // Bounded polling while the server runs the automatic startup migration.
  const mode = status?.mode;
  const state = status?.state;
  const failureCode = status?.failureCode ?? null;
  useEffect(() => {
    setPollExhausted(false);
    // A recorded failure will not fix itself while polling: stop and let the failure message stand.
    if (mode !== 'Auto' || state !== 'UpdateRequired' || failureCode !== null) return undefined;
    let cancelled = false;
    let attempts = 0;
    let timer: ReturnType<typeof setTimeout> | undefined;
    const tick = async () => {
      if (cancelled) return;
      attempts += 1;
      await refresh();
      if (cancelled) return;
      if (attempts < POLL_MAX_ATTEMPTS) timer = setTimeout(() => void tick(), POLL_INTERVAL_MS);
      else setPollExhausted(true);
    };
    timer = setTimeout(() => void tick(), POLL_INTERVAL_MS);
    return () => {
      cancelled = true;
      if (timer !== undefined) clearTimeout(timer);
    };
  }, [mode, state, failureCode, refresh]);

  const closeDialog = useCallback(() => {
    if (busy) return;
    setDialogOpen(false);
    setBackupConfirmed(false);
    setError('');
  }, [busy]);

  async function apply() {
    if (busy || !backupConfirmed) return;
    setBusy(true);
    setError('');
    try {
      const token = await fetchAntiforgeryToken();
      const response = await fetch('/api/system/schema/apply', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
        body: JSON.stringify({ confirmed: true, backupAcknowledged: true }),
      });
      if (!response.ok) {
        const code = errorCodeOf(await readErrorBody(response));
        setError(APPLY_ERROR_MESSAGES[code] ?? 'به‌روزرسانی دیتابیس انجام نشد.');
        return;
      }
      let recorded = true;
      try {
        const result = (await response.json()) as { auditRecorded?: unknown } | null;
        recorded = result?.auditRecorded !== false;
      } catch {
        // An unreadable success body is treated as the normal case; the database state is re-read below.
      }
      setDialogOpen(false);
      setDone(true);
      setAuditMissing(!recorded);
      await refresh();
      // With a missing audit record the warning must stay readable, so the host is not reloaded on its own.
      if (recorded) onApplied?.();
    } catch {
      setError('ارتباط با سرور برقرار نشد؛ دوباره تلاش کنید.');
    } finally {
      setBusy(false);
    }
  }

  if (!status) return null;

  const lastApply = status.lastApply;
  const showLastApply =
    lastApply !== null &&
    lastApply.trigger === 'startup-auto' &&
    dismissed !== lastApply.atUtc &&
    status.state === 'UpToDate';
  const behind =
    status.state === 'UpdateRequired' || status.state === 'Unsafe' || status.state === 'ReviewRequired';
  const failureMessage = status.failureCode ? FAILURE_MESSAGES[status.failureCode] : undefined;
  const guardOff = status.mode === 'Off';

  if (!behind && !showLastApply && !done) return null;

  const pendingCountText = toPersianDigits(String(status.pendingCount));
  let behindTitle = 'دیتابیس نیاز به به‌روزرسانی دارد';
  let behindText: string;
  if (status.state === 'ReviewRequired') {
    behindTitle = 'تغییرات دیتابیس نیازمند بازبینی دستی است';
    behindText =
      'تغییرات در انتظار شامل عملیاتی است که ممکن است داده را حذف یا دگرگون کند. این تغییرات هرگز به‌صورت خودکار یا از داخل پنل اعمال نمی‌شوند؛ ' +
      'یک مدیر دیتابیس (DBA) باید آن‌ها را بازبینی و دستی اعمال کند.';
  } else if (guardOff) {
    behindTitle = 'دیتابیس با نسخهٔ برنامه هم‌خوان یا تأییدشده نیست';
    behindText =
      'ساختار دیتابیس عقب‌تر از برنامه است یا تأیید نشده است. محافظت خودکار خاموش است و تا زمانی که مدیر دیتابیس را دستی به‌روزرسانی نکند، ممکن است برخی عملیات با خطا روبه‌رو شوند.';
  } else if (status.state === 'Unsafe') {
    behindTitle = 'دیتابیس قابل به‌روزرسانی خودکار نیست';
    behindText =
      'این دیتابیس به‌عنوان دیتابیس Vendor تأیید نشده است؛ هیچ تغییری خودکار اعمال نمی‌شود. با مدیر سامانه تماس بگیرید.';
  } else {
    behindText =
      failureMessage ??
      'ساختار دیتابیس با نسخهٔ برنامه هم‌خوان نیست؛ تا پایان به‌روزرسانی، بخش‌های داده در دسترس نیستند.';
  }
  const showCount = status.state === 'UpdateRequired' && status.pendingCount > 0;

  return (
    <div className="mb-4 grid gap-3" dir="rtl">
      {done && !auditMissing ? (
        <InlineAlert variant="success" title="دیتابیس به‌روزرسانی شد">
          تغییرات ساختاری اعمال شد. داده‌های موجود حذف یا تغییر نکرده‌اند.
        </InlineAlert>
      ) : null}

      {done && auditMissing ? (
        <InlineAlert
          variant="warning"
          title="دیتابیس به‌روزرسانی شد، اما رویداد Audit ثبت نشد"
          action={
            <Button
              size="sm"
              onClick={() => {
                if (onApplied) onApplied();
                else window.location.reload();
              }}
            >
              تازه‌سازی صفحه
            </Button>
          }
        >
          ساختار دیتابیس با موفقیت به‌روزرسانی شد، ولی ثبت رویداد Audit این عملیات انجام نشد. لطفاً مدیر سامانه را مطلع کنید و لاگ سرور را بررسی کنید.
          پس از خواندن این پیام، با دکمهٔ «تازه‌سازی صفحه» داده‌ها را دوباره بارگذاری کنید.
        </InlineAlert>
      ) : null}

      {showLastApply && lastApply ? (
        <InlineAlert
          variant="info"
          title="دیتابیس به‌صورت خودکار به‌روزرسانی شد"
          action={
            <Button
              variant="outline"
              size="sm"
              onClick={() => {
                writeDismissed(lastApply.atUtc);
                setDismissed(lastApply.atUtc);
              }}
            >
              متوجه شدم
            </Button>
          }
        >
          {toPersianDigits(String(lastApply.migrationCount))} تغییر ساختاری هنگام راه‌اندازی برنامه اعمال شد.
          جزئیات در لاگ سرور و رویدادهای Audit ثبت شده است.
        </InlineAlert>
      ) : null}

      {behind && !done ? (
        <InlineAlert
          variant={status.state === 'UpdateRequired' && !failureMessage ? 'warning' : 'error'}
          title={behindTitle}
          action={
            status.canApply && status.state === 'UpdateRequired' ? (
              <Button size="sm" onClick={() => setDialogOpen(true)}>
                به‌روزرسانی دیتابیس
              </Button>
            ) : pollExhausted && status.state === 'UpdateRequired' ? (
              <Button size="sm" variant="outline" onClick={() => void refresh()}>
                بررسی مجدد
              </Button>
            ) : undefined
          }
        >
          {behindText}
          {pollExhausted && status.state === 'UpdateRequired' && !failureMessage
            ? ' بررسی خودکار وضعیت پایان یافت؛ اگر به‌روزرسانی هنوز در حال اجراست، چند لحظه بعد دکمهٔ «بررسی مجدد» را بزنید.'
            : ''}
          {showCount ? ` تعداد تغییرات در انتظار: ${pendingCountText}.` : ''}
          {status.state === 'UpdateRequired' && !status.canApply && status.mode === 'Confirm'
            ? ' برای اعمال، مدیری که مجوز مدیریت مدیران را دارد باید وارد شود.'
            : ''}
        </InlineAlert>
      ) : null}

      <ModalDialog
        open={dialogOpen}
        onClose={closeDialog}
        title="به‌روزرسانی دیتابیس Vendor"
        description="ساختار دیتابیس با نسخهٔ برنامه هم‌خوان نیست. آیا می‌خواهید تغییرات اعمال شود؟"
      >
        <div className="grid gap-3 text-sm leading-7 text-slate-700">
          <p>
            این به‌روزرسانی فیلد و جدول جدید اضافه می‌کند و داده‌های موجود را حذف یا تغییر نمی‌دهد.
            با این حال پیش از اجرا از دیتابیس نسخهٔ پشتیبان بگیرید. تعداد تغییرات در انتظار: {pendingCountText}.
          </p>
          {status.pending.length > 0 ? (
            <ul className="list-disc pr-5 text-xs text-slate-600" dir="ltr">
              {status.pending.map(id => (
                <li key={id}>{id}</li>
              ))}
            </ul>
          ) : null}
          <label className="flex items-center gap-2">
            <input
              type="checkbox"
              checked={backupConfirmed}
              onChange={event => setBackupConfirmed(event.target.checked)}
              disabled={busy}
            />
            <span>
              تأیید می‌کنم که خودم از دیتابیس نسخهٔ پشتیبان تهیه کرده‌ام؛ سامانه وجود نسخهٔ پشتیبان را بررسی نمی‌کند.
            </span>
          </label>
          {error ? <InlineAlert variant="error">{error}</InlineAlert> : null}
          <div className="flex gap-2">
            <Button onClick={() => void apply()} disabled={busy || !backupConfirmed}>
              {busy ? 'در حال به‌روزرسانی…' : 'بله، به‌روزرسانی شود'}
            </Button>
            <Button variant="outline" onClick={closeDialog} disabled={busy}>
              انصراف
            </Button>
          </div>
        </div>
      </ModalDialog>
    </div>
  );
}
