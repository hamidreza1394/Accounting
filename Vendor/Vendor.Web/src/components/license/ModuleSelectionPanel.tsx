import { useId, useState, type ReactNode } from 'react';
import {
  Calculator, Check, LockKeyhole, Package, Ship, ShoppingCart, Users, Wallet,
  type LucideIcon,
} from 'lucide-react';
import { toPersianDigits } from '@/lib/persian';

/**
 * Single source of truth for the six commercial subsystems (D-045 / SUBSYSTEM_CATALOG) and the
 * independent capability catalog shared by the v1, v2 and v3 license editors. The wire code of the
 * accounting subsystem stays `finance` (OD-02) while the UI shows Accounting. This module grants
 * nothing: what a customer may receive comes from the signed license and the server re-validates
 * every requested code.
 */

export type LicenseModuleOption = {
  code: string;
  label: string;
  description: string;
  icon: LucideIcon;
};

export type FeatureType = 'enabled' | 'max_count' | 'enum';

export type LicenseFeatureOption = {
  code: string;
  module: string;
  type: FeatureType;
  label: string;
};

export const LICENSE_MODULE_OPTIONS = [
  { code: 'finance', label: 'حسابداری (Accounting)', description: 'مدیریت اسناد، دفاتر و گزارش‌های مالی', icon: Calculator },
  { code: 'sales', label: 'فروش (Sales)', description: 'مدیریت مشتریان، سفارش‌ها و فاکتورهای فروش', icon: ShoppingCart },
  { code: 'inventory', label: 'انبار (Inventory)', description: 'مدیریت کالا، انبارها و گردش موجودی', icon: Package },
  { code: 'treasury', label: 'خزانه‌داری (Treasury)', description: 'مدیریت دریافت، پرداخت، بانک و صندوق', icon: Wallet },
  { code: 'payroll', label: 'حقوق و دستمزد (Payroll)', description: 'محاسبات حقوق، دستمزد و بیمه', icon: Users },
  { code: 'TRADE_IMPORT', label: 'واردات و بازرگانی خارجی (Trade)', description: 'مدیریت پرونده‌های واردات و بازرگانی خارجی', icon: Ship },
] as const satisfies ReadonlyArray<LicenseModuleOption>;

/** Mirror of the server feature catalog; the server stays authoritative. The reserved `enum` type is not offered. */
export const FEATURE_CATALOG = [
  { code: 'finance.analytic_account_levels', module: 'finance', type: 'max_count', label: 'سطوح حساب تحلیلی' },
  { code: 'finance.cost_centers', module: 'finance', type: 'max_count', label: 'مراکز هزینه' },
  { code: 'finance.budgeting', module: 'finance', type: 'enabled', label: 'بودجه‌بندی' },
  { code: 'inventory.warehouses', module: 'inventory', type: 'max_count', label: 'انبارها' },
  { code: 'sales.pos', module: 'sales', type: 'enabled', label: 'صندوق فروش (POS)' },
] as const satisfies ReadonlyArray<LicenseFeatureOption>;

export function catalogEntry(code: string): LicenseFeatureOption | undefined {
  return FEATURE_CATALOG.find(entry => entry.code === code);
}

/** One independent capability of a Company/Subject as the editors keep it while drafting. */
export type FeatureDraft = { code: string; type: FeatureType; enabled: boolean; maxCount: string; enumValue: string };

export function emptyFeatureDraft(entry: LicenseFeatureOption): FeatureDraft {
  return { code: entry.code, type: entry.type, enabled: true, maxCount: '', enumValue: '' };
}

// -------------------------------------------------------------------------------------------------
// The modern subsystem-card + independent-capability panel. This is the ONLY module selector
// implementation in the license editors: the v1 selector, the v2 company editor and the v3
// subject/company editors all compose it (no second implementation, no duplicated catalogs).
// -------------------------------------------------------------------------------------------------

