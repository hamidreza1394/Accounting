import { createPortal } from 'react-dom';
import { type ReactNode } from 'react';
import { Plus } from 'lucide-react';
import { Button } from './button';
import { FormSection } from './FormSection';

export type QuickCreateProps = {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  title: string;
  canCreate: boolean;
  triggerLabel?: string;
  children: ReactNode;
  onSubmit: () => void | Promise<void>;
  submitting?: boolean;
  submitLabel?: string;
  cancelLabel?: string;
  error?: string | null;
};

export function QuickCreate({
  open,
  onOpenChange,
  title,
  canCreate,
  triggerLabel = 'ایجاد سریع',
  children,
  onSubmit,
  submitting = false,
  submitLabel = 'ایجاد',
  cancelLabel = 'انصراف',
  error = null,
}: QuickCreateProps) {
  if (!canCreate) return null;

  const modal = open
    ? createPortal(
        <div className="fixed inset-0 z-50 flex items-center justify-center bg-night/60 p-4" onMouseDown={(e) => { if (e.target === e.currentTarget) onOpenChange(false); }}>
          <div className="w-full max-w-lg rounded-xl border border-line bg-white p-6 shadow-xl">
            <h2 className="text-lg font-bold text-ink">{title}</h2>
            <div className="mt-4">
              <FormSection title={title}>{children}</FormSection>
            </div>
            {error ? <p className="mt-2 text-sm text-danger" role="alert">{error}</p> : null}
            <div className="mt-6 flex flex-wrap justify-end gap-2">
              <Button type="button" variant="outline" size="lg" onClick={() => onOpenChange(false)} disabled={submitting}>
                {cancelLabel}
              </Button>
              <Button type="button" onClick={() => void onSubmit()} disabled={submitting}>
                {submitting ? 'در حال ذخیره…' : submitLabel}
              </Button>
            </div>
          </div>
        </div>,
        document.body,
      )
    : null;

  return (
    <>
      <Button type="button" variant="outline" size="sm" onClick={() => onOpenChange(true)}>
        <Plus size={14} aria-hidden="true" />
        {triggerLabel}
      </Button>
      {modal}
    </>
  );
}
