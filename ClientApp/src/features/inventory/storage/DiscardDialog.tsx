import { ConfirmDialog } from '@/components/ui/ConfirmDialog';

/** Asks before an operation would drop text that was typed but not sent or added. */
export function DiscardDialog({ open, onConfirm, onCancel }: { open: boolean; onConfirm: () => void; onCancel: () => void }) {
  return (
    <ConfirmDialog
      open={open}
      tone="danger"
      title="متن ثبت‌نشده دور ریخته شود؟"
      description="متنی در گفتگو یا یادداشت نوشته‌اید که ارسال یا افزوده نشده است. با ادامه، این متن از بین می‌رود."
      confirmLabel="دور ریختن و ادامه"
      cancelLabel="بازگشت به فرم"
      onConfirm={onConfirm}
      onCancel={onCancel}
    />
  );
}
