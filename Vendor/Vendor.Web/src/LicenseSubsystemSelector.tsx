import { useId, useState } from 'react';
import {
  Calculator, Check, LockKeyhole, Package, Ship, ShoppingCart, Users, Wallet,
  type LucideIcon,
} from 'lucide-react';
import { toPersianDigits } from '@/lib/persian';

export const LICENSE_SUBSYSTEM_OPTIONS = [
  { code: 'finance', label: 'حسابداری (Accounting)', description: 'مدیریت اسناد، دفاتر و گزارش‌های مالی', icon: Calculator },
  { code: 'sales', label: 'فروش (Sales)', description: 'مدیریت مشتریان، سفارش‌ها و فاکتورهای فروش', icon: ShoppingCart },
  { code: 'inventory', label: 'انبار (Inventory)', description: 'مدیریت کالا، انبارها و گردش موجودی', icon: Package },
  { code: 'treasury', label: 'خزانه‌داری (Treasury)', description: 'مدیریت دریافت، پرداخت، بانک و صندوق', icon: Wallet },
  { code: 'payroll', label: 'حقوق و دستمزد (Payroll)', description: 'محاسبات حقوق، دستمزد و بیمه', icon: Users },
  { code: 'TRADE_IMPORT', label: 'واردات و بازرگانی خارجی (Trade)', description: 'مدیریت پرونده‌های واردات و بازرگانی خارجی', icon: Ship },
] as const satisfies ReadonlyArray<{
  code: string;
  label: string;
  description: string;
  icon: LucideIcon;
}>;

type Props = {
  selected: readonly string[];
  onChange: (next: string[]) => void;
  disabled: boolean;
};

const FUTURE_FEATURE_SLOTS = [1, 2, 3] as const;

/**
 * Commercial subsystem selection for a legacy installation-scoped license.
 * The left panel is intentionally a non-interactive placeholder: feature entitlements
 * are not part of this license payload yet and must never be implied by this UI.
 */
