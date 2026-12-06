import * as React from 'react';
import {
  AlertCircle,
  AlertTriangle,
  Check,
  CheckCircle2,
  Circle,
  Eye,
  EyeOff,
  Info,
  Loader2,
  X,
} from 'lucide-react';
import { cn } from 'cn';
import { toPersianDigits, type PasswordStrengthAssessment } from '@/lib/persian';

type FormFieldProps = {
  id: string;
  label: string;
  hint?: React.ReactNode;
  error?: string | null | undefined;
  badge?: React.ReactNode;
  required?: boolean;
  children: React.ReactNode;
  className?: string;
};

export function FormField({
  id,
  label,
  hint,
  error,
  badge,
  required,
  children,
  className,
}: FormFieldProps) {
  const hintId = hint ? `${id}-hint` : undefined;
  const errorId = error ? `${id}-error` : undefined;
  const describedBy = [errorId, hintId].filter(Boolean).join(' ') || undefined;

  return (
    <div className={cn('fn-field min-w-0', className)}>
      <div className="fn-field-header">
        <label htmlFor={id} id={`${id}-label`} className="fn-label">
          <span>{label}</span>
          {required ? (
            <span className="fn-required-dot" aria-hidden="true">
              *
            </span>
          ) : null}
        </label>
        {badge ? <div className="fn-field-badge">{badge}</div> : null}
      </div>

      {React.isValidElement(children)
        ? React.cloneElement(children as React.ReactElement<Record<string, unknown>>, {
            id,
            'aria-invalid': Boolean(error) || undefined,
            'aria-describedby': describedBy,
          })
        : children}

      {error ? (
        <p id={errorId} className="fn-field-error" role="alert">
          <AlertCircle className="size-3.5 shrink-0" aria-hidden="true" />
          <span>{error}</span>
        </p>
      ) : hint ? (
        <p id={hintId} className="fn-field-hint">
          {hint}
        </p>
      ) : null}
    </div>
  );
}

export const TextInput = React.forwardRef<
  HTMLInputElement,
  React.ComponentProps<'input'>
>(function TextInput({ className, ...props }, ref) {
  return (
    <input
      ref={ref}
      data-slot="input"
      className={cn('fn-input', className)}
      {...props}
    />
  );
});

type PasswordInputProps = Omit<React.ComponentProps<'input'>, 'type'> & {
  visible?: boolean;
  onVisibleChange?: (visible: boolean) => void;
  toggleLabelShow?: string;
  toggleLabelHide?: string;
};

export const PasswordInput = React.forwardRef<HTMLInputElement, PasswordInputProps>(
  function PasswordInput(
    {
      className,
      visible,
      onVisibleChange,
      toggleLabelShow = 'نمایش رمز عبور',
      toggleLabelHide = 'پنهان کردن رمز عبور',
      disabled,
      ...props
    },
    ref,
  ) {
    const [internalVisible, setInternalVisible] = React.useState(false);
    const isShown = visible ?? internalVisible;
    const toggle = () => {
      const next = !isShown;
      setInternalVisible(next);
      onVisibleChange?.(next);
    };

    return (
      <div className="fn-password-wrap">
        <input
          ref={ref}
          data-slot="password-input"
          type={isShown ? 'text' : 'password'}
          dir="ltr"
          disabled={disabled}
          className={cn('fn-input fn-input-password', className)}
          {...props}
        />
        <button
          type="button"
          className="fn-password-toggle"
          onClick={toggle}
          disabled={disabled}
          aria-label={isShown ? toggleLabelHide : toggleLabelShow}
          aria-pressed={isShown}
        >
          {isShown ? (
            <>
              <EyeOff className="size-4" aria-hidden="true" />
              <span>پنهان</span>
            </>
          ) : (
            <>
              <Eye className="size-4" aria-hidden="true" />
              <span>نمایش</span>
            </>
          )}
        </button>
      </div>
    );
  },
);

type CheckboxFieldProps = {
  id: string;
  checked: boolean;
  onCheckedChange: (checked: boolean) => void;
  label: React.ReactNode;
  description?: React.ReactNode;
  disabled?: boolean;
  className?: string;
};

export function CheckboxField({
  id,
  checked,
  onCheckedChange,
  label,
  description,
  disabled,
  className,
}: CheckboxFieldProps) {
  return (
    <label
      htmlFor={id}
      className={cn(
        'fn-checkbox-row',
        checked && 'fn-checkbox-row-checked',
        disabled && 'opacity-60 cursor-not-allowed',
        className,
      )}
    >
      <span className="fn-checkbox-control">
        <input
          id={id}
          type="checkbox"
          checked={checked}
          disabled={disabled}
          onChange={event => onCheckedChange(event.target.checked)}
          className="peer sr-only"
        />
        <span className="fn-checkbox-box" aria-hidden="true">
          {checked ? <Check className="size-3.5 stroke-[3]" /> : null}
        </span>
      </span>
      <span className="min-w-0 flex-1">
        <span className="fn-checkbox-title">{label}</span>
        {description ? <span className="fn-checkbox-desc">{description}</span> : null}
      </span>
    </label>
  );
}

