import { useEffect, useState } from 'react';
import { LoaderCircle, ShieldCheck } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { InlineAlert, ModalDialog } from '@/components/ui/form-primitives';
import {
  VendorApiError,
  commonStatusMessage,
  errorCodeOf,
  fetchAntiforgeryToken,
  readErrorBody,
  userMessageOf,
} from '@/lib/vendorApi';

export type CustomerStatusTarget = {
  id: string;
  displayName: string;
  customerNumber: string;
  status: string;
  rowVersion: string;
};

type Props = {
  customer: CustomerStatusTarget | null;
  onClose: () => void;
  onCompleted: (notice: string) => void;
};

const STATUS_LABELS: Record<string, string> = {
  Active: 'فعال',
  Suspended: 'تعلیق‌شده',
};

function statusChangeMessage(status: number, code: string): string {
  if (status === 409 && code === 'stale_row_version') {
    return 'اطلاعات مشتری هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.';
  }
  if (status === 409 && code === 'approval_already_pending') {
    return 'پیش‌تر برای این مشتری درخواست تغییر وضعیت در انتظار تصمیم ثبت شده است؛ ابتدا آن را در صفحهٔ «درخواست‌های تأیید» تعیین تکلیف کنید.';
  }
  if (status === 409 && code === 'invalid_status_transition') {
    return 'این تغییر وضعیت مجاز نیست؛ فقط جابه‌جایی میان فعال و تعلیق‌شده پشتیبانی می‌شود.';
  }
  if (status === 403) {
    return 'حساب شما مجوز ثبت یا تصمیم‌گیری این تغییر وضعیت را ندارد.';
  }
  return commonStatusMessage(status) ?? 'ثبت تغییر وضعیت مشتری ناموفق بود.';
}

/**
 * Suspend / reactivate a customer with **one** authorized operator.
 *
 * Backend contract (verified against `VendorApprovalEndpoints`):
 *  - `POST /api/vendor/approvals/status-change` creates the audit-recorded request (D-109).
 *  - `POST /api/vendor/approvals/{id}/decision` may be decided by the same operator who requested
 *    it; a second human is only required for workflows the API keeps separate.
 *
 * So the dialog performs request + decision in one flow and reports the real server outcome. If the
 * decision cannot be taken (e.g. the permission was revoked between the two calls), the honest
 * result is "queued for a reviewer", never a simulated success.
 */