export function LicenseSubsystemSelector({ selected, onChange, disabled }: Props) {
  const idPrefix = useId();
  const titleId = `${idPrefix}-license-subsystem-selector-title`;
  const selectedSubsystemsTitleId = `${idPrefix}-license-selected-subsystems-title`;
  const featuresTitleId = `${idPrefix}-license-subsystem-features-title`;
  const [activeCode, setActiveCode] = useState<string | null>(selected[0] ?? null);
  const selectedCodes = new Set(selected);
  const activeSubsystem = LICENSE_SUBSYSTEM_OPTIONS.find(option =>
    option.code === activeCode && selectedCodes.has(option.code)) ??
    LICENSE_SUBSYSTEM_OPTIONS.find(option => selectedCodes.has(option.code)) ?? null;

  function toggleSubsystem(code: string, checked: boolean) {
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
    <section aria-labelledby={titleId} className="space-y-4 md:col-span-2">
      <header className="flex flex-wrap items-end justify-between gap-3">
        <div className="space-y-1">
          <h3 id={titleId} className="text-base font-bold text-foreground">
            انتخاب زیرسیستم‌ها و قابلیت‌ها
          </h3>
          <p className="text-xs leading-6 text-muted-foreground">
            زیرسیستم‌های موردنیاز را انتخاب کنید؛ قابلیت‌های مستقل هر زیرسیستم در پنل مقابل نمایش داده می‌شوند.
          </p>
        </div>
        <span className="rounded-full border border-border bg-muted/60 px-3 py-1 text-xs font-semibold text-muted-foreground" aria-live="polite">
          {toPersianDigits(selected.length)} زیرسیستم انتخاب‌شده
        </span>
      </header>

      <div dir="rtl" className="grid min-w-0 gap-4 lg:grid-cols-12">
        <section aria-labelledby={selectedSubsystemsTitleId} className="min-w-0 space-y-3 lg:col-span-5">
          <div className="flex min-h-16 items-center justify-between gap-3 rounded-xl bg-primary px-4 py-3 text-primary-foreground shadow-sm">
            <div className="min-w-0">
              <h4 id={selectedSubsystemsTitleId} className="font-bold">زیرسیستم‌ها</h4>
              <p className="mt-1 text-xs leading-5 text-primary-foreground/80">زیرسیستم‌های موردنیاز را انتخاب کنید.</p>
            </div>
            <Package className="size-7 shrink-0" aria-hidden="true" />
          </div>

          <ul className="grid gap-2">
            {LICENSE_SUBSYSTEM_OPTIONS.map(option => {
              const checked = selectedCodes.has(option.code);
              const active = activeSubsystem?.code === option.code;
              const Icon = option.icon;
              const inputId = `${idPrefix}-license-subsystem-${option.code}`;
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
                        aria-label={option.label}
                        className="peer sr-only"
                        checked={checked}
                        disabled={disabled}
                        onChange={event => toggleSubsystem(option.code, event.target.checked)}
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
                      </span>
                    </label>
                    {checked && (
                      <button
                        type="button"
                        className="shrink-0 rounded-lg px-2 py-2 text-xs font-semibold text-primary outline-none transition-colors hover:bg-primary/10 focus-visible:ring-2 focus-visible:ring-ring disabled:cursor-not-allowed disabled:opacity-50"
                        aria-pressed={active}
                        aria-label={`نمایش قابلیت‌های ${option.label}`}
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

        <section aria-labelledby={featuresTitleId} className="min-w-0 space-y-3 lg:col-span-7">
          <div className="flex min-h-16 items-center justify-between gap-3 rounded-xl bg-primary px-4 py-3 text-primary-foreground shadow-sm">
            <div className="min-w-0">
              <h4 id={featuresTitleId} className="font-bold">
                قابلیت‌های قابل خرید{activeSubsystem ? ` ${activeSubsystem.label}` : ''}
              </h4>
              <p className="mt-1 text-xs leading-5 text-primary-foreground/80">
                قابلیت‌های مستقل، جدا از مجوز زیرسیستم اصلی تعریف می‌شوند.
              </p>
            </div>
            <LockKeyhole className="size-7 shrink-0" aria-hidden="true" />
          </div>

          <div className="flex min-h-[440px] flex-col rounded-xl border border-border bg-card p-4 shadow-sm sm:p-5">
            {!activeSubsystem ? (
              <div className="m-auto flex max-w-sm flex-col items-center gap-3 py-10 text-center">
                <span className="flex size-16 items-center justify-center rounded-2xl bg-primary/5 text-primary">
                  <ShoppingCart className="size-8" aria-hidden="true" />
                </span>
                <h5 className="font-bold text-foreground">ابتدا یک زیرسیستم را انتخاب کنید</h5>
                <p className="text-sm leading-7 text-muted-foreground">
                  با انتخاب هر زیرسیستم، جایگاه قابلیت‌های مستقل آن در این بخش نمایش داده می‌شود.
                </p>
              </div>
            ) : (
              <>
                <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <p className="text-sm font-bold text-foreground">{activeSubsystem.label}</p>
                    <p className="mt-1 text-xs text-muted-foreground">جایگاه قابلیت‌های مستقل این زیرسیستم</p>
                  </div>
                  <span className="rounded-full bg-muted px-3 py-1 text-xs font-semibold text-muted-foreground">
                    در حال آماده‌سازی
                  </span>
                </div>
                <div className="grid flex-1 content-start gap-3 sm:grid-cols-2">
                  {FUTURE_FEATURE_SLOTS.map(slot => (
                    <article
                      key={slot}
                      aria-disabled="true"
                      className="flex min-h-28 flex-col justify-between gap-3 rounded-xl border border-dashed border-input bg-muted/25 p-4"
                    >
                      <div className="flex items-center justify-between gap-2">
                        <span className="text-sm font-semibold text-muted-foreground">قابلیت مستقل آینده</span>
                        <LockKeyhole className="size-4 text-muted-foreground" aria-hidden="true" />
                      </div>
                      <p className="text-xs leading-6 text-muted-foreground">
                        پس از پیاده‌سازی، تعریف در کاتالوگ و اتصال قفل لایسنس در این قسمت قرار می‌گیرد.
                      </p>
                    </article>
                  ))}
                </div>
                <p role="status" className="mt-4 rounded-lg border border-primary/15 bg-primary/5 px-3 py-3 text-xs leading-6 text-muted-foreground">
                  این جایگاه‌ها فعلاً نمایشی هستند؛ هیچ قابلیت، هزینه یا مجوز مستقلی به لایسنس اضافه نمی‌شود.
                  {activeSubsystem.code === 'payroll' ? ' (حقوق و دستمزد هنوز آمادهٔ فعال‌سازی در بستهٔ Provisioning نیست.)' : ''}
                  {activeSubsystem.code === 'TRADE_IMPORT' ? ' (واردات و بازرگانی خارجی طبق D-094 فقط در مدل شرکت‌محور قابل اعطاست.)' : ''}
                </p>
              </>
            )}
          </div>
        </section>
      </div>
    </section>
  );
}
