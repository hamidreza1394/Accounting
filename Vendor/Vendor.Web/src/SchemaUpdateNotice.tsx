import { useCallback, useEffect, useState } from 'react';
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
  state: 'UpToDate' | 'UpdateRequired' | 'Unsafe' | 'Unavailable';
  pending: string[];
  canApply: boolean;
  failureCode: string | null;
  lastApply: { atUtc: string; trigger: string; migrations: string[] } | null;
};

const DISMISS_KEY = 'vendor.schema.lastApply.dismissed';

const APPLY_ERROR_MESSAGES: Record<string, string> = {
  ddl_permission_denied:
    'کاربر اتصال دیتابیس اجازهٔ تغییر ساختار ندارد. اتصال مخصوص Migration را تنظیم کنید یا دستور EF را دستی اجرا کنید.',
  migration_failed: 'به‌روزرسانی دیتابیس ناموفق بود. جزئیات در لاگ سرور ثبت شده است.',
  database_not_proven_vendor:
    'این دیتابیس به‌عنوان دیتابیس Vendor تأیید نشد؛ به‌روزرسانی انجام نشد.',
  schema_state_unavailable: 'وضعیت دیتابیس خوانده نشد؛ اتصال را بررسی کنید.',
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
 * happened (or why it could not).
 */
export function SchemaUpdateNotice({ onApplied }: Props) {
  const [status, setStatus] = useState<SchemaStatusDto | null>(null);
  const [dialogOpen, setDialogOpen] = useState(false);
  const [backupConfirmed, setBackupConfirmed] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [done, setDone] = useState(false);
  const [dismissed, setDismissed] = useState<string | null>(() => readDismissed());

  const load = useCallback(async (signal?: AbortSignal) => {
    try {
      const response = await fetch('/api/system/schema', signal ? { ...GET_INIT, signal } : GET_INIT);
      if (!response.ok) return;
      const body = (await response.json()) as Partial<SchemaStatusDto> | null;
      // Accept only a well-formed status; anything else (older host, proxy page) keeps the notice hidden.
      if (!body || typeof body.state !== 'string' || !Array.isArray(body.pending)) return;
      setStatus({
        mode: body.mode ?? 'Off',
        state: body.state,
        pending: body.pending,
        canApply: body.canApply === true,
        failureCode: body.failureCode ?? null,
        lastApply: body.lastApply ?? null,
      });
    } catch {
      // The notice is advisory; an unreachable status endpoint must never break the panel.
    }
  }, []);

  useEffect(() => {
    const controller = new AbortController();
    void load(controller.signal);
    return () => controller.abort();
  }, [load]);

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
      setDialogOpen(false);
      setDone(true);
      await load();
      onApplied?.();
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
  const behind = status.state === 'UpdateRequired' || status.state === 'Unsafe';
  const failureMessage = status.failureCode ? FAILURE_MESSAGES[status.failureCode] : undefined;

  if (!behind && !showLastApply && !done) return null;

  return (
    <div className="mb-4 grid gap-3" dir="rtl">
      {done ? (
        <InlineAlert variant="success" title="دیتابیس به‌روزرسانی شد">
          تغییرات ساختاری اعمال شد. داده‌های موجود حذف یا تغییر نکرده‌اند.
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
          {toPersianDigits(String(lastApply.migrations.length))} تغییر ساختاری هنگام راه‌اندازی برنامه اعمال شد.
          جزئیات در لاگ سرور و رویدادهای Audit ثبت شده است.
        </InlineAlert>
      ) : null}

      {behind && !done ? (
        <InlineAlert
          variant={status.state === 'Unsafe' || failureMessage ? 'error' : 'warning'}
          title={
            status.state === 'Unsafe'
              ? 'دیتابیس قابل به‌روزرسانی خودکار نیست'
              : 'دیتابیس نیاز به به‌روزرسانی دارد'
          }
          action={
            status.canApply ? (
              <Button size="sm" onClick={() => setDialogOpen(true)}>
                به‌روزرسانی دیتابیس
              </Button>
            ) : undefined
          }
        >
          {status.state === 'Unsafe'
            ? 'این دیتابیس به‌عنوان دیتابیس Vendor تأیید نشده است؛ هیچ تغییری خودکار اعمال نمی‌شود. با مدیر سامانه تماس بگیرید.'
            : (failureMessage ??
              'ساختار دیتابیس با نسخهٔ برنامه هم‌خوان نیست؛ تا پایان به‌روزرسانی، بخش‌های داده در دسترس نیستند.')}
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
            با این حال پیش از اجرا از دیتابیس نسخهٔ پشتیبان بگیرید.
          </p>
          <ul className="list-disc pr-5 text-xs text-slate-600" dir="ltr">
            {status.pending.map(id => (
              <li key={id}>{id}</li>
            ))}
          </ul>
          <label className="flex items-center gap-2">
            <input
              type="checkbox"
              checked={backupConfirmed}
              onChange={event => setBackupConfirmed(event.target.checked)}
              disabled={busy}
            />
            <span>از دیتابیس نسخهٔ پشتیبان گرفته‌ام.</span>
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
