using Domain;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// Configuration of the temporary, Development-only commercial license bypass for the Trade
/// module. Bound from the <see cref="SectionName"/> configuration section.
/// </summary>
/// <remarks>
/// <para>
/// The customer licensing stack (Vendor control-plane, provisioning, runtime enforcement) is
/// still being completed. This switch lets development and testing of the Trade module proceed
/// on <c>Development</c> hosts without a commercial license payload or a persisted company
/// activation, WITHOUT creating fake entitlements, license files or purchase data, and WITHOUT
/// weakening the final licensing contract.
/// </para>
/// <para>
/// The setting is intentionally inert (fail-closed) outside the Development environment: the
/// resolved <see cref="DevelopmentLicenseBypass"/> state is computed from the real host
/// environment, a configuration that turns the flag on anywhere else refuses to start, and no
/// database row, admin panel or API request can influence it at runtime.
/// </para>
/// </remarks>
public sealed class DevelopmentLicenseBypassOptions
{
    public const string SectionName = "DevelopmentLicenseBypass";

    /// <summary>
    /// Development only: lets <see cref="CompanyModuleSubsystems.TradeImport"/> run without the
    /// commercial license + company-activation checks while every other control (authentication,
    /// company/tenant scope, RBAC permissions, CSRF, validation) stays fully enforced.
    /// Default is <see langword="false"/>; any non-Development host with <see langword="true"/>
    /// aborts startup (fail-closed).
    /// </summary>
    public bool EnableTrade { get; set; }
}

/// <summary>
/// Resolved, immutable state of the Development-only Trade commercial license bypass.
/// Computed once, at construction, from the host environment and the bound options:
/// active = the host really runs in Development <em>and</em> the flag is on. There is no
/// runtime input (database, panel, API, header, claim) that can flip the decision.
/// </summary>
/// <remarks>
/// Scope of the bypass when active — and nothing more:
/// <list type="bullet">
/// <item><description>Skips: the commercial license evaluation and the per-company
/// <c>CompanyModuleActivation</c> requirement of the Trade subsystem
/// (<c>TRADE_IMPORT</c> only).</description></item>
/// <item><description>Never skips: authentication, company/tenant scope and data ownership
/// (<c>CompanyAccessService</c>, <c>TrustedTenantResolver</c>), role/operational permissions
/// (RBAC), anti-forgery and API security, data validation and business rules.</description></item>
/// </list>
/// </remarks>
public sealed class DevelopmentLicenseBypass
{
    /// <summary>The one subsystem the bypass may cover; TRADE_IMPORT per D-094/Trade identity.</summary>
    public const string TradeSubsystemCode = CompanyModuleSubsystems.TradeImport;

    /// <summary>Configured flag (true only when the section explicitly enables Trade).</summary>
    public bool EnableTrade { get; }

    /// <summary>
    /// Effective state: <see cref="EnableTrade"/> AND the host environment is Development.
    /// Every consumer must read this property, never the raw configuration.
    /// </summary>
    public bool IsActive { get; }

    public DevelopmentLicenseBypass(
        IHostEnvironment hostEnvironment,
        IOptions<DevelopmentLicenseBypassOptions> options)
    {
        ArgumentNullException.ThrowIfNull(hostEnvironment);
        ArgumentNullException.ThrowIfNull(options);

        EnableTrade = options.Value.EnableTrade;
        var isDevelopment = hostEnvironment.IsDevelopment();

        // Fail-closed: a bypass configured outside Development never starts, instead of
        // silently ignoring the flag (a silently ignored flag hides a dangerous configuration).
        if (EnableTrade && !isDevelopment)
        {
            throw new InvalidOperationException(
                $"{DevelopmentLicenseBypassOptions.SectionName}:{nameof(DevelopmentLicenseBypassOptions.EnableTrade)}=true " +
                "is only allowed while the host runs in the Development environment. " +
                "Remove the setting (or set it to false) before running this environment.");
        }

        IsActive = isDevelopment && EnableTrade;
    }

    /// <summary>
    /// True when the commercial license + company-activation control of the given subsystem is
    /// temporarily skipped on this host. Only <see cref="TradeSubsystemCode"/> can ever match;
    /// every other company module keeps its full, fail-closed enforcement.
    /// </summary>
    public bool IsCommercialControlSkipped(string subsystemCode) =>
        IsActive && string.Equals(subsystemCode, TradeSubsystemCode, StringComparison.Ordinal);
}
