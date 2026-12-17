/**
 * UI catalog of commercial subsystem codes. It mirrors `Licensing.Contracts/LicenseSubsystemCodes.cs`
 * (a test fails if the two drift) and only adds Persian presentation. It grants nothing: what a
 * customer may receive comes from the signed license returned by the server, and the server
 * re-validates every requested code (`VendorProvisioningLicenseResolver`).
 */

export type SubsystemIcon = 'finance' | 'sales' | 'inventory' | 'treasury' | 'trade';

export type SubsystemCatalogEntry = {
  code: string;
  label: string;
  description: string;
  icon: SubsystemIcon;
  /**
   * Whether the installation-wide provisioning package accepts the code today
   * (`LicenseSubsystemCodes.IsProvisioningReady`). TRADE_IMPORT is a company-level entitlement
   * (D-059 and the v2/v3 license contracts — not the D-094 Trade migration policy) and
   * payroll has no customer-side activation yet: both are licensable but cannot be put in a
   * provisioning package yet.
   */
  provisionable: boolean;
};

export const SUBSYSTEM_CATALOG: readonly SubsystemCatalogEntry[] = [
  { code: 'finance', label: 'مالی', description: 'دفاتر، اسناد حسابداری و گزارش‌های مالی (کد wire: finance — Accounting)', icon: 'finance', provisionable: true },
  { code: 'sales', label: 'فروش', description: 'مشتریان، پیش‌فاکتور و فاکتور فروش', icon: 'sales', provisionable: true },
  { code: 'inventory', label: 'انبار', description: 'کالا، انبارها و گردش موجودی', icon: 'inventory', provisionable: true },
  { code: 'treasury', label: 'خزانه‌داری', description: 'دریافت، پرداخت، بانک و صندوق', icon: 'treasury', provisionable: true },
  { code: 'payroll', label: 'حقوق و دستمزد', description: 'حقوق، دستمزد، بیمه و مالیات حقوق (فعال‌سازی سمت مشتری هنوز در دسترس نیست)', icon: 'finance', provisionable: false },
  { code: 'TRADE_IMPORT', label: 'واردات بازرگانی', description: 'پرونده‌های واردات و بازرگانی خارجی (اشتراک سطح شرکت خریدار، D-059)', icon: 'trade', provisionable: false },
];

export function findSubsystem(code: string): SubsystemCatalogEntry | undefined {
  return SUBSYSTEM_CATALOG.find(entry => entry.code === code);
}

export function subsystemLabel(code: string): string {
  return findSubsystem(code)?.label ?? code;
}

export type SubsystemAvailability =
  /** In the signed license and accepted by provisioning: selectable. */
  | 'allowed'
  /** Known code that the selected license does not contain. */
  | 'notLicensed'
  /** In the license and known, but not accepted by the provisioning package yet. */
  | 'notProvisionable'
  /** In the license but unknown to this UI version: shown with a warning, never selectable. */
  | 'unknown';

export type SubsystemView = {
  code: string;
  label: string;
  description: string;
  icon: SubsystemIcon | 'unknown';
  availability: SubsystemAvailability;
};

/**
 * Every catalog subsystem plus any license code the catalog does not know, each with its state.
 * Codes are never silently dropped. Order: catalog order, then unknown codes in license order.
 */
export function buildSubsystemViews(licensedCodes: readonly string[]): SubsystemView[] {
  const licensed = new Set(licensedCodes);
  const views: SubsystemView[] = SUBSYSTEM_CATALOG.map(entry => ({
    code: entry.code,
    label: entry.label,
    description: entry.description,
    icon: entry.icon,
    availability: !licensed.has(entry.code) ? 'notLicensed' : entry.provisionable ? 'allowed' : 'notProvisionable',
  }));
  const seen = new Set<string>();
  for (const code of licensedCodes) {
    if (findSubsystem(code) || seen.has(code)) continue;
    seen.add(code);
    views.push({
      code,
      label: code,
      description: 'این کد در این نسخهٔ پنل شناخته نمی‌شود؛ تا به‌روزرسانی پنل قابل انتخاب نیست.',
      icon: 'unknown',
      availability: 'unknown',
    });
  }
  return views;
}

/** Codes of the license the user may select. */
export function selectableSubsystemCodes(licensedCodes: readonly string[]): string[] {
  return buildSubsystemViews(licensedCodes).filter(view => view.availability === 'allowed').map(view => view.code);
}

/**
 * Keeps a previous selection across a reload of the same license: drops codes that are no longer
 * selectable, keeps the rest. An empty result means nothing previously chosen is still valid.
 */
export function reconcileSubsystemSelection(previous: readonly string[], licensedCodes: readonly string[]): string[] {
  const selectable = new Set(selectableSubsystemCodes(licensedCodes));
  return previous.filter(code => selectable.has(code));
}

/**
 * The `subsystems` field of the create request: `null` means "every entitlement of the signed
 * license" and is sent only when the license has nothing besides the selected codes; otherwise the
 * explicit, sorted selection.
 */
export function subsystemsRequestValue(selected: readonly string[], licensedCodes: readonly string[]): string[] | null {
  const licensed = new Set(licensedCodes);
  const chosen = new Set(selected);
  const coversWholeLicense = licensed.size > 0 && licensed.size === chosen.size && [...licensed].every(code => chosen.has(code));
  return coversWholeLicense ? null : [...chosen].sort();
}
