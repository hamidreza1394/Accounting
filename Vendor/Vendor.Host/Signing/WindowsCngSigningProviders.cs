using System.Diagnostics;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence.Auditing;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Metadata-only audit and structured logging shared by the purpose-specific Windows CNG signing
/// providers. A signature is never returned when its audit event cannot be persisted.
/// </summary>
public static class VendorSigningAuditExecution
{
    public static async ValueTask<LicenseSigningResult> SignWithAuditAsync(
        Func<ValueTask<LicenseSigningResult>> signingOperation,
        IVendorAuditWriter auditWriter,
        ILogger logger,
        string purpose,
        string? keyId)
    {
        var auditKeyId = string.IsNullOrWhiteSpace(keyId) ? "unconfigured-v0" : keyId;
        var result = await signingOperation().ConfigureAwait(false);
        var outcome = result.Succeeded ? "succeeded" : "failed";

        try
        {
            await auditWriter.AppendAsync(
                new VendorAuditWriteRequest(
                    null,
                    $"vendor.signing.{purpose}.{auditKeyId}.{outcome}",
                    "signing_operation",
                    null,
                    Activity.Current?.TraceId.ToString()),
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            logger.LogCritical(
                "Vendor signing audit append failed; signature result was discarded. Purpose={Purpose} KeyId={KeyId} FailureType={FailureType}.",
                purpose,
                auditKeyId,
                exception.GetType().Name);
            return LicenseSigningResult.Unavailable();
        }

        if (result.Succeeded)
        {
            logger.LogInformation(
                "Vendor signing operation completed. Purpose={Purpose} KeyId={KeyId} Result={Result}.",
                purpose,
                auditKeyId,
                outcome);
        }
        else
        {
            logger.LogWarning(
                "Vendor signing operation did not complete. Purpose={Purpose} KeyId={KeyId} Result={Result}.",
                purpose,
                auditKeyId,
                outcome);
        }

        return result;
    }
}

/// <summary>Windows CNG-backed Vendor license signer using its license-only certificate and KeyId.</summary>
public sealed class WindowsCngLicenseSigningProvider(
    IWindowsCngSigningModule module,
    IOptions<WindowsCngSigningOptions> options,
    IVendorAuditWriter auditWriter,
    ILogger<WindowsCngLicenseSigningProvider> logger) : ILicenseSigningProvider, ISigningReadinessProbe
{
    public ValueTask<LicenseSigningResult> ProbeSignAsync(ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken) =>
        options.Value.LicenseKey is { } key
            ? module.SignAsync(key, probePayload, cancellationToken)
            : ValueTask.FromResult(LicenseSigningResult.Unavailable());

    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default) =>
        VendorSigningAuditExecution.SignWithAuditAsync(
            () => module.SignAsync(options.Value.LicenseKey, canonicalPayload, cancellationToken),
            auditWriter,
            logger,
            "license",
            options.Value.LicenseKey?.KeyId);
}

/// <summary>Windows CNG-backed Vendor provisioning-package signer using its package-only certificate and KeyId.</summary>
public sealed class WindowsCngProvisioningSigningProvider(
    IWindowsCngSigningModule module,
    IOptions<WindowsCngSigningOptions> options,
    IVendorAuditWriter auditWriter,
    ILogger<WindowsCngProvisioningSigningProvider> logger) : IProvisioningSigningProvider, ISigningReadinessProbe
{
    public ValueTask<LicenseSigningResult> ProbeSignAsync(ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken) =>
        options.Value.ProvisioningKey is { } key
            ? module.SignAsync(key, probePayload, cancellationToken)
            : ValueTask.FromResult(LicenseSigningResult.Unavailable());

    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default) =>
        VendorSigningAuditExecution.SignWithAuditAsync(
            () => module.SignAsync(options.Value.ProvisioningKey, canonicalPayload, cancellationToken),
            auditWriter,
            logger,
            "provisioning",
            options.Value.ProvisioningKey?.KeyId);
}

/// <summary>Windows CNG-backed Vendor operational-command signer using its command-only certificate and KeyId.</summary>
public sealed class WindowsCngOperationalCommandSigningProvider(
    IWindowsCngSigningModule module,
    IOptions<WindowsCngSigningOptions> options,
    IVendorAuditWriter auditWriter,
    ILogger<WindowsCngOperationalCommandSigningProvider> logger) : IOperationalCommandSigningProvider
{
    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default)
    {
        var key = options.Value.OperationalCommandKey;
        if (key is null)
        {
            return ValueTask.FromResult(LicenseSigningResult.Unavailable());
        }

        return VendorSigningAuditExecution.SignWithAuditAsync(
            () => module.SignAsync(key, canonicalPayload, cancellationToken),
            auditWriter,
            logger,
            "operational-command",
            key.KeyId);
    }
}