export type AlertVariant = 'error' | 'warning' | 'success' | 'info';

type InlineAlertProps = {
  variant: AlertVariant;
  title?: string | undefined;
  children: React.ReactNode;
  action?: React.ReactNode | undefined;
  className?: string | undefined;
};

export function InlineAlert({ variant, title, children, action, className }: InlineAlertProps) {
  const Icon =
    variant === 'error'
      ? AlertCircle
      : variant === 'warning'
        ? AlertTriangle
        : variant === 'success'
          ? CheckCircle2
          : Info;
  const role = variant === 'error' || variant === 'warning' ? 'alert' : 'status';

  return (
    <div
      role={role}
      aria-live={role === 'alert' ? 'assertive' : 'polite'}
      className={cn('fn-alert', `fn-alert-${variant}`, className)}
    >
      <Icon className="fn-alert-icon size-4 shrink-0" aria-hidden="true" />
      <div className="min-w-0 flex-1">
        {title ? <strong className="fn-alert-title">{title}</strong> : null}
        <div className="fn-alert-body">{children}</div>
        {action ? <div className="mt-2.5">{action}</div> : null}
      </div>
    </div>
  );
}

export function PasswordStrengthMeter({
  assessment,
}: {
  assessment: PasswordStrengthAssessment;
}) {
  return (
    <div className="fn-strength-box" aria-live="polite">
      <div className="fn-strength-head">
        <span>ارزیابی استحکام گذرواژه</span>
        <strong className={cn('fn-strength-badge', `fn-strength-${assessment.tone}`)}>
          {assessment.levelLabel}
        </strong>
      </div>
      <div
        className="fn-strength-bars"
        role="progressbar"
        aria-label="استحکام گذرواژه"
        aria-valuemin={0}
        aria-valuemax={5}
        aria-valuenow={assessment.score}
      >
        {[1, 2, 3, 4, 5].map(segment => (
          <span
            key={segment}
            className={cn(
              'fn-strength-bar',
              assessment.score >= segment && `fn-strength-bar-active-${assessment.tone}`,
            )}
          />
        ))}
      </div>
      <ul className="fn-req-list">
        {assessment.requirements.map(req => (
          <li key={req.key} className={cn('fn-req-item', req.met && 'fn-req-item-met')}>
            {req.met ? (
              <CheckCircle2 className="size-3.5 shrink-0 text-[#146c43]" aria-hidden="true" />
            ) : (
              <Circle className="size-3.5 shrink-0 text-slate-400" aria-hidden="true" />
            )}
            <span>{req.label}</span>
          </li>
        ))}
      </ul>
    </div>
  );
}

export type WizardStepItem = {
  step: number;
  title: string;
  subtitle: string;
};

export function WizardStepper({
  steps,
  currentStep,
}: {
  steps: readonly WizardStepItem[];
  currentStep: number;
}) {
  return (
    <nav aria-label="مراحل راه‌اندازی مدیر مرکزی" className="fn-stepper-nav">
      <ol className="fn-stepper-list">
        {steps.map(item => {
          const completed = item.step < currentStep;
          const active = item.step === currentStep;
          return (
            <li
              key={item.step}
              aria-current={active ? 'step' : undefined}
              className={cn(
                'fn-step-item',
                completed && 'fn-step-completed',
                active && 'fn-step-active',
              )}
            >
              <span className="fn-step-badge" aria-hidden="true">
                {completed ? <Check className="size-3.5 stroke-[2.75]" /> : toPersianDigits(item.step)}
              </span>
              <span className="min-w-0">
                <strong className="fn-step-title">{item.title}</strong>
                <small className="fn-step-subtitle">{item.subtitle}</small>
              </span>
            </li>
          );
        })}
      </ol>
    </nav>
  );
}

export type ProvisioningStageView = {
  key: string;
  title: string;
  detail: string;
  status: 'pending' | 'running' | 'completed' | 'failed';
};

