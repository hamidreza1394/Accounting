import { useEffect, useRef, useState } from 'react';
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
  /**
   * Operation generation of this dialog cycle. Opening the dialog (again) or closing it allocates a
   * new value; an answer of a previous cycle must never touch the current one.
   */
  generation: number;
  onClose: () => void;
  /**
   * Reports a real outcome of the server; the customer id and the generation tell the host which row
   * and which cycle it belongs to.
   */
  onCompleted: (notice: string, customerId: string, generation: number) => void;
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
 * The dialog performs request + decision in one flow and reports the real server outcome. Two
 * states deserve care:
 *  - The request was accepted but the decision did not go through: the approval stays `Pending`, so
 *    its id and RowVersion are preserved here and the operator can retry the SAME decision instead
 *    of creating a second request (which the server would reject as `approval_already_pending`).
 *  - The server answers that the resource changed or the approval is gone: the request is closed,
 *    and the honest instruction is to refresh and submit a new one.
 * A lost decision response is reported as an unknown outcome, never as "nothing happened".
 */
export function CustomerStatusDialog({ customer, generation, onClose, onCompleted }: Props) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  /** Id + RowVersion of an accepted approval whose decision still has to be taken. */
  const [pendingApproval, setPendingApproval] = useState<{ id: string; rowVersion: string } | null>(null);
  // Latest generation, readable from a callback that started in an older render.
  const generationRef = useRef(generation);
  generationRef.current = generation;

  useEffect(() => {
    setReason('');
    setBusy(false);
    setError('');
    setNotice('');
    setPendingApproval(null);
  }, [customer?.id, customer?.status, generation]);

  if (!customer) return null;

  const suspending = customer.status !== 'Suspended';
  const targetStatus = suspending ? 'Suspended' : 'Active';
  const title = suspending ? 'تعلیق مشتری' : 'فعال‌سازی مجدد مشتری';
  const currentLabel = STATUS_LABELS[customer.status] ?? customer.status;
  const nextLabel = STATUS_LABELS[targetStatus] ?? targetStatus;
  const actionLabel = suspending ? 'تعلیق' : 'فعال‌سازی مجدد';
  const customerId = customer.id;
  const customerRowVersion = customer.rowVersion;

  function close() {
    if (busy) return;
    onClose();
  }

  /** True while an answer still belongs to the cycle it was started for. */
  function isCurrentCycle(runGeneration: number) {
    // A generation change means the dialog was closed (and maybe reopened) after the request left:
    // the answer is obsolete and must not change any UI state.
    return generationRef.current === runGeneration;
  }

  /** Steps 2 of the flow: decide the approval that already exists. */
  async function decide(
    approval: { id: string; rowVersion: string },
    token: string,
    runGeneration: number,
  ) {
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

    if (!isCurrentCycle(runGeneration)) return;

    if (decided.ok) {
      setPendingApproval(null);
      onCompleted(
        `وضعیت مشتری از «${currentLabel}» به «${nextLabel}» تغییر کرد و در ممیزی ثبت شد.`,
        customerId,
        runGeneration,
      );
      return;
    }

    const body = await readErrorBody(decided);
    if (!isCurrentCycle(runGeneration)) return;
    const code = errorCodeOf(body);
    if (decided.status === 409 &&
        (code === 'approval_resource_stale' || code === 'stale_approval_version' || code === 'approval_already_decided')) {
      // The approval can no longer be decided: retrying the same id would fail forever.
      setPendingApproval(null);
      setError(code === 'approval_already_decided'
        ? 'نتیجهٔ این درخواست پیش‌تر تعیین شده است؛ برای دیدن وضعیت واقعی، فهرست را تازه‌سازی کنید.'
        : 'اطلاعات مشتری بین ثبت درخواست و تصمیم تغییر کرده است؛ درخواست قبلی بسته شد. فهرست را تازه‌سازی و درخواست تازه‌ای ثبت کنید.');
      return;
    }

    // The approval is still Pending: keep it and let the operator retry the same decision.
    setPendingApproval(approval);
    setNotice(
      `درخواست ${actionLabel} مشتری ثبت شد، اما تصمیم‌گیری انجام نشد` +
      `${code ? ` (${code})` : ''}؛ می‌توانید همین درخواست را دوباره تصمیم بگیرید.`,
    );
  }

  async function submit() {
    if (busy) return;
    setBusy(true);
    setError('');
    setNotice('');
    // The cycle this submission belongs to. Every await below re-checks it: a generation change
    // means the dialog was closed and possibly reopened, so the answer is obsolete.
    const runGeneration = generation;
    // Tracked locally as well: the state update above is asynchronous, so the catch block below
    // must still know whether the server had already accepted the request.
    let hasAcceptedApproval = Boolean(pendingApproval);
    try {
      const token = await fetchAntiforgeryToken();

      if (pendingApproval) {
        await decide(pendingApproval, token, runGeneration);
        return;
      }

      const requested = await fetch('/api/vendor/approvals/status-change', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token },
        body: JSON.stringify({
          resourceType: 'customer',
          resourceId: customerId,
          targetStatus,
          rowVersion: customerRowVersion,
        }),
      });

      if (!isCurrentCycle(runGeneration)) return;

      if (!requested.ok) {
        const body = await readErrorBody(requested);
        if (!isCurrentCycle(runGeneration)) return;
        const code = errorCodeOf(body);
        throw new VendorApiError(
          requested.status,
          code,
          body,
          userMessageOf(body) || statusChangeMessage(requested.status, code),
        );
      }

      const approval = await requested.json() as { id?: string; rowVersion?: string };
      if (!isCurrentCycle(runGeneration)) return;
      if (!approval.id || !approval.rowVersion) {
        // Accepted, but the contract did not carry what the decision needs: the approval exists.
        onCompleted(
          `درخواست ${actionLabel} مشتری ثبت شد و در صفحهٔ «درخواست‌های تأیید» در انتظار تصمیم است.`,
          customerId,
          runGeneration,
        );
        return;
      }

      const accepted = { id: approval.id, rowVersion: approval.rowVersion };
      hasAcceptedApproval = true;
      setPendingApproval(accepted);
      await decide(accepted, token, runGeneration);
    } catch (reason) {
      if (!isCurrentCycle(runGeneration)) return;
      if (reason instanceof VendorApiError) {
        setError(reason.message);
      } else if (hasAcceptedApproval) {
        // The request exists; only the decision answer was lost. Never claim nothing happened.
        setNotice(
          'درخواست ثبت شده است، اما پاسخ تصمیم‌گیری دریافت نشد؛ نتیجه نامشخص است. ' +
          'فهرست را تازه‌سازی کنید و اگر وضعیت تغییر نکرده بود، «تصمیم دوباره همین درخواست» را بزنید.',
        );
      } else {
        setError('ارتباط با سرور برقرار نشد؛ تغییر وضعیت انجام نشد. دوباره تلاش کنید.');
      }
    } finally {
      if (isCurrentCycle(runGeneration)) setBusy(false);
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
        {notice ? <InlineAlert variant="warning" title="تصمیم‌گیری تکمیل نشد">{notice}</InlineAlert> : null}
        {error ? <InlineAlert variant="error" title="تغییر وضعیت انجام نشد">{error}</InlineAlert> : null}
        <p className="flex items-center gap-2 text-xs text-muted-foreground">
          <ShieldCheck size={15} aria-hidden="true" />
          این عملیات از مسیر رسمی «درخواست تغییر وضعیت» و با ثبت ممیزی انجام می‌شود.
        </p>
        <div className="flex flex-wrap items-center justify-end gap-2 pt-1">
          <Button type="button" variant="outline" onClick={close} disabled={busy}>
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
            ) : pendingApproval ? (
              'تصمیم دوباره همین درخواست'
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
