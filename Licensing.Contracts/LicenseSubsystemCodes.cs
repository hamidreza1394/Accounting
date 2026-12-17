namespace Faranou.Licensing.Contracts;

/// <summary>
/// Stable subsystem identifiers. Payload v1 retains its installation-wide allowlist; payload v2
/// uses company-scoped modules and additionally recognizes the approved Trade code.
/// </summary>
/// <remarks>
/// <c>finance</c> is the reserved v1 code of the accounting subsystem (docs/SUBSYSTEM_CATALOG.md);
/// the Vendor form labels it «حسابداری (Accounting)» while the wire code stays <c>finance</c> so
/// already-signed envelopes, permission prefixes (<c>finance.*</c>) and the customer provisioning
/// catalog keep working without a data migration. <c>payroll</c> is the additive payroll code.
/// </remarks>
public static class LicenseSubsystemCodes
{
        public const string Finance = "finance";
        public const string Sales = "sales";
        public const string Inventory = "inventory";
        public const string Treasury = "treasury";
        public const string Payroll = "payroll";
        public const string TradeImport = "TRADE_IMPORT";

        public static bool IsAllowed(string? code)
                => code is Finance or Sales or Inventory or Treasury or Payroll;

        /// <summary>
        /// Codes a provisioning package may carry today. Payroll is licensable (see
        /// <see cref="IsAllowed"/>) but its customer-side activation does not exist yet, so packages
        /// must reject it instead of reporting an applied provisioning that never activates the
        /// subsystem. TRADE_IMPORT is a company-level entitlement (D-059 and the v2/v3 license
        /// contracts — NOT the D-094 Trade migration policy) and is never a package subsystem: its
        /// activation path is per-company module activation, not the installation package.
        /// </summary>
        public static bool IsProvisioningReady(string? code)
                => code is Finance or Sales or Inventory or Treasury;

        public static bool IsAllowedCompanyModule(string? code)
                => IsAllowed(code) || string.Equals(code, TradeImport, StringComparison.Ordinal);
}
