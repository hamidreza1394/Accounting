using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// Options of the temporary, <b>Development-only</b> commercial-license bypass of the Foreign
/// Trade (Trade) module. While the Customer licensing infrastructure (D-060/D-137) is still being
/// completed, this lets Trade development and testing run without a commercial license or a
/// persisted module activation — but never weakens the final licensing contract.
/// </summary>
/// <remarks>
/// <para>
/// The bypass covers <b>only</b> the commercial-license and subsystem-activation controls of the
/// <c>TRADE_IMPORT</c> module. It never bypasses user authentication, role/permission
/// authorization, TenantId/CompanyId ownership, company data isolation, API security controls
/// (anti-forgery, rate limiting) or data/business validation, and it never applies to the admin
/// module-activation mutations (<see cref="Infrastructure.Access.CompanyModuleActivationService.SetModuleActivationAsync"/>).
/// </para>
/// <para>
/// The flag is fail-closed by construction: the runtime service (<see cref="DevelopmentLicenseBypass"/>)
/// reports an active bypass only when the host runs in the Development environment <b>and</b> the
/// flag is explicitly enabled, and the startup validator (<see cref="DevelopmentLicenseBypassOptionsValidator"/>)
/// refuses to start any non-Development host with the flag enabled. No database, admin-panel or
/// API setting can turn the bypass on.
/// </para>
/// </remarks>
public sealed class DevelopmentLicenseBypassOptions
{
    public const string SectionName = "DevelopmentLicenseBypass";
    public const string EnableTradeKeyName = "EnableTrade";

    /// <summary>Default false everywhere. Only meaningful (and only honored) in Development.</summary>
    public bool EnableTrade { get; set; }
}

/// <summary>
/// Runtime guard of the Development-only Trade commercial-license bypass. Fail-closed by
/// construction: the bypass is active only when the host environment is Development
/// <b>and</b> <c>DevelopmentLicenseBypass:EnableTrade</c> is explicitly true. In Production and
/// every other environment the answer is always false, independent of any configuration source.
/// </summary>
public sealed class DevelopmentLicenseBypass(IHostEnvironment environment, IOptions<DevelopmentLicenseBypassOptions> options)
{
    /// <summary>
    /// Value written into <c>CompanyModuleStateItem.Source</c> for the Trade item while the
    /// Development bypass overrides its projection, so administration views never present the
    /// development state as a real license grant.
    /// </summary>
    public const string SourceMarker = "DevelopmentLicenseBypass";

    public bool IsTradeBypassActive =>
        environment.IsDevelopment() && options.Value.EnableTrade;
}

/// <summary>
/// Startup validation (D-060 style, <c>ValidateOnStart</c>): enabling the bypass flag outside of
/// the Development environment is a configuration error and the host must fail closed — it never
/// boots with a license bypass reachable from Production.
/// </summary>
public sealed class DevelopmentLicenseBypassOptionsValidator(IHostEnvironment environment)
    : IValidateOptions<DevelopmentLicenseBypassOptions>
{
    public ValidateOptionsResult Validate(string? name, DevelopmentLicenseBypassOptions options)
    {
        if (options is null)
            return ValidateOptionsResult.Fail("DevelopmentLicenseBypass options are required.");

        if (options.EnableTrade && !environment.IsDevelopment())
        {
            return ValidateOptionsResult.Fail(
                "DevelopmentLicenseBypass:EnableTrade=true is only permitted in the Development environment. " +
                "Refusing to start: no license bypass may exist in Production or any other environment (fail-closed).");
        }

        return ValidateOptionsResult.Success;
    }
}

/// <summary>DI registration of the Development-only Trade license bypass (fail-closed).</summary>
public static class DevelopmentLicenseBypassServiceCollectionExtensions
{
    public static IServiceCollection AddDevelopmentLicenseBypass(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddOptions<DevelopmentLicenseBypassOptions>()
            .Bind(configuration.GetSection(DevelopmentLicenseBypassOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<DevelopmentLicenseBypassOptions>, DevelopmentLicenseBypassOptionsValidator>();
        services.AddSingleton<DevelopmentLicenseBypass>();
        return services;
    }
}