export type ModuleSelectionPanelProps = {
  /** Section heading (accessible name of the panel). */
  title: string;
  /** Short guidance under the heading. */
  description: string;
  /** Banner heading of the module-card column (e.g. «زیرسیستم‌ها» / «ماژول‌های خریداری‌شده»). */
  listTitle: string;
  /** Banner guidance of the module-card column. */
  listHint?: string;
  /** Heading prefix of the capability column (e.g. «قابلیت‌های قابل خرید»). */
  capabilityTitle: string;
  /** Hint under the capability column heading. */
  capabilityHint?: string;
  selected: readonly string[];
  onChange: (next: string[]) => void;
  disabled: boolean;
  /** Accessible name of each module checkbox. Default: the option label (legacy v1 naming). */
  moduleName?: (option: LicenseModuleOption) => string;
  /** Accessible name of the capability view button. Default: `نمایش قابلیت‌های <label>` (v1). */
  viewName?: (option: LicenseModuleOption) => string;
  /** Returning a reason renders the card disabled with that state text (purchased/available states). */
  unavailableReason?: (option: LicenseModuleOption) => string | null;
  /** Capability-column content for the active (viewed) module. */
  renderCapabilities: (active: LicenseModuleOption) => ReactNode;
  /** Capability-column empty state when no module is selected yet. */
  emptyCapabilityTitle: string;
  emptyCapabilityBody: string;
  /** Count badge text; default counts selected subsystems (v1 wording). */
  countLabel?: (count: number) => string;
  /** Root class; layout (grid span) stays with the caller. */
  className?: string;
};

