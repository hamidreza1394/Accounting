import { useEffect, useState } from 'react';
import { LoaderCircle, ShieldAlert } from 'lucide-react';
import { Button } from '@/components/ui/button';
import { InlineAlert, ModalDialog } from '@/components/ui/form-primitives';
import { commonStatusMessage } from '@/lib/vendorApi';

export type CustomerStatusTarget = {
  id: string;
  displayName: string;
  customerNumber: string;
  status: 'Active' | 'Suspended';
  rowVersion: string;
};

type Props = {
  customer: CustomerStatusTarget | null;
  /** D-109: same authorized operator with review + manage perms may approve immediately. */
  canReviewApprovals: boolean;
  onClose: () => void;
  onCompleted: (notice: string) => void;
};

type ApprovalResponse = {
  id?: string;
  status?: string;
  rowVersion?: string;
};

function readCode(body: unknown): string {
  if (!body || typeof body !== 'object') return '';
  const record = body as { errorCode?: unknown; error?: unknown; message?: unknown };
  if (typeof record.errorCode === 'string' && record.errorCode) return record.errorCode;
  if (typeof record.error === 'string' && record.error) return record.error;
  if (typeof record.message === 'string' && record.message) return record.message;
  return '';
}

function statusChangeError(status: number, code: string): string {
  if (status === 409 && code === 'stale_row_version') {
    return 'اطلاعات مشتری هم‌زمان تغییر کرده است؛ صفحه را تازه‌سازی و دوباره تلاش کنید.';
  }
  if (status === 409 && code === 'approval_already_pending') {
    return 'برای این مشتری یک درخواست تغییر وضعیت در صف «درخواست‌های تأیید» در انتظار بررسی است.';
  }
  if (status === 409 && code === 'invalid_status_transition') {
    return 'این تغییر وضعیت مجاز نیست؛ فقط جابه‌جایی میان فعال و تعلیق‌شده پشتیبانی می‌شود.';
  }
  if (status === 403) {
    return 'حساب شما مجوز ثبت یا بررسی درخواست تغییر وضعیت مشتری را ندارد.';
  }
  return commonStatusMessage(status) ?? 'ثبت تغییر وضعیت مشتری ناموفق بود.';
}

/**
 * D-109 Suspend / Reactivate confirmation dialog backed exclusively by existing endpoints:
 * - POST /api/vendor/approvals/status-change (creates the Pending approval request)
 * - POST /api/vendor/approvals/{id}/decision (optional immediate decision by authorized operator)
 * No customer deletion exists in Vendor.
 */
