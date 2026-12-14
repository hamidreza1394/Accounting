import * as React from 'react';
import { cn } from 'cn';

export const inputClass =
  'h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50 aria-[invalid=true]:border-destructive read-only:bg-muted/50 disabled:opacity-60';
export const textareaClass =
  'min-h-20 w-full rounded-md border border-input bg-background px-3 py-2 outline-none focus-visible:ring-2 focus-visible:ring-ring/50 aria-[invalid=true]:border-destructive disabled:opacity-60';

type VendorFieldProps = {
  id: string;
  label: string;
  /** Shows the visual required marker (CSS, not part of the label text) for required fields. */
  required?: boolean;
  /** Appends «(اختیاری)» to the label text for optional fields. */
  optional?: boolean;
  hint?: React.ReactNode;
  error?: string | undefined;
  className?: string;
  children: React.ReactElement;
};

/**
 * Label + control + hint + inline error for the Vendor business forms. The required marker is drawn by
 * CSS (`.vw-required`) so the accessible label stays the plain field name; the control's own
 * `required` attribute conveys the requirement to assistive technology.
 */
export function VendorField({ id, label, required, optional, hint, error, className, children }: VendorFieldProps) {
  const hintId = hint ? `${id}-hint` : undefined;
  const errorId = error ? `${id}-error` : undefined;
  const describedBy = [errorId, hintId].filter(Boolean).join(' ') || undefined;
  return <div className={cn('grid min-w-0 content-start gap-1.5', className)}>
    <label htmlFor={id} className={cn('text-sm font-medium', required && 'vw-required')}>
      {label}{optional ? ' (اختیاری)' : ''}
    </label>
    {React.cloneElement(children as React.ReactElement<Record<string, unknown>>, {
      id,
      'aria-invalid': error ? true : undefined,
      'aria-describedby': describedBy,
    })}
    {hint && <p id={hintId} className="text-xs leading-6 text-muted-foreground">{hint}</p>}
    {error && <p id={errorId} role="alert" className="text-xs leading-6 text-destructive">{error}</p>}
  </div>;
}

export function FieldGroup({ title, description, children }: { title: string; description?: string; children: React.ReactNode }) {
  return <fieldset className="grid min-w-0 gap-4 rounded-md border border-border p-3 sm:p-4 md:grid-cols-2">
    <legend className="px-1 text-sm font-semibold text-[#193b57]">{title}</legend>
    {description && <p className="text-xs leading-6 text-muted-foreground md:col-span-2">{description}</p>}
    {children}
  </fieldset>;
}