export function CustomerStatusDialog({ customer, onClose, onCompleted }: Props) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  useEffect(() => {
    setReason('');
    setBusy(false);
    setError('');
  }, [customer?.id, customer?.status]);

  if (!customer) return null;

  const suspending = customer.status !== 'Suspended';
  const targetStatus = suspending ? 'Suspended' : 'Active';
  const title = suspending ? 'تعلیق مشتری' : 'فعال‌سازی مجدد مشتری';
  const currentLabel = STATUS_LABELS[customer.status] ?? customer.status;
  const nextLabel = STATUS_LABELS[targetStatus] ?? targetStatus;

  async function submit() {
    if (!customer || busy) return;
    setBusy(true);
    setError('');
    try {
      const token = await fetchAntiforgeryToken();
      const requested = await fetch('/api/vendor/approvals/status-change', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
        body: JSON.stringify({
          resourceType: 'customer',
          resourceId: customer.id,
          targetStatus,
          rowVersion: customer.rowVersion,
        }),
      });

      if (!requested.ok) {
        const body = await readErrorBody(requested);
        throw new VendorApiError(
          requested.status,
          errorCodeOf(body),
          body,
          userMessageOf(body) || statusChangeMessage(requested.status, errorCodeOf(body)),
        );
      }

      const approval = await requested.json() as {
        id?: string;
        rowVersion?: string;
      };
      if (!approval.id || !approval.rowVersion) {
        onCompleted(
          `درخواست ${suspending ? 'تعلیق' : 'فعال‌سازی مجدد'} مشتری ثبت شد و در صفحهٔ «درخواست‌های تأیید» در انتظار تصمیم است.`,
        );
        return;
      }

      const decided = await fetch(
        `/api/vendor/approvals/${encodeURIComponent(approval.id)}/decision`,
        {
          method: 'POST',
          credentials: 'same-origin',
          cache: 'no-store',
          headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
          body: JSON.stringify({
            decision: 'Approved',
            rowVersion: approval.rowVersion,
            ...(reason.trim() ? { comment: reason.trim() } : {}),
          }),
        },
      );

      if (!decided.ok) {
        const body = await readErrorBody(decided);
        const code = errorCodeOf(body);
        // The request itself was accepted, so the truthful outcome is a queued approval, not a
        // failed change. Report that instead of pretending the customer status moved.
        onCompleted(
          `درخواست ${suspending ? 'تعلیق' : 'فعال‌سازی مجدد'} مشتری ثبت شد، اما تصمیم خودکار انجام نشد` +
          `${code ? ` (${code})` : ''}؛ تغییر وضعیت در صفحهٔ «درخواست‌های تأیید» در انتظار تصمیم است.`,
        );
        return;
      }

      onCompleted(`وضعیت مشتری از «${currentLabel}» به «${nextLabel}» تغییر کرد و در ممیزی ثبت شد.`);
    } catch (reason) {
      if (reason instanceof VendorApiError) {
        setError(reason.message);
      } else {
        setError('ارتباط با سرور برقرار نشد؛ تغییر وضعیت انجام نشد. دوباره تلاش کنید.');
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <ModalDialog
      open
      title={title}
      onClose={() => {
        if (!busy) onClose();
      }}
    >
      <div className="space-y-4 text-sm leading-7" dir="rtl">
        <p>
          مشتری <b>{customer.displayName}</b> با شماره <b dir="ltr">{customer.customerNumber}</b> در
          وضعیت «{currentLabel}» است. با تأیید این عملیات، وضعیت به «{nextLabel}» تغییر می‌کند.
        </p>
        <p className="text-muted-foreground">
          دسترسی مشتری به سامانه با تعلیق متوقف می‌شود؛ داده‌ها حذف نمی‌شوند و این تغییر قابل بازگشت است.
          عملیات با هویت شما در ممیزی ثبت می‌شود و نیازی به تأیید اپراتور دوم ندارد.
        </p>
        <label className="block">
          <span className="mb-1 block text-xs font-semibold">دلیل (اختیاری، حداکثر ۵۰۰ نویسه)</span>
          <textarea
            className="min-h-20 w-full rounded-md border border-input bg-background px-3 py-2 text-sm"
            maxLength={500}
            value={reason}
            onChange={event => setReason(event.target.value)}
            disabled={busy}
          />
        </label>
        {error ? <InlineAlert variant="error" title="تغییر وضعیت انجام نشد">{error}</InlineAlert> : null}
        <p className="flex items-center gap-2 text-xs text-muted-foreground">
          <ShieldCheck size={15} aria-hidden="true" />
          این عملیات از مسیر رسمی «درخواست تغییر وضعیت» و با ثبت ممیزی انجام می‌شود.
        </p>
        <div className="flex flex-wrap items-center justify-end gap-2 pt-1">
          <Button type="button" variant="outline" onClick={onClose} disabled={busy}>
            انصراف
          </Button>
          <Button
            type="button"
            variant={suspending ? 'destructive' : 'default'}
            onClick={() => void submit()}
            disabled={busy || !customer.rowVersion}
          >
            {busy ? (
              <>
                <LoaderCircle size={15} className="animate-spin" /> در حال ثبت…
              </>
            ) : suspending ? (
              'تعلیق مشتری'
            ) : (
              'فعال‌سازی مجدد'
            )}
          </Button>
        </div>
      </div>
    </ModalDialog>
  );
}
