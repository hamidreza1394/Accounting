/**
 * UI catalog of commercial subsystem codes. It mirrors `Licensing.Contracts/LicenseSubsystemCodes.cs`
 * (a test fails if the two drift) and only adds Persian presentation. It grants nothing: what a
 * customer may receive comes from the signed license returned by the server, and the server
 * re-validates every requested code (`VendorProvisioningLicenseResolver`).
 *
 * Owner decision (2026-12-06): the commercial accounting subsystem is `accounting` (حسابداری) and
 * payroll is `payroll` (حقوق و دستمزد). The historic `finance` code stays visible only as a
 * read-only legacy entry for licenses that still carry it — it is never offered for new selections
 * and the accompanying migration backfills stored metadata to `accounting`.
 */

export type SubsystemIcon = 'accounting' | 'sales' | 'inventory' | 'treasury' | 'payroll' | 'trade';

export type SubsystemCatalogEntry = {
  code: string;
  label: string;
  description: string;
  icon: SubsystemIcon;
  /**
   * Whether the installation-wide provisioning package accepts the code today
   * (`LicenseSubsystemCodes.IsAllowed`). Company-scoped modules such as TRADE_IMPORT are licensed
   * per company and cannot be put in a provisioning package yet.
   */
  provisionable: boolean;
  /** Legacy code: never selectable for a new purchase; shown read-only when a license still carries it. */
  legacy?: boolean;
};

export const SUBSYSTEM_CATALOG: readonly SubsystemCatalogEntry[] = [
  { code: 'accounting', label: 'حسابداری', description: 'دفاتر، اسناد حسابداری و گزارش‌های مالی', icon: 'accounting', provisionable: true },
  { code: 'inventory', label: 'انبار', description: 'کالا، انبارها و گردش موجودی', icon: 'inventory', provisionable: true },
  { code: 'sales', label: 'فروش', description: 'مشتریان، پیش‌فاکتور و فاکتور فروش', icon: 'sales', provisionable: true },
  { code: 'treasury', label: 'خزانه‌داری', description: 'دریافت، پرداخت، بانک و صندوق', icon: 'treasury', provisionable: true },
  { code: 'payroll', label: 'حقوق و دستمزد', description: 'حقوق، مانده‌ها و لیست بیمه', icon: 'payroll', provisionable: true },
  {
    code: 'TRADE_IMPORT',
    label: 'بازرگانی خارجی',
    description: 'پرونده‌های واردات و بازرگانی خارجی (در مدل شرکت‌محور v2 مجوزدهی می‌شود)',
    icon: 'trade',
    provisionable: false,
  },
  {
    code: 'finance',
    label: 'حسابداری (کد قدیمی finance)',
    description: 'کد قدیمی زیرسیستم حسابداری؛ در داده‌های قبلی دیده می‌شود و برای خرید جدید ارائه نمی‌شود.',
    icon: 'accounting',
    provisionable: true,
    legacy: true,
  },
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
  legacy?: boolean;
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
    ...(entry.legacy ? { legacy: true } : {}),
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

/**
 * Codes of the license the user may select. Legacy codes stay selectable here: provisioning must
 * remain able to install a legacy license that still carries `finance`. New purchases never offer
 * legacy codes (the license form draws from its own purchase list instead).
 */
export function selectableSubsystemCodes(licensedCodes: readonly string[]): string[] {
  return buildSubsystemViews(licensedCodes)
    .filter(view => view.availability === 'allowed')
    .map(view => view.code);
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
 * explicit, sorted selection. Legacy codes count towards the whole-license comparison so a
 * legacy-only license keeps its "everything" semantics.
 */
export function subsystemsRequestValue(selected: readonly string[], licensedCodes: readonly string[]): string[] | null {
  const licensed = new Set(licensedCodes);
  const chosen = new Set(selected);
  const coversWholeLicense = licensed.size > 0 && licensed.size === chosen.size && [...licensed].every(code => chosen.has(code));
  return coversWholeLicense ? null : [...chosen].sort();
}
