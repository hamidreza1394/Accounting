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
  /**
   * Opens the approvals page. Provided only when the session may read approvals, so a blocked operator
   * gets a real next step instead of a dead end; no approval of another operator is identified here.
   */
  onOpenApprovals?: () => void;
};

const STATUS_LABELS: Record<string, string> = {
  Active: 'فعال',
  Suspended: 'غیرفعال',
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
    return 'این تغییر وضعیت مجاز نیست؛ فقط جابه‌جایی میان فعال و غیرفعال پشتیبانی می‌شود.';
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
 * The answer of `GET /api/vendor/approvals/pending/customer/{id}`:
 *  - `pending`: this operator's own pending approval (the only answer with `id` and `rowVersion`);
 *  - `pending-elsewhere`: somebody else already holds the pending approval of this customer, so a new
 *    request would only be rejected by the unique pending index — and the approval is not ours to
 *    decide. No identity of that operator is disclosed;
 *  - `none`: nothing is pending for this customer, so a new request may be created;
 *  - `unknown`: the answer proves nothing (404 = absent or not addressable, 403, 5xx, transport
 *    failure, or a body that does not match the contract).
 * Only `none` allows creating a request; only `pending` allows deciding one.
 */
type PendingLookup =
  | { state: 'pending'; approval: CustomerStatusApproval }
  | { state: 'pending-elsewhere' }
  | { state: 'none' }
  | { state: 'unknown' };

/** Shown when another operator holds the pending approval of this customer. */
const PENDING_ELSEWHERE_MESSAGE =
  'برای این مشتری درخواست تغییر وضعیت دیگری در انتظار تعیین تکلیف است و با حساب فعلی قابل بازیابی ' +
  'نیست. درخواست جدیدی ثبت نکنید.';

/**
 * Deactivate (server status `Suspended`) / reactivate a customer with **one** authorized operator.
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
  onOpenApprovals,
}: CustomerStatusDialogProps) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  /**
   * A lost answer is not a failure: the request may well have committed. Such reports must not sit
   * under a heading that denies the change ("تغییر وضعیت انجام نشد").
   */
  const [errorIsUncertain, setErrorIsUncertain] = useState(false);
  const [notice, setNotice] = useState('');
  /** Approval accepted or recovered inside this cycle. */
  const [localApproval, setLocalApproval] = useState<CustomerStatusApproval | null>(null);
  /** The current approval came from the pending lookup, not from this dialog's own request. */
  const [recovered, setRecovered] = useState(false);
  /** The opening lookup of this cycle is still running: nothing may be created before it answers. */
  const [checking, setChecking] = useState(false);
  /** The next action must reconcile with the server instead of creating or deciding. */
  const [reconcile, setReconcile] = useState<'create' | 'decision' | null>(null);
  /** Another operator holds the pending approval of this customer: nothing may be created here. */
  const [pendingElsewhere, setPendingElsewhere] = useState(false);
  // Latest generation, readable from a callback that started in an older render.
  const generationRef = useRef(generation);
  generationRef.current = generation;
  // The approval the page already holds for this customer, readable at the start of a cycle.
  const retainedRef = useRef(retainedApproval);
  retainedRef.current = retainedApproval;

  useEffect(() => {
    setReason('');
    setBusy(false);
    setError('');
    setErrorIsUncertain(false);
    setNotice('');
    setLocalApproval(null);
    setRecovered(false);
    setReconcile(null);
    setPendingElsewhere(false);
    setChecking(false);
    if (!customer) return;

    // Leaving the business sections unmounts the page, so the approvals it retained in memory are
    // gone: after a reload or a remount the server is the only source of truth. The opening lookup
    // runs before anything can be created, and a found approval is continued instead of re-requested.
    if (retainedRef.current) return;
    const targetId = customer.id;
    const runGeneration = generationRef.current;
    let active = true;
    setChecking(true);
    void (async () => {
      const found = await lookupPendingApproval();
      if (!active || generationRef.current !== runGeneration) return;
      setChecking(false);
      if (found.state === 'pending') {
        onApprovalRetained(targetId, found.approval);
        setLocalApproval(found.approval);
        setRecovered(false);
        return;
      }
      if (found.state === 'pending-elsewhere') {
        // Somebody else is already waiting for this customer: a request here would only be rejected by
        // the unique pending index, so the operator gets the truth (and a way to the approvals page).
        setPendingElsewhere(true);
        return;
      }
      if (found.state === 'unknown') {
        // Nothing may be created on an unproven state; the operator can ask again explicitly.
        setReconcile('create');
        setNotice('وضعیت درخواست نامشخص است؛ بررسی وجود درخواست در انتظار تصمیم ممکن نشد. ' +
          'با «بررسی وضعیت درخواست» دوباره امتحان کنید؛ تا روشن شدن وضعیت، درخواست تازه‌ای ثبت نمی‌شود.');
      }
    })();
    return () => {
      active = false;
    };
    // `lookupPendingApproval` reads the customer of this render; the cycle is identified by the deps.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [customer?.id, customer?.status, generation]);

  if (!customer) return null;

  if (!customer) return null;

  /** The approval a submit has to continue: this cycle's own, or the one the page retained. */
  const pendingApproval = localApproval ?? retainedApproval;
  const suspending = customer.status !== 'Suspended';
  const targetStatus = suspending ? 'Suspended' : 'Active';
  const title = suspending ? 'غیرفعال‌کردن مشتری' : 'فعال‌کردن مجدد مشتری';
  const currentLabel = STATUS_LABELS[customer.status] ?? customer.status;
  const nextLabel = STATUS_LABELS[targetStatus] ?? targetStatus;
  const actionLabel = suspending ? 'غیرفعال‌کردن' : 'فعال‌کردن مجدد';
  const customerId = customer.id;
  const customerRowVersion = customer.rowVersion;

  /** True while an answer still belongs to the cycle it was started for. */
  function isCurrentCycle(runGeneration: number) {
    // A generation change means the dialog was closed (and maybe reopened) after the request left:
    // the answer is obsolete and must not change any UI state.
    return generationRef.current === runGeneration;
  }

  /** Reports a definite failure of the flow. */
  function showFailure(message: string) {
    setErrorIsUncertain(false);
    setError(message);
  }

  /** Reports an outcome the server never confirmed (the change may have committed). */
  function showUncertain(message: string) {
    setErrorIsUncertain(true);
    setError(message);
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
      // Explicit server contract (`VendorApprovalEndpoints`):
      //   200 status=Pending + id + rowVersion -> this operator's own pending approval
      //   200 status=PendingElsewhere          -> another operator holds it (no id, no rowVersion)
      //   200 status=None                      -> nothing is pending (no id, no rowVersion)
      //   404                                  -> resource absent or not addressable by this operator
      // Only a well-formed answer proves anything, and the shape is part of the contract: `id` and
      // `rowVersion` belong to `Pending` alone. Anything else (404, 403, 5xx, transport failure, an
      // unknown status, or a leaked/absent pair on a non-Pending answer) is `unknown`, and no request
      // may be created on it.
      if (!found.ok) return { state: 'unknown' };
      const body = await found.json() as { id?: unknown; status?: unknown; rowVersion?: unknown };
      const carriesDecisionInputs = body.id !== undefined || body.rowVersion !== undefined;
      if (body.status === 'Pending') {
        if (typeof body.id !== 'string' || !body.id ||
            typeof body.rowVersion !== 'string' || !body.rowVersion) {
          return { state: 'unknown' };
        }
        return { state: 'pending', approval: { id: body.id, rowVersion: body.rowVersion } };
      }
      if (body.status === 'PendingElsewhere' || body.status === 'None') {
        // A `None`/`PendingElsewhere` answer must not carry decision inputs; if it does, the contract is
        // broken and nothing may be created.
        if (carriesDecisionInputs) return { state: 'unknown' };
        return body.status === 'None' ? { state: 'none' } : { state: 'pending-elsewhere' };
      }
      return { state: 'unknown' };
    } catch {
      return { state: 'unknown' };
    }
  }

  /**
   * A creation answer was lost or refused as `approval_already_pending`. Ask the server whether a
   * Pending approval of this customer exists and continue that one instead of posting again.
   */
  async function recoverCreation(runGeneration: number) {
    const found = await lookupPendingApproval();
    // A row invalidation is idempotent and belongs to the customer, so it also runs for a cycle that is
    // already gone. Writing the retained approval is NOT: an older observation would overwrite the
    // cache with an approval a newer cycle already decided (or clear the approval of a newer cycle).
    // Retention therefore follows the newest cycle only — and a Pending approval of a closed cycle is
    // recovered by that cycle's own opening lookup anyway.
    if (found.state === 'none' || found.state === 'pending-elsewhere') onCustomerChanged(customerId);
    if (!isCurrentCycle(runGeneration)) return;

    if (found.state === 'pending') {
      onApprovalRetained(customerId, found.approval);
      setLocalApproval(found.approval);
      setRecovered(true);
      setReconcile(null);
      return;
    }
    if (found.state === 'pending-elsewhere') {
      // Somebody else holds the pending approval of this customer. Creating a request here would only
      // be rejected by the unique pending index, and the approval is not this operator's to decide.
      setReconcile(null);
      setPendingElsewhere(true);
      return;
    }
    if (found.state === 'none') {
      // The server answered explicitly that nothing is pending for the customer. That allows a new
      // attempt, but it still does not prove the lost request never committed: it may have been decided
      // since. The row is refreshed so the truth is on screen.
      setReconcile(null);
      showUncertain('درخواست در انتظار تصمیمی وجود ندارد و فهرست از سرور تازه شد؛ اگر وضعیت ' +
        'مشتری تغییر نکرده است، دوباره تلاش کنید.');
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

    // The row may have changed on the server, so its invalidation is not dialog state: it also runs
    // when this cycle is already closed. The retained approval is cache, not truth: an older answer
    // must not clear (or restore) the approval of a newer cycle, so it is only written by the current
    // one.
    if (found.state === 'none' || found.state === 'pending-elsewhere') onCustomerChanged(customerId);
    if (!isCurrentCycle(runGeneration)) return;

    if (found.state === 'pending') {
      onApprovalRetained(customerId, found.approval);
      setLocalApproval(found.approval);
      setRecovered(false);
      setReconcile(null);
      setNotice('پاسخ تصمیم‌گیری دریافت نشد، اما درخواست هنوز در انتظار تصمیم است؛ می‌توانید همین ' +
        'درخواست را دوباره تصمیم بگیرید.');
      return;
    }
    if (found.state === 'pending-elsewhere') {
      // Our approval is gone and another operator's request is now waiting: the outcome of our decision
      // stays unknown, and nothing here may be decided or created.
      onApprovalRetained(customerId, null);
      setLocalApproval(null);
      setRecovered(false);
      setReconcile(null);
      setPendingElsewhere(true);
      setNotice('پاسخ تصمیم‌گیری دریافت نشد و اکنون درخواست دیگری از اپراتور دیگر در انتظار تعیین ' +
        'تکلیف است؛ نتیجهٔ تصمیم شما نامشخص است. فهرست از سرور تازه شد.');
      return;
    }
    if (found.state === 'none') {
      // The approval left Pending without this client seeing the answer. It may have been approved,
      // rejected or gone stale: never claim any of them, and show the server state instead.
      onApprovalRetained(customerId, null);
      setLocalApproval(null);
      setRecovered(false);
      // The approval left Pending unseen: only another lookup can tell more, never a fresh request.
      setReconcile('decision');
      setNotice('پاسخ تصمیم‌گیری دریافت نشد و درخواست دیگر در انتظار تصمیم نیست؛ نتیجه نامشخص است. ' +
        'فهرست از سرور تازه شد؛ با «بررسی وضعیت تصمیم» دوباره بررسی کنید و وضعیت واقعی مشتری و ' +
        'ممیزی را ببینید.');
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

    if (decided.status === 404) {
      // A 404 is answered BEFORE any mutation: the operator may no longer address the resource (or the
      // provisioning target vanished). The approval can still be Pending, so this is not a closed
      // request — it is an unknown outcome that only a lookup can narrow down.
      onCustomerChanged(customerId);
      await reconcileDecision(runGeneration);
      return;
    }

    if (decided.status === 409 && CLOSED_APPROVAL_CODES.has(code)) {
      // Committed as Stale, or decided by another actor: retrying the same id would fail forever.
      onApprovalRetained(customerId, null);
      onCustomerChanged(customerId);
      if (!isCurrentCycle(runGeneration)) return;
      setLocalApproval(null);
      setRecovered(false);
      setReconcile(null);
      showFailure(closedApprovalMessage(code));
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
    if (busy || checking || pendingElsewhere) return;
    setBusy(true);
    setError('');
    setNotice('');
    // The cycle this submission belongs to. Every await below re-checks it: a generation change
    // means the dialog was closed and possibly reopened, so the answer is obsolete for the dialog.
    const runGeneration = generation;
    try {
      if (reconcile === 'create') {
        await recoverCreation(runGeneration);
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
        await recoverCreation(runGeneration);
        return;
      }

      if (!requested.ok) {
        const body = await readErrorBody(requested);
        const code = errorCodeOf(body);
        if (requested.status === 409 && code === 'approval_already_pending') {
          await recoverCreation(runGeneration);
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
        await recoverCreation(runGeneration);
        return;
      }

      const approval = { id: accepted.id, rowVersion: accepted.rowVersion };
      // The accepted approval is written to the page only by the cycle that created it: a late answer
      // of an older cycle must not overwrite the cache of a newer one (which may already have decided
      // this very approval). A closed cycle's approval is not lost — the next cycle's opening lookup
      // recovers it from the server.
      if (!isCurrentCycle(runGeneration)) return;
      onApprovalRetained(customerId, approval);
      setLocalApproval(approval);
      setRecovered(false);
      await decide(approval, token, runGeneration);
    } catch (failure) {
      if (!isCurrentCycle(runGeneration)) return;
      if (failure instanceof VendorApiError) {
        showFailure(failure.message);
      } else {
        showFailure('ارتباط با سرور برقرار نشد؛ تغییر وضعیت انجام نشد. دوباره تلاش کنید.');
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
          ? 'غیرفعال‌کردن مشتری'
          : 'فعال‌کردن مجدد';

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
          {suspending
            ? 'با غیرفعال‌کردن، صدور قفل و راه‌اندازی تازه برای این مشتری متوقف می‌شود؛ برنامه‌ای که قبلاً نزد او نصب شده متوقف نمی‌شود.'
            : 'با فعال‌کردن مجدد، صدور قفل و راه‌اندازی تازه برای این مشتری دوباره ممکن می‌شود.'}{' '}
          داده‌ها حذف نمی‌شوند و این تغییر قابل بازگشت است.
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
        {pendingElsewhere ? (
          <InlineAlert variant="warning" title="درخواست در انتظار تعیین تکلیف">
            {PENDING_ELSEWHERE_MESSAGE}
          </InlineAlert>
        ) : null}
        {hint ? <InlineAlert variant="info" title="درخواست در انتظار تصمیم">{hint}</InlineAlert> : null}
        {notice ? <InlineAlert variant="warning" title="تصمیم‌گیری تکمیل نشد">{notice}</InlineAlert> : null}
        {error ? (
          errorIsUncertain ? (
            <InlineAlert variant="warning" title="نتیجه قطعی نیست">{error}</InlineAlert>
          ) : (
            <InlineAlert variant="error" title="تغییر وضعیت انجام نشد">{error}</InlineAlert>
          )
        ) : null}
        <p className="flex items-center gap-2 text-xs text-muted-foreground">
          <ShieldCheck size={15} aria-hidden="true" />
          این عملیات از مسیر رسمی «درخواست تغییر وضعیت» و با ثبت ممیزی انجام می‌شود.
        </p>
        <div className="flex flex-wrap items-center justify-end gap-2 pt-1">
          <Button type="button" variant="outline" onClick={onClose} disabled={busy}>
            انصراف
          </Button>
          {pendingElsewhere && onOpenApprovals ? (
            <Button type="button" variant="outline" onClick={onOpenApprovals} disabled={busy}>
              درخواست‌های تأیید
            </Button>
          ) : null}
          {pendingElsewhere ? null : (
          <Button
            type="button"
            variant={suspending && !pendingApproval ? 'destructive' : 'default'}
            onClick={() => void submit()}
            disabled={busy || checking || !customer.rowVersion}
          >
            {busy ? (
              <>
                <LoaderCircle size={15} className="animate-spin" /> در حال ثبت…
              </>
            ) : (
              <>
                {checking ? <LoaderCircle size={15} className="animate-spin" aria-hidden="true" /> : null}
                {primaryLabel}
              </>
            )}
          </Button>
          )}
        </div>
      </div>
    </ModalDialog>
  );
}