export function CustomerStatusDialog({ customer, canReviewApprovals, onClose, onCompleted }: Props) {
  const [reason, setReason] = useState('');
  const [busy, setBusy] = useState<'queue' | 'approve' | null>(null);
  const [error, setError] = useState('');
  const [queuedApprovalId, setQueuedApprovalId] = useState<string | null>(null);

  useEffect(() => {
    setReason('');
    setBusy(null);
    setError('');
    setQueuedApprovalId(null);
  }, [customer?.id, customer?.status]);

  if (!customer) return null;
  const targetStatus: 'Active' | 'Suspended' = customer.status === 'Active' ? 'Suspended' : 'Active';
  const suspending = targetStatus === 'Suspended';
  const title = suspending ? 'تعلیق مشتری' : 'فعال‌سازی مجدد مشتری';

  async function submit(mode: 'queue' | 'approve') {
    if (!customer || busy) return;
    setBusy(mode);
    setError('');
    try {
      const tokenResponse = await fetch('/api/auth/antiforgery', { credentials: 'same-origin', cache: 'no-store' });
      if (!tokenResponse.ok) throw new Error(statusChangeError(tokenResponse.status, ''));
      const tokenBody = await tokenResponse.json() as { requestToken?: string };
      if (!tokenBody.requestToken) throw new Error('توکن امنیتی در پاسخ سرور دریافت نشد.');
      const csrf = tokenBody.requestToken;

      const reqResponse = await fetch('/api/vendor/approvals/status-change', {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({
          resourceType: 'customer',
          resourceId: customer.id,
          targetStatus,
          rowVersion: customer.rowVersion,
        }),
      });
      if (!reqResponse.ok) {
        let code = '';
        try { code = readCode(await reqResponse.json()); } catch { /* ignore non-json */ }
        throw new Error(statusChangeError(reqResponse.status, code));
      }
      const approval = await reqResponse.json() as ApprovalResponse;
      if (mode === 'queue' || !approval.id || !approval.rowVersion) {
        onCompleted(suspending
          ? 'درخواست تعلیق مشتری ثبت شد و در بخش «درخواست‌های تأیید» در انتظار تصمیم است.'
          : 'درخواست فعال‌سازی مجدد مشتری ثبت شد و در بخش «درخواست‌های تأیید» در انتظار تصمیم است.');
        return;
      }

      setQueuedApprovalId(approval.id);
      const decisionResponse = await fetch(`/api/vendor/approvals/${encodeURIComponent(approval.id)}/decision`, {
        method: 'POST',
        credentials: 'same-origin',
        cache: 'no-store',
        headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf },
        body: JSON.stringify({
          decision: 'Approved',
          rowVersion: approval.rowVersion,
          comment: reason.trim() || null,
        }),
      });
      if (!decisionResponse.ok) {
        let code = '';
        try { code = readCode(await decisionResponse.json()); } catch { /* ignore non-json */ }
        setError(`درخواست تغییر وضعیت در صف «درخواست‌های تأیید» ثبت شد، اما تأیید نهایی انجام نشد: ${statusChangeError(decisionResponse.status, code)} برای جلوگیری از ثبت درخواست تکراری، آن را از صفحهٔ «درخواست‌های تأیید» ادامه دهید.`);
        return;
      }

      onCompleted(suspending
        ? 'وضعیت مشتری پس از تأیید به «تعلیق‌شده» تغییر یافت و در Audit ثبت شد.'
        : 'وضعیت مشتری پس از تأیید به «فعال» بازگردانده شد و در Audit ثبت شد.');
    } catch (reasonErr) {
      setError(reasonErr instanceof Error ? reasonErr.message : 'عملیات تغییر وضعیت مشتری ناموفق بود.');
    } finally {
      setBusy(null);
    }
  }

  return (
    <ModalDialog
      open={Boolean(customer)}
      onClose={() => { if (!busy) onClose(); }}
      title={title}
      description={`مشتری: ${customer.displayName} (${customer.customerNumber}) — تغییر وضعیت از «${suspending ? 'فعال' : 'تعلیق‌شده'}» به «${suspending ? 'تعلیق‌شده' : 'فعال'}».`}
    >
      <div className="space-y-4 text-sm" dir="rtl">
        <InlineAlert variant={suspending ? 'warning' : 'info'} title="پیامد تغییر وضعیت">
          {suspending ? (
            <ul className="list-disc space-y-1 ps-5 leading-6">
              <li>فقط وضعیت رکورد مشتری به <b>تعلیق‌شده</b> تغییر می‌کند؛ هیچ مشتری حذف نمی‌شود.</li>
              <li>نصب‌ها و لایسنس‌های صادرشده به‌صورت خودکار ابطال یا حذف نمی‌شوند و وضعیت مستقل دارند.</li>
              <li>این تغییر از مسیر تأیید و Audit رسمی سامانه (D-109) انجام می‌شود.</li>
            </ul>
          ) : (
            <ul className="list-disc space-y-1 ps-5 leading-6">
              <li>وضعیت رکورد مشتری به <b>فعال</b> بازمی‌گردد تا شروع راه‌اندازی یا عملیات تجاری مجاز دوباره فعال شود.</li>
              <li>تغییر وضعیت نصب‌ها یا لایسنس‌ها به‌صورت جداگانه مدیریت می‌شود.</li>
            </ul>
          )}
        </InlineAlert>

        {canReviewApprovals && (
          <div className="space-y-1.5">
            <label htmlFor="customer-status-reason" className="block text-xs font-semibold text-foreground">
              توضیح / دلیل تصمیم (اختیاری — هنگام تأیید نهایی ثبت می‌شود)
            </label>
            <textarea
              id="customer-status-reason"
              rows={2}
              maxLength={500}
              disabled={Boolean(busy) || Boolean(queuedApprovalId)}
              value={reason}
              onChange={event => setReason(event.target.value)}
              placeholder="مثلاً: درخواست رسمی واحد مالی یا تمدید قرارداد"
              className="w-full rounded-md border border-input bg-background px-3 py-2 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring/50"
            />
          </div>
        )}

        {error && (
          <InlineAlert variant="error" title="تکمیل نشد">
            {error}
          </InlineAlert>
        )}

        {queuedApprovalId ? (
          <div className="flex flex-wrap justify-end gap-2">
            <Button type="button" onClick={() => onCompleted('درخواست تغییر وضعیت در صف «درخواست‌های تأیید» ثبت شده است.')}>
              بستن و تازه‌سازی
            </Button>
          </div>
        ) : (
          <div className="flex flex-wrap justify-end gap-2">
            <Button type="button" variant="outline" onClick={onClose} disabled={Boolean(busy)}>
              انصراف
            </Button>
            {canReviewApprovals ? (
              <>
                <Button type="button" variant="outline" onClick={() => void submit('queue')} disabled={Boolean(busy)}>
                  {busy === 'queue' && <LoaderCircle size={15} className="animate-spin" />}
                  ثبت در صف تأیید
                </Button>
                <Button
                  type="button"
                  variant={suspending ? 'destructive' : 'default'}
                  onClick={() => void submit('approve')}
                  disabled={Boolean(busy)}
                >
                  {busy === 'approve' ? <LoaderCircle size={15} className="animate-spin" /> : <ShieldAlert size={15} />}
                  {suspending ? 'ثبت و تأیید تعلیق' : 'ثبت و تأیید فعال‌سازی'}
                </Button>
              </>
            ) : (
              <Button
                type="button"
                variant={suspending ? 'destructive' : 'default'}
                onClick={() => void submit('queue')}
                disabled={Boolean(busy)}
              >
                {busy === 'queue' && <LoaderCircle size={15} className="animate-spin" />}
                ثبت درخواست تغییر وضعیت
              </Button>
            )}
          </div>
        )}
      </div>
    </ModalDialog>
  );
}