/// <summary>
/// Windows CNG-backed Vendor offline-revocation signer using its dedicated revocation-only
/// certificate and KeyId. This is the software-backed default deployment path (D-168, amending the
/// D-055 HSM-only policy for offline-revocation signing): the private key stays a non-exportable
/// MachineKey inside the Windows CNG Software KSP, it is distinct from the license, provisioning
/// and operational-command certificates, and its public trust set
/// (<c>OfflineRevocationSigningTrust:Keys</c>) is independent. Deployments that need stronger
/// assurance keep the optional PKCS#11/HSM provider, which is mutually exclusive at startup.
/// </summary>
public sealed class WindowsCngOfflineRevocationSigningProvider(
    IWindowsCngSigningModule module,
    IOptions<WindowsCngSigningOptions> options,
    IVendorAuditWriter auditWriter,
    ILogger<WindowsCngOfflineRevocationSigningProvider> logger) : IOfflineRevocationSigningProvider, ISigningReadinessProbe
{
    public ValueTask<LicenseSigningResult> ProbeSignAsync(ReadOnlyMemory<byte> probePayload, CancellationToken cancellationToken) =>
        options.Value.OfflineRevocationKey is { } key
            ? module.SignAsync(key, probePayload, cancellationToken)
            : ValueTask.FromResult(LicenseSigningResult.Unavailable());

    public ValueTask<LicenseSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalPayload,
        CancellationToken cancellationToken = default)
    {
        var key = options.Value.OfflineRevocationKey;
        if (key is null)
        {
            // Fail closed exactly like every unconfigured purpose: no revocation signature without
            // its dedicated key; the activation bundle and revocation issuance refuse as before.
            return ValueTask.FromResult(LicenseSigningResult.Unavailable());
        }

        return VendorSigningAuditExecution.SignWithAuditAsync(
            () => module.SignAsync(key, canonicalPayload, cancellationToken),
            auditWriter,
            logger,
            "offline-revocation",
            key.KeyId);
    }
}

/// <summary>Readiness probe for both purpose-separated Windows CNG certificates.</summary>
public sealed class WindowsCngSigningHealthCheck(
    IWindowsCngSigningModule module,
    IOptions<WindowsCngSigningOptions> options) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var available = await module.IsAvailableAsync(cancellationToken).ConfigureAwait(false);
        var data = new Dictionary<string, object>
        {
            ["assuranceLevel"] = WindowsCngSigningOptions.RequiredAssuranceLevel
        };
        return available
            ? HealthCheckResult.Healthy("Windows CNG signing provider is available.", data)
            : HealthCheckResult.Unhealthy("Windows CNG signing provider is unavailable.", data: data);
    }
}

/// <summary>
/// Emits the configured SoftwareProtected signing assurance at every host startup and auditedly
/// records the D-107 accepted risk in Production: a local administrator can misuse the signer
/// without extracting the key, so the host must be dedicated with restricted administrative access.
/// </summary>
public sealed class WindowsCngSigningAssuranceStartupService(
    IOptions<WindowsCngSigningOptions> options,
    IHostEnvironment environment,
    IServiceScopeFactory scopeFactory,
    ILogger<WindowsCngSigningAssuranceStartupService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var configured = options.Value;

        // Security policy first: a Production host configured for a forbidden certificate store
        // must stop startup — the fail-closed handling below must never swallow that violation
        // (D-107). The policy tolerates missing fields, so an ordinary incomplete configuration
        // stays nonfatal (fail-closed, signing unavailable, panel usable).
        configured.EnsureEnvironmentAllowed(environment);

        // An explicitly enabled signer that cannot be validated must not crash the host or block
        // the Vendor panel (D-107 runbook): signing endpoints fail closed with HTTP 503 and the
        // signing health check reports Unhealthy. A critical log states the exact next step.
        if (!configured.IsConfigured())
        {
            logger.LogCritical(
                "Vendor Windows CNG signing is enabled but its configuration is incomplete (assurance level, two purpose-separated KeyIds and certificate thumbprints are required); signing stays unavailable. The Vendor panel remains usable; create the certificates with --signing-certificate create-self-signed and configure Signing:CertificateStore per Vendor/README.md.");
            return;
        }

        try
        {
            // Core scope: the license/provisioning/operational purposes decide core readiness. The
            // optional offline-revocation entry is validated separately below so a broken optional
            // entry can never take previously working core signing down (CodeRabbit round 2).
            configured.ValidateCoreKeys(environment.IsProduction(), OperatingSystem.IsWindows());
        }
        catch (InvalidOperationException exception)
        {
            logger.LogCritical(
                "Vendor Windows CNG signing configuration is invalid; signing stays unavailable. Reason={Reason}.",
                exception.Message);
            return;
        }

        if (configured.OfflineRevocationKey is not null)
        {
            try
            {
                configured.ValidateRevocationKey(environment.IsProduction(), OperatingSystem.IsWindows());
            }
            catch (InvalidOperationException exception)
            {
                logger.LogWarning(
                    "The optional offline-revocation signing configuration is invalid; revocation signing stays unavailable (D-168) and core signing is unaffected. Reason={Reason}.",
                    exception.Message);
            }
        }

        logger.LogInformation(
            "Vendor signing assurance configured. AssuranceLevel={AssuranceLevel} Provider={Provider} Environment={EnvironmentName} OfflineRevocationKey={RevocationKeyState}.",
            WindowsCngSigningOptions.RequiredAssuranceLevel,
            "WindowsCngCertificateStore",
            environment.EnvironmentName,
            configured.OfflineRevocationKey is null ? "not-configured (revocation signing unavailable)" : configured.OfflineRevocationKey.KeyId);

        if (!environment.IsProduction())
        {
            return;
        }

        logger.LogWarning(
            "Vendor Production runs with SoftwareProtected signing assurance (D-107). Local administrator access to this host can trigger signatures without extracting the key; the host must be dedicated and administratively restricted.");

        // Audit the Production assurance selection before the host starts serving. Provider
        // readiness remains independently enforced by the signing health check and signing calls.
        await using var scope = scopeFactory.CreateAsyncScope();
        var auditWriter = scope.ServiceProvider.GetRequiredService<IVendorAuditWriter>();
        await auditWriter.AppendAsync(
            new VendorAuditWriteRequest(
                null,
                "vendor.signing.assurance.software-protected-selected",
                "signing_assurance",
                null,
                null),
            cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
