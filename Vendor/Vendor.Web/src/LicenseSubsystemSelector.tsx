import { LockKeyhole } from 'lucide-react';
import {
  LICENSE_MODULE_OPTIONS,
  ModuleSelectionPanel,
  type FeatureType,
  type LicenseFeatureOption,
  type LicenseModuleOption,
} from './components/license/ModuleSelectionPanel';

/**
 * Re-exports of the shared license-module catalog. Kept under the historical names so the v1 form
 * and its tests keep importing from this module; the catalog itself lives in one place and is also
 * used by the v2 Company and v3 Subject editors (no duplicated subsystem lists).
 */
export const LICENSE_SUBSYSTEM_OPTIONS = LICENSE_MODULE_OPTIONS;
export type { FeatureType, LicenseFeatureOption, LicenseModuleOption };

type Props = {
  selected: readonly string[];
  onChange: (next: string[]) => void;
  disabled: boolean;
};

const FUTURE_FEATURE_SLOTS = [1, 2, 3] as const;

/**
 * Commercial subsystem selection for a legacy installation-scoped license (v1).
 * Thin wrapper over the shared modern module panel: the same subsystem cards and independent
 * capability presentation that the v2 company editor and the v3 subject editor reuse. The left
 * capability panel is intentionally a non-interactive placeholder: feature entitlements are not
 * part of the v1 license payload and must never be implied by this UI.
 */
export function LicenseSubsystemSelector({ selected, onChange, disabled }: Props) {
  return (
    <ModuleSelectionPanel
      title="انتخاب زیرسیستم‌ها و قابلیت‌ها"
      description="زیرسیستم‌های موردنیاز را انتخاب کنید؛ قابلیت‌های مستقل هر زیرسیستم در پنل مقابل نمایش داده می‌شوند."
      listTitle="زیرسیستم‌ها"
      listHint="زیرسیستم‌های موردنیاز را انتخاب کنید."
      capabilityTitle="قابلیت‌های قابل خرید"
      capabilityHint="قابلیت‌های مستقل، جدا از مجوز زیرسیستم اصلی تعریف می‌شوند."
      selected={selected}
      onChange={onChange}
      disabled={disabled}
      emptyCapabilityTitle="ابتدا یک زیرسیستم را انتخاب کنید"
      emptyCapabilityBody="با انتخاب هر زیرسیستم، جایگاه قابلیت‌های مستقل آن در این بخش نمایش داده می‌شود."
      className="space-y-4 md:col-span-2"
      renderCapabilities={active => (
        <>
          <div className="mb-4 flex flex-wrap items-center justify-between gap-2">
            <div>
              <p className="text-sm font-bold text-foreground">{active.label}</p>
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
          </p>
        </>
      )}
    />
  );
}