export function ModuleSelectionPanel({
  title, description, listTitle, listHint, capabilityTitle, capabilityHint,
  selected, onChange, disabled, moduleName, viewName, unavailableReason,
  renderCapabilities, emptyCapabilityTitle, emptyCapabilityBody,
  countLabel, className = 'space-y-4',
}: ModuleSelectionPanelProps) {
  const idPrefix = useId();
  const titleId = `${idPrefix}-module-panel-title`;
  const listTitleId = `${idPrefix}-module-panel-list-title`;
  const capabilityTitleId = `${idPrefix}-module-panel-capability-title`;
  const [activeCode, setActiveCode] = useState<string | null>(selected[0] ?? null);
  const selectedCodes = new Set(selected);
  const activeModule = LICENSE_MODULE_OPTIONS.find(option =>
    option.code === activeCode && selectedCodes.has(option.code)) ??
    LICENSE_MODULE_OPTIONS.find(option => selectedCodes.has(option.code)) ?? null;

  function toggle(code: string, checked: boolean) {
    if (checked) {
      onChange([...new Set([...selected, code])]);
      setActiveCode(code);
      return;
    }
    const next = selected.filter(item => item !== code);
    onChange(next);
    if (activeCode === code) setActiveCode(next[0] ?? null);
  }

  return (
    <section aria-labelledby={titleId} className={className}>
      <header className="flex flex-wrap items-end justify-between gap-3">
        <div className="space-y-1">
          <h3 id={titleId} className="text-base font-bold text-foreground">{title}</h3>
          <p className="text-xs leading-6 text-muted-foreground">{description}</p>
        </div>
        <span className="rounded-full border border-border bg-muted/60 px-3 py-1 text-xs font-semibold text-muted-foreground" aria-live="polite">
          {(countLabel ?? (count => `${toPersianDigits(count)} زیرسیستم انتخاب‌شده`))(selected.length)}
        </span>
      </header>

      <div dir="rtl" className="grid min-w-0 gap-4 lg:grid-cols-12">
        <section aria-labelledby={listTitleId} className="min-w-0 space-y-3 lg:col-span-5">
          <div className="flex min-h-16 items-center justify-between gap-3 rounded-xl bg-primary px-4 py-3 text-primary-foreground shadow-sm">
            <div className="min-w-0">
              <h4 id={listTitleId} className="font-bold">{listTitle}</h4>
              {listHint && <p className="mt-1 text-xs leading-5 text-primary-foreground/80">{listHint}</p>}
            </div>
            <Package className="size-7 shrink-0" aria-hidden="true" />
          </div>

          <ul className="grid gap-2">
            {LICENSE_MODULE_OPTIONS.map(option => {
              const checked = selectedCodes.has(option.code);
              const active = activeModule?.code === option.code;
              const Icon = option.icon;
              const inputId = `${idPrefix}-module-${option.code}`;
              const reason = unavailableReason?.(option) ?? null;
              return (
                <li key={option.code} className="min-w-0">
                  <div className={[
                    'flex min-h-[76px] items-center gap-3 rounded-xl border bg-card p-3 transition-colors',
                    checked ? 'border-primary bg-primary/5 shadow-sm' : 'border-border hover:border-primary/40',
                    active ? 'ring-1 ring-primary/20' : '',
                  ].join(' ')}>
                    <label htmlFor={inputId} className="flex min-w-0 flex-1 cursor-pointer items-center gap-3">
                      <input
                        id={inputId}
                        type="checkbox"
                        aria-label={moduleName ? moduleName(option) : option.label}
                        className="peer sr-only"
                        checked={checked}
                        disabled={disabled || (reason !== null && !checked)}
                        onChange={event => toggle(option.code, event.target.checked)}
                      />
                      <span
                        aria-hidden="true"
                        className="flex size-5 shrink-0 items-center justify-center rounded-md border border-input bg-background text-transparent transition-colors peer-focus-visible:outline-2 peer-focus-visible:outline-offset-2 peer-focus-visible:outline-ring peer-checked:border-primary peer-checked:bg-primary peer-checked:text-primary-foreground"
                      >
                        <Check className="size-3.5 stroke-[3]" />
                      </span>
                      <span className={[
                        'flex size-10 shrink-0 items-center justify-center rounded-lg',
                        checked ? 'bg-primary/10 text-primary' : 'bg-muted text-muted-foreground',
                      ].join(' ')}>
                        <Icon className="size-5" aria-hidden="true" />
                      </span>
                      <span className="min-w-0 flex-1">
                        <span className="block text-sm font-bold leading-6 text-foreground">{option.label}</span>
                        <span className="block text-xs leading-5 text-muted-foreground">{option.description}</span>
                        {reason && <span className="mt-1 block text-xs leading-5 text-amber-700">{reason}</span>}
                      </span>
                    </label>
                    {checked && (
                      <button
                        type="button"
                        className="shrink-0 rounded-lg px-2 py-2 text-xs font-semibold text-primary outline-none transition-colors hover:bg-primary/10 focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed disabled:opacity-50"
                        aria-pressed={active}
                        aria-label={viewName ? viewName(option) : `نمایش قابلیت‌های ${option.label}`}
                        disabled={disabled}
                        onClick={() => setActiveCode(option.code)}
                      >
                        {active ? 'انتخاب‌شده' : 'مشاهده'}
                      </button>
                    )}
                  </div>
                </li>
              );
            })}
          </ul>
        </section>

        <section aria-labelledby={capabilityTitleId} className="min-w-0 space-y-3 lg:col-span-7">
          <div className="flex min-h-16 items-center justify-between gap-3 rounded-xl bg-gradient-to-l from-primary to-primary/85 px-4 py-3 text-primary-foreground shadow-sm">
            <div className="min-w-0">
              <h4 id={capabilityTitleId} className="font-bold">
                {capabilityTitle}{activeModule ? ` ${activeModule.label}` : ''}
              </h4>
              {capabilityHint && <p className="mt-1 text-xs leading-5 text-primary-foreground/80">{capabilityHint}</p>}
            </div>
            <LockKeyhole className="size-7 shrink-0" aria-hidden="true" />
          </div>

          <div className="flex min-h-[440px] flex-col rounded-xl border border-border bg-card p-4 shadow-sm sm:p-5">
            {!activeModule ? (
              <div className="m-auto flex max-w-sm flex-col items-center gap-3 py-10 text-center">
                <span className="flex size-16 items-center justify-center rounded-2xl bg-primary/5 text-primary">
                  <ShoppingCart className="size-8" aria-hidden="true" />
                </span>
                <h5 className="font-bold text-foreground">{emptyCapabilityTitle}</h5>
                <p className="text-sm leading-7 text-muted-foreground">{emptyCapabilityBody}</p>
              </div>
            ) : renderCapabilities(activeModule)}
          </div>
        </section>
      </div>
    </section>
  );
}