export function ProvisioningStageList({
  stages,
}: {
  stages: readonly ProvisioningStageView[];
}) {
  const completedCount = stages.filter(stage => stage.status === 'completed').length;
  const percent = Math.round((completedCount / Math.max(stages.length, 1)) * 100);

  return (
    <div className="space-y-4">
      <div className="space-y-1.5">
        <div className="flex items-center justify-between text-xs font-semibold text-slate-600">
          <span>پیشرفت عملیات سمت سرور</span>
          <span className="tabular-nums">{toPersianDigits(percent)}٪</span>
        </div>
        <div
          className="h-2 w-full overflow-hidden rounded-full bg-slate-200"
          role="progressbar"
          aria-label="پیشرفت نهایی‌سازی حساب مدیر مرکزی"
          aria-valuemin={0}
          aria-valuemax={100}
          aria-valuenow={percent}
        >
          <div
            className="h-full rounded-full bg-[#163554] transition-all duration-300"
            style={{ width: `${percent}%` }}
          />
        </div>
      </div>

      <ol className="fn-stage-list" aria-live="polite">
        {stages.map(stage => (
          <li
            key={stage.key}
            className={cn('fn-stage-item', `fn-stage-${stage.status}`)}
          >
            <span className="fn-stage-icon" aria-hidden="true">
              {stage.status === 'completed' ? (
                <CheckCircle2 className="size-4 text-[#146c43]" />
              ) : stage.status === 'running' ? (
                <Loader2 className="size-4 animate-spin text-[#163554]" />
              ) : stage.status === 'failed' ? (
                <AlertCircle className="size-4 text-[#b42318]" />
              ) : (
                <Circle className="size-4 text-slate-400" />
              )}
            </span>
            <div className="min-w-0 flex-1">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <strong className="text-xs font-bold text-slate-900">{stage.title}</strong>
                <span className="fn-stage-pill">
                  {stage.status === 'completed'
                    ? 'تکمیل شد'
                    : stage.status === 'running'
                      ? 'در حال اجرا در سرور…'
                      : stage.status === 'failed'
                        ? 'متوقف شد'
                        : 'در نوبت'}
                </span>
              </div>
              <p className="mt-1 text-xs leading-6 text-slate-600">{stage.detail}</p>
            </div>
          </li>
        ))}
      </ol>
    </div>
  );
}

const FOCUSABLE_SELECTOR =
  'a[href], button:not([disabled]), input:not([disabled]):not([type="hidden"]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

function focusableIn(root: HTMLElement | null): HTMLElement[] {
  if (!root) return [];
  return Array.from(root.querySelectorAll<HTMLElement>(FOCUSABLE_SELECTOR));
}

type ModalDialogProps = {
  open: boolean;
  onClose: () => void;
  title: string;
  description?: string;
  panelClassName?: string;
  children: React.ReactNode;
};

export function ModalDialog({
  open,
  onClose,
  title,
  description,
  panelClassName,
  children,
}: ModalDialogProps) {
  const titleId = React.useId();
  const descId = React.useId();
  const panelRef = React.useRef<HTMLDivElement | null>(null);

  // Focus management (a11y): move focus into the dialog on open (preferring `[data-autofocus]`),
  // and restore it to the previously focused control when the dialog closes.
  React.useEffect(() => {
    if (!open) return undefined;
    const previous = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const panel = panelRef.current;
    const initial = panel?.querySelector<HTMLElement>('[data-autofocus]') ?? focusableIn(panel)[0] ?? panel;
    initial?.focus();
    return () => {
      if (previous?.isConnected) previous.focus();
    };
  }, [open]);

  React.useEffect(() => {
    if (!open) return undefined;
    const onKeyDown = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        onClose();
        return;
      }
      if (event.key !== 'Tab') return;
      // Focus trap: Tab / Shift+Tab cycle inside the dialog only.
      const panel = panelRef.current;
      const items = focusableIn(panel);
      if (!panel || items.length === 0) {
        event.preventDefault();
        panel?.focus();
        return;
      }
      const first = items[0]!;
      const last = items[items.length - 1]!;
      const active = document.activeElement;
      if (!panel.contains(active)) {
        event.preventDefault();
        (event.shiftKey ? last : first).focus();
      } else if (event.shiftKey && (active === first || active === panel)) {
        event.preventDefault();
        last.focus();
      } else if (!event.shiftKey && active === last) {
        event.preventDefault();
        first.focus();
      }
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [open, onClose]);

  if (!open) return null;

  return (
    <div className="fn-modal-backdrop" role="presentation" onClick={onClose}>
      <div
        ref={panelRef}
        tabIndex={-1}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        aria-describedby={description ? descId : undefined}
        className={cn('fn-modal-panel', panelClassName)}
        onClick={event => event.stopPropagation()}
      >
        <div className="fn-modal-header">
          <div className="min-w-0">
            <h3 id={titleId} className="text-base font-extrabold text-slate-900">
              {title}
            </h3>
            {description ? (
              <p id={descId} className="mt-1 text-xs leading-6 text-slate-600">
                {description}
              </p>
            ) : null}
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="بستن پنجره"
            className="fn-icon-btn"
          >
            <X className="size-4" />
          </button>
        </div>
        <div className="fn-modal-body">{children}</div>
      </div>
    </div>
  );
}
