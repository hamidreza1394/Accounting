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

/** Id and RowVersion of an approval the server accepted for a customer status change. */
export type CustomerStatusApproval = { id: string; rowVersion: string };

export type CustomerStatusDialogProps = {
  customer: CustomerStatusTarget | null;
  /**
   * Operation generation of this dialog cycle. Opening the dialog (again) or closing it allocates a
   * new value; an answer of a previous cycle must never touch the current one.
   */
  generation: number;
  /**
   * Approval the server already accepted for this customer and that is still `Pending`. The page
   * owns this value, so closing the dialog never loses the accepted approval.
   */
  retainedApproval?: CustomerStatusApproval | null;
  onClose: () => void;
  /** Reports an accepted approval (`null` once the server decided or closed it) for this customer. */
  onApprovalRetained: (customerId: string, approval: CustomerStatusApproval | null) => void;
  /**
   * The server may have changed this customer. Called independently of the dialog generation, so a
   * decision that commits after the dialog was closed still invalidates the row on screen.
   */
  onCustomerChanged: (customerId: string) => void;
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

/**
 * Stable error codes of `VendorApprovalEndpoints` that mean "this approval was committed in a state
 * that can no longer be decided". Both are returned only AFTER the transaction committed (the
 * approval became `Stale`, or another actor decided it), so they are terminal.
 *
 * `stale_approval_version` and `stale_approval_or_resource_version` are deliberately NOT here: they
 * are returned from the `DbUpdateConcurrencyException` catch blocks, i.e. before `tx.CommitAsync`, so
 * the transaction rolls back and the approval is still `Pending`. Those are reconciled, not closed.
 */
const CLOSED_APPROVAL_CODES = new Set([
  'approval_resource_stale',
  'approval_already_decided',
]);

/** Conflict codes whose transaction rolled back: the approval survives and must be re-read. */
const RETRYABLE_CONFLICT_CODES = new Set([
  'stale_approval_version',
  'stale_approval_or_resource_version',
]);

const RETAINED_HINT =
  'یک درخواست تغییر وضعیت برای این مشتری در انتظار تصمیم است؛ همان درخواست ادامه داده می‌شود و ' +
  'درخواست تازه‌ای ثبت نمی‌شود.';
const RECOVERED_HINT =
  'پاسخ سرور دریافت نشد، اما درخواست این مشتری در سرور ثبت شده و در انتظار تصمیم است؛ همان درخواست ' +
  'ادامه داده می‌شود و درخواست تازه‌ای ثبت نمی‌شود.';

function statusChangeMessage(status: number, code: string): string {
  if (status === 409 && code === 'stale_row_version') {
    return 'اطلاعات مشتری هم‌زمان تغییر کرده است؛ فهرست را تازه‌سازی و دوباره تلاش کنید.';
  }
  if (status === 409 && code === 'invalid_status_transition') {
    return 'این تغییر وضعیت مجاز نیست؛ فقط جابه‌جایی میان فعال و تعلیق‌شده پشتیبانی می‌شود.';
  }
  if (status === 403) {
    return 'حساب شما مجوز ثبت یا تصمیم‌گیری این تغییر وضعیت را ندارد.';
  }
  return commonStatusMessage(status) ?? 'ثبت تغییر وضعیت مشتری ناموفق بود.';
}

function closedApprovalMessage(code: string): string {
  if (code === 'approval_already_decided') {
    return 'نتیجهٔ این درخواست پیش‌تر تعیین شده است؛ برای دیدن وضعیت واقعی، فهرست را تازه‌سازی کنید.';
  }
  return 'اطلاعات مشتری یا درخواست تأیید بین ثبت و تصمیم تغییر کرده است؛ درخواست قبلی بسته شد. ' +
    'فهرست را تازه‌سازی و در صورت نیاز درخواست تازه‌ای ثبت کنید.';
}

/**
 * The answer of `GET /api/vendor/approvals/pending/customer/{id}`: the operator's own pending
 * approval of this customer (`none` when the server has none, `unknown` when the lookup itself
 * failed). The endpoint is the only server-side way to reconcile a request whose answer was lost.
 */
type PendingLookup =
  | { state: 'pending'; approval: CustomerStatusApproval }
  | { state: 'none' }
  | { state: 'unknown' };

/**
 * Suspend / reactivate a customer with **one** authorized operator.
 *
 * Backend contract (verified against `VendorApprovalEndpoints`):
 *  - `POST /api/vendor/approvals/status-change` creates the audit-recorded request (D-109).
 *  - `POST /api/vendor/approvals/{id}/decision` may be decided by the same operator who requested
 *    it; a second human is only required for workflows the API keeps separate.
 *  - `GET /api/vendor/approvals/pending/customer/{id}` returns that operator's own Pending approval
 *    of the customer, which is how a request whose answer was lost is reconciled.
 *
 * The dialog performs request + decision in one flow and reports the real server outcome. Three
 * states deserve care:
 *  - The request was accepted but the decision did not go through: the approval stays `Pending`. Its
 *    id and RowVersion are handed to the page (`onApprovalRetained`), so closing the dialog or
 *    navigating away never leads to a second request — the server's unique pending index would
 *    reject one anyway. The operator continues the same approval.
 *  - The create answer itself was lost: the pending lookup decides whether the server committed the
 *    request. A found approval is continued; a missing one stays an ordinary failure.
 *  - The decision answer was lost: the lookup tells whether the approval is still Pending (retry) or
 *    left Pending unseen (unknown outcome, the list is refreshed so the truth is on screen).
 * The server answers `Stale`/concurrency conflicts when the approval or the resource changed
 * meanwhile; those are never reported as Pending work.
 */
export function CustomerStatusDialog({
  customer,
  generation,
  retainedApproval = null,
  onClose,
  onApprovalRetained,
  onCustomerChanged,
  onCompleted,
}: CustomerStatusDialogProps) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [notice, setNotice] = useState('');
  /** Approval accepted or recovered inside this cycle. */
  const [localApproval, setLocalApproval] = useState<CustomerStatusApproval | null>(null);
  /** The current approval came from the pending lookup, not from this dialog's own request. */
  const [recovered, setRecovered] = useState(false);
  /** The server changed this customer but the answer never arrived: only a refresh can tell more. */
  const [blocked, setBlocked] = useState(false);
  /** The next action must reconcile with the server instead of creating or deciding. */
  const [reconcile, setReconcile] = useState<'create' | 'decision' | null>(null);
  // Latest generation, readable from a callback that started in an older render.
  const generationRef = useRef(generation);
  generationRef.current = generation;

  useEffect(() => {
    setReason('');
    setBusy(false);
    setError('');
    setNotice('');
    setLocalApproval(null);
    setRecovered(false);
    setBlocked(false);
    setReconcile(null);
  }, [customer?.id, customer?.status, generation]);

  if (!customer) return null;

  /** The approval a submit has to continue: this cycle's own, or the one the page retained. */
  const pendingApproval = localApproval ?? retainedApproval;
  const suspending = customer.status !== 'Suspended';
  const targetStatus = suspending ? 'Suspended' : 'Active';
  const title = suspending ? 'تعلیق مشتری' : 'فعال‌سازی مجدد مشتری';
  const currentLabel = STATUS_LABELS[customer.status] ?? customer.status;
  const nextLabel = STATUS_LABELS[targetStatus] ?? targetStatus;
  const actionLabel = suspending ? 'تعلیق' : 'فعال‌سازی مجدد';
  const customerId = customer.id;
  const customerRowVersion = customer.rowVersion;

  /** True while an answer still belongs to the cycle it was started for. */
  function isCurrentCycle(runGeneration: number) {
    // A generation change means the dialog was closed (and maybe reopened) after the request left:
    // the answer is obsolete and must not change any UI state.
    return generationRef.current === runGeneration;
  }

  /** Remembers (or drops) the approval for this customer in the page that owns its lifetime. */
  function retain(approval: CustomerStatusApproval | null) {
    onApprovalRetained(customerId, approval);
    setLocalApproval(approval);
  }

  async function lookupPendingApproval(): Promise<PendingLookup> {
    try {
      const found = await fetch(
        `/api/vendor/approvals/pending/customer/${encodeURIComponent(customerId)}`,
        { credentials: 'same-origin', cache: 'no-store', headers: { Accept: 'application/json' } },
      );
      // 404 is the only answer that means "no Pending approval of this operator exists". A 403 (the
      // account may no longer recover it) proves nothing about the request, so it stays unknown.
      if (found.status === 404) return { state: 'none' };
      if (!found.ok) return { state: 'unknown' };
      const body = await found.json() as { id?: unknown; status?: unknown; rowVersion?: unknown };
      if (typeof body.id !== 'string' || !body.id ||
          typeof body.rowVersion !== 'string' || !body.rowVersion ||
          body.status !== 'Pending') {
        return { state: 'unknown' };
      }
      return { state: 'pending', approval: { id: body.id, rowVersion: body.rowVersion } };
    } catch {
      return { state: 'unknown' };
    }
  }

  /**
   * A creation answer was lost or refused as `approval_already_pending`. Ask the server whether a
   * Pending approval of this customer exists and continue that one instead of posting again.
   */
  async function recoverCreation(origin: 'lost' | 'already-pending', runGeneration: number) {
    const found = await lookupPendingApproval();
    // Server truth for this customer, applied even when the cycle that asked is already gone: keep a
    // recovered approval, and refresh the row when nothing is recoverable (it may have been decided
    // between the lost answer and this lookup).
    if (found.state === 'pending') {
      onApprovalRetained(customerId, found.approval);
    } else if (found.state === 'none') {
      onCustomerChanged(customerId);
    }
    if (!isCurrentCycle(runGeneration)) return;

    if (found.state === 'pending') {
      setLocalApproval(found.approval);
      setRecovered(true);
      setReconcile(null);
      setBlocked(false);
      return;
    }
    if (found.state === 'none') {
      // An empty lookup does not prove that nothing was created: the request may have been decided
      // between the lost answer and this lookup. Report what is known and let the refreshed row speak.
      setReconcile(null);
      setError(origin === 'already-pending'
        ? 'برای این مشتری یک درخواست تغییر وضعیت در انتظار تصمیم وجود دارد، اما با حساب شما قابل ' +
          'بازیابی نیست؛ آن را در صفحهٔ «درخواست‌های تأیید» یا با اپراتور مجاز تعیین تکلیف کنید.'
        : 'پاسخ سرور دریافت نشد و درخواست قابل بازیابی‌ای پیدا نشد؛ نتیجه قطعی نیست. فهرست از سرور ' +
          'تازه شد؛ اگر وضعیت تغییر نکرده است، دوباره تلاش کنید.');
      return;
    }
    // The lookup failed as well: the server may hold a Pending request this client cannot see.
    setReconcile('create');
    setNotice('وضعیت درخواست نامشخص است؛ پاسخ سرور دریافت نشد و بررسی وضعیت هم ممکن نشد. ' +
      'با «بررسی وضعیت درخواست» دوباره امتحان کنید.');
  }

  /** The decision answer was lost or rolled back: find out whether the approval is still Pending. */
  async function reconcileDecision(runGeneration: number) {
    const found = await lookupPendingApproval();

    // Server truth first, dialog state second: these effects belong to the customer, not to the
    // dialog cycle, so a reconciliation that finishes after navigation still refreshes the row.
    if (found.state === 'pending') {
      onApprovalRetained(customerId, found.approval);
    } else if (found.state === 'none') {
      onApprovalRetained(customerId, null);
      onCustomerChanged(customerId);
    }
    if (!isCurrentCycle(runGeneration)) return;

    if (found.state === 'pending') {
      setLocalApproval(found.approval);
      setRecovered(false);
      setReconcile(null);
      setNotice('پاسخ تصمیم‌گیری دریافت نشد، اما درخواست هنوز در انتظار تصمیم است؛ می‌توانید همین ' +
        'درخواست را دوباره تصمیم بگیرید.');
      return;
    }
    if (found.state === 'none') {
      // The approval left Pending without this client seeing the answer. It may have been approved,
      // rejected or gone stale: never claim any of them, and show the server state instead.
      setLocalApproval(null);
      setReconcile(null);
      setRecovered(false);
      setBlocked(true);
      setNotice('پاسخ تصمیم‌گیری دریافت نشد و درخواست دیگر در انتظار تصمیم نیست؛ نتیجه نامشخص است. ' +
        'فهرست از سرور تازه شد؛ وضعیت واقعی مشتری و ممیزی را بررسی کنید.');
      return;
    }
    setReconcile('decision');
    setNotice('پاسخ تصمیم‌گیری دریافت نشد و بررسی وضعیت هم ممکن نشد؛ نتیجه نامشخص است. ' +
      'با «بررسی وضعیت تصمیم» دوباره امتحان کنید.');
  }

  /** Steps 2 of the flow: decide the approval that already exists. */
  async function decide(
    approval: CustomerStatusApproval,
    token: string,
    runGeneration: number,
  ) {
    let decided: Response | null = null;
    try {
      decided = await fetch(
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
    } catch {
      // The decision may have committed before the connection broke: reconcile, never assert that
      // nothing happened.
      await reconcileDecision(runGeneration);
      return;
    }

    if (decided.ok) {
      // Server truth, and it is not dialog state: the approval is no longer Pending and the customer
      // row changed, even when this cycle was already closed by navigation.
      onApprovalRetained(customerId, null);
      onCustomerChanged(customerId);
      if (!isCurrentCycle(runGeneration)) return;
      setLocalApproval(null);
      setRecovered(false);
      setReconcile(null);
      onCompleted(
        `وضعیت مشتری از «${currentLabel}» به «${nextLabel}» تغییر کرد و در ممیزی ثبت شد.`,
        customerId,
        runGeneration,
      );
      return;
    }

    const body = await readErrorBody(decided);
    const code = errorCodeOf(body);

    if (decided.status === 409 && RETRYABLE_CONFLICT_CODES.has(code)) {
      // The decision transaction rolled back on a concurrency conflict, so the approval is still
      // Pending — possibly with a new RowVersion. Re-read it instead of claiming anything.
      await reconcileDecision(runGeneration);
      return;
    }

    if (decided.status === 404 || (decided.status === 409 && CLOSED_APPROVAL_CODES.has(code))) {
      // Committed as Stale, or decided by another actor: retrying the same id would fail forever.
      onApprovalRetained(customerId, null);
      onCustomerChanged(customerId);
      if (!isCurrentCycle(runGeneration)) return;
      setLocalApproval(null);
      setRecovered(false);
      setReconcile(null);
      setBlocked(false);
      setError(closedApprovalMessage(code));
      return;
    }

    if (!isCurrentCycle(runGeneration)) return;
    // The approval is still Pending (a permission or transient failure): keep it and let the operator
    // retry the same decision.
    retain(approval);
    setReconcile(null);
    setNotice(
      `درخواست ${actionLabel} مشتری ثبت شد، اما تصمیم‌گیری انجام نشد` +
      `${code ? ` (${code})` : ''}؛ می‌توانید همین درخواست را دوباره تصمیم بگیرید.`,
    );
  }

  async function submit() {
    if (busy || blocked) return;
    setBusy(true);
    setError('');
    setNotice('');
    // The cycle this submission belongs to. Every await below re-checks it: a generation change
    // means the dialog was closed and possibly reopened, so the answer is obsolete for the dialog.
    const runGeneration = generation;
    try {
      if (reconcile === 'create') {
        await recoverCreation('lost', runGeneration);
        return;
      }
      if (reconcile === 'decision') {
        await reconcileDecision(runGeneration);
        return;
      }

      const token = await fetchAntiforgeryToken();

      if (pendingApproval) {
        await decide(pendingApproval, token, runGeneration);
        return;
      }

      let requested: Response | null = null;
      try {
        requested = await fetch('/api/vendor/approvals/status-change', {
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
      } catch {
        requested = null;
      }

      if (!requested) {
        // The request may have committed before the connection broke. The pending lookup — not a
        // second POST — decides whether it exists.
        await recoverCreation('lost', runGeneration);
        return;
      }

      if (!requested.ok) {
        const body = await readErrorBody(requested);
        const code = errorCodeOf(body);
        if (requested.status === 409 && code === 'approval_already_pending') {
          await recoverCreation('already-pending', runGeneration);
          return;
        }
        if (!isCurrentCycle(runGeneration)) return;
        throw new VendorApiError(
          requested.status,
          code,
          body,
          userMessageOf(body) || statusChangeMessage(requested.status, code),
        );
      }

      const accepted = await requested.json().catch(() => null) as { id?: unknown; rowVersion?: unknown } | null;
      if (typeof accepted?.id !== 'string' || typeof accepted.rowVersion !== 'string') {
        // Accepted without the id and version the decision needs: recover them from the server.
        await recoverCreation('lost', runGeneration);
        return;
      }

      const approval = { id: accepted.id, rowVersion: accepted.rowVersion };
      // Server truth: this customer has a Pending approval. Keep it even when the cycle this request
      // belonged to is gone, so reopening the dialog can never create a second request.
      onApprovalRetained(customerId, approval);
      if (!isCurrentCycle(runGeneration)) return;
      setLocalApproval(approval);
      setRecovered(false);
      await decide(approval, token, runGeneration);
    } catch (failure) {
      if (!isCurrentCycle(runGeneration)) return;
      if (failure instanceof VendorApiError) {
        setError(failure.message);
      } else {
        setError('ارتباط با سرور برقرار نشد؛ تغییر وضعیت انجام نشد. دوباره تلاش کنید.');
      }
    } finally {
      if (isCurrentCycle(runGeneration)) setBusy(false);
    }
  }

  const hint = pendingApproval && !notice && !error
    ? (recovered ? RECOVERED_HINT : RETAINED_HINT)
    : '';
  const primaryLabel = reconcile === 'create'
    ? 'بررسی وضعیت درخواست'
    : reconcile === 'decision'
      ? 'بررسی وضعیت تصمیم'
      : pendingApproval
        ? 'تصمیم دوباره همین درخواست'
        : suspending
          ? 'تعلیق مشتری'
          : 'فعال‌سازی مجدد';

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
        {hint ? <InlineAlert variant="info" title="درخواست در انتظار تصمیم">{hint}</InlineAlert> : null}
        {notice ? <InlineAlert variant="warning" title="تصمیم‌گیری تکمیل نشد">{notice}</InlineAlert> : null}
        {error ? <InlineAlert variant="error" title="تغییر وضعیت انجام نشد">{error}</InlineAlert> : null}
        <p className="flex items-center gap-2 text-xs text-muted-foreground">
          <ShieldCheck size={15} aria-hidden="true" />
          این عملیات از مسیر رسمی «درخواست تغییر وضعیت» و با ثبت ممیزی انجام می‌شود.
        </p>
        <div className="flex flex-wrap items-center justify-end gap-2 pt-1">
          <Button type="button" variant="outline" onClick={onClose} disabled={busy}>
            انصراف
          </Button>
          {blocked ? null : (
            <Button
              type="button"
              variant={suspending && !pendingApproval ? 'destructive' : 'default'}
              onClick={() => void submit()}
              disabled={busy || !customer.rowVersion}
            >
              {busy ? (
                <>
                  <LoaderCircle size={15} className="animate-spin" /> در حال ثبت…
                </>
              ) : primaryLabel}
            </Button>
          )}
        </div>
      </div>
    </ModalDialog>
  );
}
