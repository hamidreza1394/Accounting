import { useEffect, useState } from 'react';
import { Alert } from '@/components/ui/Alert';
import { Button } from '@/components/ui/button';
import { ConfirmDialog } from '@/components/ui/ConfirmDialog';
import { mapProformaFailure, type ProformaFieldKey, type TradeFailure } from '../lib/tradeErrors';

type Props = {
  failure: TradeFailure<ProformaFieldKey> | null;
  submitting: boolean;
  /** What saving would do to the other user's change once the user's own values are kept. */
  keptNotice: string;
  /**
   * Re-reads the Proforma without unmounting the form; `discard` also replaces the typed values. Resolves to
   * whether the fresh Proforma can still be saved from this form, and throws the shared `ApiError` on failure.
   */
  onRefresh: (discard: boolean) => Promise<boolean>;
  onRefreshed: () => void;
  onUnauthenticated: (error: unknown) => boolean;
};

/** The refusal of a Proforma save; after a concurrency conflict it offers the same two reloads as `PartyEditor`. */
export function ProformaSaveFailure({ failure, submitting, keptNotice, onRefresh, onRefreshed, onUnauthenticated }: Props) {
  const [refreshing, setRefreshing] = useState(false);
  const [refreshError, setRefreshError] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [discardOpen, setDiscardOpen] = useState(false);

  // A new save retires the messages of the previous reload.
  useEffect(() => {
    if (!submitting) return;
    setNotice(null);
    setRefreshError(null);
  }, [submitting]);

  const refresh = async (discard: boolean) => {
    if (refreshing) return;
    setRefreshing(true);
    setRefreshError(null);
    try {
      const editable = await onRefresh(discard);
      // A Proforma that can no longer be saved is explained by the page itself.
      setNotice(
        !editable
          ? null
          : discard
            ? 'مقادیر تازهٔ ثبت‌شده در سرور نمایش داده شد؛ ویرایش‌های قبلی شما کنار گذاشته شد.'
            : `این پیش‌فاکتور در این فاصله توسط کاربر دیگری تغییر کرده بود. نسخهٔ تازه دریافت شد و مقادیر شما حفظ شده است؛ ${keptNotice}`,
      );
      onRefreshed();
    } catch (cause: unknown) {
      if (onUnauthenticated(cause)) return;
      setRefreshError(mapProformaFailure(cause).message);
    } finally {
      setDiscardOpen(false);
      setRefreshing(false);
    }
  };

  return (
    <>
      {failure ? (
        <Alert
          tone="error"
          action={
            failure.kind === 'concurrency' ? (
              <div className="flex flex-wrap gap-2">
                <Button type="button" variant="outline" size="lg" disabled={submitting || refreshing} onClick={() => void refresh(false)}>
                  {refreshing ? 'در حال دریافت…' : 'دریافت نسخهٔ تازه و حفظ ویرایش‌های من'}
                </Button>
                <Button type="button" variant="outline" size="lg" disabled={submitting || refreshing} onClick={() => setDiscardOpen(true)}>
                  نمایش مقادیر تازه
                </Button>
              </div>
            ) : undefined
          }
        >
          {failure.message}
        </Alert>
      ) : null}
      {refreshError ? <Alert tone="error">{`دریافت نسخهٔ تازه انجام نشد؛ فرم و مقادیر شما حفظ شد. ${refreshError}`}</Alert> : null}
      {notice ? <Alert tone="info">{notice}</Alert> : null}
      <ConfirmDialog
        open={discardOpen}
        title="نمایش مقادیر تازه"
        description="با ادامه، مقادیر واردشدهٔ شما کنار گذاشته می‌شود و فرم با اطلاعات تازهٔ ثبت‌شده در سرور پر می‌شود."
        confirmLabel="کنار گذاشتن ویرایش‌های من"
        cancelLabel="ادامهٔ ویرایش"
        tone="danger"
        busy={refreshing}
        onConfirm={() => refresh(true)}
        onCancel={() => setDiscardOpen(false)}
      />
    </>
  );
}