// -------------------------------------------------------------------------------------------------
// Real independent-capability controls for the v2/v3 editors. One card per catalog capability of
// the active module: either "add" (available) or its value control (purchased/added). The draft
// shapes and payload builders stay with the editors; this component only renders and reports.
// -------------------------------------------------------------------------------------------------

export type CapabilityControlsProps = {
  activeModule: string;
  features: readonly FeatureDraft[];
  /** 'شرکت ۱' / 'Subject ۱' — used in accessible names so multi-entity panels stay unambiguous. */
  entityLabel: string;
  disabled: boolean;
  onAdd: (code: string) => void;
  onPatch: (code: string, patch: Partial<FeatureDraft>) => void;
  onRemove: (code: string) => void;
};

const capabilityInputClass =
  'h-10 w-full rounded-md border border-input bg-background px-3 outline-none focus-visible:ring-2 focus-visible:ring-ring/50';

export function CapabilityControls({
  activeModule, features, entityLabel, disabled, onAdd, onPatch, onRemove,
}: CapabilityControlsProps) {
  const entries = FEATURE_CATALOG.filter(entry => entry.module === activeModule);
  return (
    <div className="flex flex-1 flex-col">
      <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
        <div>
          <p className="text-sm font-bold text-foreground">قابلیت‌های مستقل این ماژول</p>
          <p className="mt-1 text-xs text-muted-foreground">
            قابلیت‌های مستقل جدا از خودِ ماژول خریداری یا فعال می‌شوند و مالکیتشان فقط برای همین ردیف است.
          </p>
        </div>
      </div>
      {entries.length === 0 ? (
        <p role="status" className="rounded-lg border border-primary/15 bg-primary/5 px-3 py-3 text-xs leading-6 text-muted-foreground">
          قابلیت مستقلی برای این ماژول تعریف نشده است.
        </p>
      ) : (
        <div className="grid flex-1 content-start gap-3 sm:grid-cols-2">
          {entries.map(entry => {
            const added = features.find(feature => feature.code === entry.code);
            return (
              <article key={entry.code} className="flex min-h-28 flex-col justify-between gap-3 rounded-xl border border-input bg-card p-4">
                <div className="flex items-center justify-between gap-2">
                  <span className="text-sm font-semibold text-foreground">{entry.label}</span>
                  <code dir="ltr" className="text-left text-xs text-muted-foreground">{entry.code}</code>
                </div>
                {!added ? (
                  <button
                    type="button"
                    disabled={disabled}
                    aria-label={`افزودن قابلیت ${entry.label} — ${entityLabel}`}
                    className="rounded-lg border border-input px-2 py-2 text-xs font-semibold text-primary outline-none transition-colors hover:bg-primary/10 focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed disabled:opacity-50"
                    onClick={() => onAdd(entry.code)}
                  >
                    افزودن قابلیت
                  </button>
                ) : (
                  <div className="flex flex-wrap items-center gap-2">
                    {entry.type === 'max_count' && (
                      <input
                        type="number"
                        inputMode="numeric"
                        min={1}
                        className={`${capabilityInputClass} max-w-40`}
                        aria-label={`سقف ${entry.label} — ${entityLabel}`}
                        value={added.maxCount}
                        disabled={disabled}
                        onChange={event => onPatch(entry.code, { maxCount: event.target.value })}
                      />
                    )}
                    {entry.type === 'enabled' && (
                      <label className="flex items-center gap-2 text-sm">
                        <input
                          type="checkbox"
                          checked={added.enabled}
                          disabled={disabled}
                          aria-label={`فعال ${entry.label} — ${entityLabel}`}
                          onChange={event => onPatch(entry.code, { enabled: event.target.checked })}
                        />
                        <span>فعال</span>
                      </label>
                    )}
                    <button
                      type="button"
                      disabled={disabled}
                      aria-label={`حذف قابلیت ${entry.label} — ${entityLabel}`}
                      className="rounded-lg border border-input px-2 py-2 text-xs font-semibold text-destructive outline-none transition-colors hover:bg-destructive/10 focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed disabled:opacity-50"
                      onClick={() => onRemove(entry.code)}
                    >
                      حذف
                    </button>
                  </div>
                )}
              </article>
            );
          })}
        </div>
      )}
    </div>
  );
}
