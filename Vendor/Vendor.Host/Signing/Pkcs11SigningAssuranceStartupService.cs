using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Emits the configured signing assurance at every host startup. Production assurance selection
/// is durably audited before the host starts serving; Software also requires explicit risk acceptance.
/// </summary>
public sealed class Pkcs11SigningAssuranceStartupService(
    IOptions<Pkcs11SigningOptions> options,
    IHostEnvironment environment,
    IServiceScopeFactory scopeFactory,
    ILogger<Pkcs11SigningAssuranceStartupService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var configured = options.Value;

        // Security policy first: forbidden configurations (SoftHSM in Production, Development
        // token/key artefacts outside Development) must stop startup even when the rest of the
        // configuration is incomplete or structurally invalid — the fail-closed handling below
        // must never swallow a policy violation. The policy tolerates missing fields, so an
        // ordinary incomplete configuration stays nonfatal (fail-closed, not crash).
        Pkcs11SigningEnvironmentPolicy.EnsureAllowed(configured, environment);

        // An explicitly enabled signer without a usable configuration must never crash the host or
        // block the Vendor panel: signing endpoints fail closed with HTTP 503 and the signing
        // health check reports Unhealthy. A critical log states the exact next step.
        if (!configured.IsConfigured())
        {
            logger.LogCritical(
                "Vendor PKCS#11 signing is enabled but its configuration is incomplete (module path, token label, PIN, assurance level and the three KeyIds are required); signing stays unavailable. The Vendor panel remains usable; configure Signing:Pkcs11 per Vendor/README.md or remove the enablement flag.");
            return;
        }

        try
        {
            configured.Validate(environment.IsProduction());
        }
        catch (InvalidOperationException exception)
        {
            // Validate messages never contain PIN values or other secret material.
            logger.LogCritical(
                "Vendor PKCS#11 signing configuration is invalid; signing stays unavailable. Reason={Reason}.",
                exception.Message);
            return;
        }

        logger.LogInformation(
            "Vendor signing assurance configured. AssuranceLevel={AssuranceLevel} Environment={EnvironmentName}.",
            configured.AssuranceLevel,
            environment.EnvironmentName);

        if (!environment.IsProduction())
        {
            return;
        }

        // Audit the selected Production assurance level before the host starts serving.
        // The Hardware event records configuration selection only; provider readiness remains
        // independently enforced by the signing health check and the PKCS#11 token validation.
        var actionCode = string.Equals(configured.AssuranceLevel, "Software", StringComparison.Ordinal)
            ? "vendor.signing.assurance.software-risk-accepted"
            : "vendor.signing.assurance.hardware-selected";

        await using var scope = scopeFactory.CreateAsyncScope();
        var auditWriter = scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>();
        await auditWriter.AppendAsync(
            new VendorAuditWriteRequest(
                null,
                actionCode,
                "signing_assurance",
                null,
                null),
            cancellationToken);

        if (string.Equals(configured.AssuranceLevel, "Software", StringComparison.Ordinal))
        {
            logger.LogWarning(
                "Vendor Production is running with explicitly accepted Software signing assurance.");
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
