import {
  AlertTriangle, Ban, BookOpenCheck, Check, CheckCircle2, CircleHelp, LoaderCircle, Package, RefreshCw, Ship, ShoppingCart, Users, Wallet,
  type LucideIcon,
} from 'lucide-react';
import { Button } from '@/components/ui/button';
import { toPersianDigits } from '@/lib/persian';
import { buildSubsystemViews, type SubsystemAvailability, type SubsystemView } from '@/lib/subsystemCatalog';

export type SubsystemPickerState =
  | { kind: 'loading' }
  | { kind: 'error'; message: string; onRetry: () => void }
  | { kind: 'noLicense'; message: string }
  | { kind: 'ready'; licensedCodes: readonly string[] };

type Props = {
  state: SubsystemPickerState;
  selected: readonly string[];
  onChange: (next: string[]) => void;
  disabled?: boolean;
  error?: string | undefined;
  /** Id of the element that names the group (the section heading). */
  labelledBy: string;
};

const availabilityText: Record<SubsystemAvailability, string> = {
  allowed: 'مجاز در لایسنس',
  notLicensed: 'در لایسنس نیست',
  notProvisionable: 'در لایسنس هست؛ در این مرحله قابل راه‌اندازی نیست',
  unknown: 'نامشخص؛ نیازمند به‌روزرسانی پنل',
};

const ICONS: Record<SubsystemView['icon'], LucideIcon> = {
  accounting: BookOpenCheck,
  sales: ShoppingCart,
  inventory: Package,
  treasury: Wallet,
  payroll: Users,
  trade: Ship,
  unknown: CircleHelp,
};

/**
 * Subsystem selection of the provisioning form. Every catalog subsystem is listed with its real state
 * in the selected signed license; only `allowed` entries can be checked. Display never grants anything:
 * the server re-validates the request against the signed license.
 */
export function SubsystemPicker({ state, selected, onChange, disabled = false, error, labelledBy }: Props) {
  if (state.kind === 'loading') {
    return <p role="status" className="flex items-center gap-2 text-sm text-muted-foreground">
      <LoaderCircle className="size-4 animate-spin" aria-hidden="true" /> در حال دریافت زیرسیستم‌های لایسنس…
    </p>;
  }
  if (state.kind === 'error') {
    return <div role="alert" className="flex flex-wrap items-center gap-3 text-sm text-destructive">
      <span className="flex items-center gap-2"><AlertTriangle className="size-4 shrink-0" aria-hidden="true" />{state.message}</span>
      <Button type="button" size="sm" variant="outline" onClick={state.onRetry}><RefreshCw className="size-3.5" aria-hidden="true" /> تلاش دوباره</Button>
    </div>;
  }
  if (state.kind === 'noLicense') {
    return <p className="text-sm leading-6 text-muted-foreground">{state.message}</p>;
  }

  const views = buildSubsystemViews(state.licensedCodes);
  const allowed = views.filter(view => view.availability === 'allowed').map(view => view.code);
  const chosen = new Set(selected);
  const selectedCount = allowed.filter(code => chosen.has(code)).length;
  const blockedCount = views.length - allowed.length;
  const errorId = error ? `${labelledBy}-error` : undefined;

  function toggle(code: string, checked: boolean) {
    onChange(checked ? [...new Set([...selected, code])] : selected.filter(item => item !== code));
  }

  return <div role="group" aria-labelledby={labelledBy} aria-describedby={errorId} className="space-y-3">
    <div className="flex flex-wrap items-center justify-between gap-2">
      <p className="text-xs text-muted-foreground" aria-live="polite">
        مجاز: <strong className="tabular-nums">{toPersianDigits(allowed.length)}</strong>
        {' · '}انتخاب‌شده: <strong className="tabular-nums">{toPersianDigits(selectedCount)}</strong>
        {' · '}غیرقابل انتخاب: <strong className="tabular-nums">{toPersianDigits(blockedCount)}</strong>
      </p>
      <div className="flex gap-2">
        <Button type="button" size="sm" variant="outline" disabled={disabled || allowed.length === 0 || selectedCount === allowed.length}
          onClick={() => onChange(allowed)}>انتخاب همهٔ موارد مجاز</Button>
        <Button type="button" size="sm" variant="outline" disabled={disabled || selectedCount === 0}
          onClick={() => onChange([])}>لغو انتخاب همه</Button>
      </div>
    </div>
    <ul className="grid gap-3 sm:grid-cols-2 lg:grid-cols-3">
      {views.map(view => {
        const selectable = view.availability === 'allowed';
        const inputId = `subsystem-${view.code}`;
        const stateId = `${inputId}-state`;
        const nameId = `${inputId}-name`;
        const isChecked = selectable && chosen.has(view.code);
        const Icon = ICONS[view.icon];
        return <li key={view.code}>
          <label htmlFor={inputId} data-availability={view.availability} data-selected={isChecked || undefined}
            className="fn-subsystem-card">
            <input id={inputId} type="checkbox" className="peer sr-only"
              checked={isChecked}
              disabled={disabled || !selectable}
              aria-labelledby={nameId}
              aria-describedby={selectable && errorId ? `${stateId} ${errorId}` : stateId}
              aria-invalid={selectable && Boolean(error) || undefined}
              onChange={event => toggle(view.code, event.target.checked)} />
            <span className="fn-subsystem-icon" aria-hidden="true"><Icon className="size-5" /></span>
            <span className="min-w-0 flex-1">
              <span id={nameId} className="block font-semibold">{view.label}</span>
              <span className="block text-xs leading-5 text-muted-foreground">{view.description}</span>
              <span id={stateId} className="fn-subsystem-state">
                {view.availability === 'allowed' ? <CheckCircle2 className="size-3.5" aria-hidden="true" />
                  : view.availability === 'unknown' ? <AlertTriangle className="size-3.5" aria-hidden="true" />
                    : <Ban className="size-3.5" aria-hidden="true" />}
                {availabilityText[view.availability]}
              </span>
            </span>
            <span className="fn-subsystem-check" aria-hidden="true">{isChecked ? <Check className="size-3.5 stroke-[3]" /> : null}</span>
          </label>
        </li>;
      })}
    </ul>
    {error ? <p id={errorId} role="alert" className="text-xs font-semibold text-destructive">{error}</p> : null}
  </div>;
}
