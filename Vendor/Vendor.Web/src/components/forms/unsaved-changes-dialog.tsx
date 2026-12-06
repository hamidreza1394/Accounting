import { useCallback, useState, type ReactNode } from 'react';
import { Button } from '@/components/ui/button';
import { ModalDialog } from '@/components/ui/form-primitives';
import { hasUnsavedChanges } from '@/lib/unsavedChanges';

export const UNSAVED_STEP_MESSAGE =
  'تغییرات ذخیره‌نشده‌ای در فرم این مراحل دارید. مقادیر فرم هنگام جابه‌جایی میان مراحل حفظ می‌شود، اما در سرور ذخیره نمی‌شود. آیا ادامه می‌دهید؟';

/** For forms whose edits are NOT retained across step changes (edit-mode forms, step 6+): honest wording. */
export const UNSAVED_STEP_LOSS_MESSAGE =
  'تغییرات ذخیره‌نشده‌ای دارید. این مقادیر هنگام جابه‌جایی میان مراحل حفظ نمی‌شوند و با بازگشت از بین می‌روند. آیا مطمئنید؟';

export const UNSAVED_LEAVE_MESSAGE =
  'تغییرات ذخیره‌نشده‌ای دارید. با ترک این بخش، مقادیری که ذخیره نکرده‌اید از بین می‌رود. آیا مطمئنید؟';

type UnsavedChangesDialogProps = {
  open: boolean;
  message?: ReactNode;
  confirmLabel?: string;
  onConfirm: () => void;
  onCancel: () => void;
};

/**
 * Confirmation dialog of the Unsaved Changes Guard (PR-C). RTL Persian, two clear actions:
 * staying is the safe default and never discards anything.
 */
export function UnsavedChangesDialog({ open, message, confirmLabel, onConfirm, onCancel }: UnsavedChangesDialogProps) {
  return (
    <ModalDialog
      open={open}
      onClose={onCancel}
      title="تغییرات ذخیره‌نشده"
      {...(typeof message === 'string' ? { description: message } : {})}
    >
      {typeof message === 'string' ? null : message}
      <div className="flex flex-wrap justify-end gap-2">
        <Button type="button" variant="outline" data-autofocus onClick={onCancel}>ماندن و بررسی</Button>
        <Button type="button" variant="destructive" onClick={onConfirm}>{confirmLabel ?? 'ادامه با وجود تغییرات ذخیره‌نشده'}</Button>
      </div>
    </ModalDialog>
  );
}

type UnsavedNavigationGuard = {
  /** Runs `action` immediately when clean; otherwise opens the dialog first. */
  guard: (action: () => void, message?: string) => void;
  pending: boolean;
  /** Message of the pending confirmation (empty when nothing is pending). */
  message: string;
  confirm: () => void;
  cancel: () => void;
};

/**
 * Keeps one pending navigation action behind the Unsaved Changes Dialog. Hosts (the setup
 * wizard's step controls, the App section switcher) wrap every internal navigation with
 * `guard`; the aggregate comes from the shared `unsavedChanges` registry, so retained
 * wizard drafts count as unsaved even after their form unmounted.
 */
// While a confirmed action runs, nested guards (e.g. the wizard approved the leave and the
// host's own guard wraps the same navigation) must not ask a second time. Synchronous scope.
let approvedDepth = 0;

export function useUnsavedNavigationGuard(): UnsavedNavigationGuard {
  const [pending, setPending] = useState<{ action: () => void; message: string } | null>(null);

  const guard = useCallback((action: () => void, message?: string) => {
    if (approvedDepth > 0 || !hasUnsavedChanges()) {
      action();
      return;
    }
    setPending({ action, message: message ?? UNSAVED_LEAVE_MESSAGE });
  }, []);

  const confirm = useCallback(() => {
    const current = pending;
    setPending(null);
    if (!current) return;
    approvedDepth += 1;
    try {
      current.action();
    } finally {
      approvedDepth -= 1;
    }
  }, [pending]);

  const cancel = useCallback(() => setPending(null), []);

  return { guard, pending: pending !== null, message: pending?.message ?? '', confirm, cancel };
}
