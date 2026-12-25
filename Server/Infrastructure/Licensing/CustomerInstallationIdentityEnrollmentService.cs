using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing.KeyProtection;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

public sealed record CustomerInstallationIdentityEnrollmentResult(
    bool Success,
    bool AlreadyEnrolled,
    string? ErrorCode,
    string? KeyId,
    string? AssuranceLevel);

/// <summary>
/// Persists public metadata for a key that was already created by the explicit Windows CNG
/// ceremony. Enrollment never creates, replaces, or exports a private key.
/// </summary>
public sealed class CustomerInstallationIdentityEnrollmentService
{
    private const string EnrollmentLockResource = "faranou:licensing:installation-identity-enrollment";
    private const int LockTimeoutMilliseconds = 15_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Data.DatabaseContext _database;
    private readonly WindowsCngLicenseInstallationKeyOptions _keyOptions;
    private readonly KeyProtectionOptions _keyProtectionOptions;
    private readonly ILocalInstallationKeyMetadataProvider _keyMetadataProvider;
    // Read on use: a first activation may adopt the identity after this service was constructed.
    private readonly Infrastructure.Provisioning.CustomerProvisioningSettings _provisioning;
    private string _installationId => _provisioning.InstallationId ?? string.Empty;
    private readonly IInstallationIdentityProofVerifier _proofVerifier;
    private readonly TimeProvider _timeProvider;

    public CustomerInstallationIdentityEnrollmentService(
        Data.DatabaseContext database,
        IOptions<WindowsCngLicenseInstallationKeyOptions> keyOptions,
        IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings> provisioningSettings,
        IOptions<KeyProtectionOptions> keyProtectionOptions,
        ILocalInstallationKeyMetadataProvider keyMetadataProvider,
        IInstallationIdentityProofVerifier proofVerifier,
        TimeProvider timeProvider)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _keyOptions = keyOptions.Value;
        _provisioning = provisioningSettings.Value;
        _keyProtectionOptions = keyProtectionOptions.Value;
        _keyMetadataProvider = keyMetadataProvider ?? throw new ArgumentNullException(nameof(keyMetadataProvider));
        _proofVerifier = proofVerifier ?? throw new ArgumentNullException(nameof(proofVerifier));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>Audit label of the Software provider consent when no user id exists (Infrastructure master, first activation).</summary>
    public const string SystemActorLabel = "system:activation";

    /// <summary>Automatic key-protection selection (D-168): Enabled and AutoSelectProvider together.</summary>
    private bool AutomaticSelectionEnabled =>
        _keyProtectionOptions is { Enabled: true, AutoSelectProvider: true };

    /// <param name="actorUserId">
    /// The signed-in user id, or <c>null</c> for a principal that has none by design (the Infrastructure
    /// master account, D-064) and for the first-activation flow (D-142). <see cref="Guid.Empty"/> is still
    /// rejected; a null actor is only reachable through callers that are themselves authorized
    /// (Infrastructure policy) or restricted (activation phase, loopback).
    /// </param>
    /// <param name="actorLabel">Consent label recorded when <paramref name="actorUserId"/> is null.</param>
    public async Task<CustomerInstallationIdentityEnrollmentResult> EnrollAsync(
        Guid? actorUserId,
        bool confirmSoftwareProviderRisk,
        CancellationToken cancellationToken = default,
        string? actorLabel = null)
    {
        if (actorUserId == Guid.Empty || string.IsNullOrWhiteSpace(_installationId))
            return Failure("installation_identity_configuration_invalid");

        // The pre-check covers only the legacy explicit (non-automatic) provider configuration: an
        // operator who deliberately configured the software provider must still confirm it. With the
        // automatic selection (D-168) the central ladder decides — TPM when usable, otherwise the
        // audited software fallback — and its decision is the consent record, so the normal
        // TPM-less installation is never blocked on an extra confirmation. Under automatic selection
        // this pre-check is skipped entirely: the registered metadata provider (the automatic ladder
        // itself) applies the same D-168 policy and still fails closed for a manually configured
        // software provider through SoftwareKeyConsentRequiredException below.
        if (!AutomaticSelectionEnabled &&
            _keyOptions.ProviderName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName &&
            !confirmSoftwareProviderRisk)
            return await RecordFailureAsync(
                "software_provider_explicit_consent_required", actorUserId, null, cancellationToken);

        WindowsCngLicenseInstallationKeyProvisioningResult metadata;
        try
        {
            metadata = await _keyMetadataProvider.ReadExistingAsync(
                _installationId, confirmSoftwareProviderRisk, cancellationToken);
        }
        catch (SoftwareKeyConsentRequiredException)
        {
            return await RecordFailureAsync(
                "software_provider_explicit_consent_required", actorUserId, null, cancellationToken);
        }
        catch (Exception exception) when (exception is CryptographicException or
            UnauthorizedAccessException or InvalidOperationException or ArgumentException or
            PlatformNotSupportedException)
        {
            return await RecordFailureAsync(
                "installation_identity_key_unavailable", actorUserId, null, cancellationToken);
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var identity = new Domain.InstallationIdentity
        {
            InstallationId = _installationId,
            KeyId = metadata.KeyId,
            KeyVersion = _keyOptions.KeyVersion,
            ProviderName = metadata.ProviderName,
            AssuranceLevel = metadata.Assurance.ToString(),
            OsInstallationMarkerDigest = metadata.OsInstallationMarkerDigest,
            PublicKeyFingerprint = metadata.PublicKeyFingerprint,
            PublicKeySubjectPublicKeyInfoBase64 = System.Convert.ToBase64String(metadata.PublicKeySubjectPublicKeyInfo),
            SoftwareProviderRiskAcceptedAtUtc = metadata.Assurance == LicenseInstallationKeyAssurance.SoftwareProtected
                ? now
                : null,
            SoftwareProviderRiskAcceptedBy = metadata.Assurance == LicenseInstallationKeyAssurance.SoftwareProtected
                ? actorUserId?.ToString("D") ?? Truncate(actorLabel ?? SystemActorLabel, 128)
                : null,
            State = Domain.InstallationIdentity.StateCurrent,
            ProvisionedAtUtc = now,
            LastVerifiedAtUtc = now
        };

        if (await _proofVerifier.VerifyAsync(identity, cancellationToken) != InstallationIdentityProofStatus.Valid)
            return await RecordFailureAsync(
                "installation_identity_proof_failed", actorUserId, identity.KeyId, cancellationToken);

        IDbContextTransaction? transaction = _database.Database.IsRelational()
            ? await _database.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken)
            : null;

        try
        {
            if (!await TryAcquireTransactionLockAsync(cancellationToken))
            {
                if (transaction is not null)
                {
                    await transaction.RollbackAsync(cancellationToken);
                    await transaction.DisposeAsync();
                    transaction = null;
                }
                return await RecordFailureAsync(
                    "installation_identity_enrollment_busy", actorUserId, identity.KeyId, cancellationToken);
            }

            var identities = await _database.InstallationIdentities
                .Where(item => item.InstallationId == _installationId)
                .OrderByDescending(item => item.KeyVersion)
                .ToListAsync(cancellationToken);
            var current = identities.SingleOrDefault(item =>
                item.State == Domain.InstallationIdentity.StateCurrent);

            if (current is not null &&
                current.KeyId == identity.KeyId &&
                current.KeyVersion == identity.KeyVersion &&
                current.ProviderName == identity.ProviderName &&
                current.AssuranceLevel == identity.AssuranceLevel &&
                current.OsInstallationMarkerDigest == identity.OsInstallationMarkerDigest &&
                current.PublicKeyFingerprint == identity.PublicKeyFingerprint)
            {
                current.LastVerifiedAtUtc = now;
                await _database.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);
                return new CustomerInstallationIdentityEnrollmentResult(
                    true, true, null, current.KeyId, current.AssuranceLevel);
            }

            var highestVersion = identities.Select(item => item.KeyVersion).DefaultIfEmpty(0).Max();
            if (identity.KeyVersion <= highestVersion)
                return await RejectWithinTransactionAsync(
                    transaction, "installation_identity_key_version_not_increasing",
                    actorUserId, identity.KeyId, cancellationToken);

            if (current is not null)
            {
                current.State = Domain.InstallationIdentity.StateRetired;
                current.RetiredAtUtc = now;
            }

            _database.InstallationIdentities.Add(identity);
            _database.SecurityAuditEvents.Add(CreateAudit(
                current is null ? "InstallationIdentityEnrolled" : "InstallationIdentityReplaced",
                actorUserId,
                identity,
                now));

            await _database.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);

            return new CustomerInstallationIdentityEnrollmentResult(
                true, false, null, identity.KeyId, identity.AssuranceLevel);
        }
        catch (DbUpdateException)
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(cancellationToken);
                await transaction.DisposeAsync();
                transaction = null;
            }
            _database.ChangeTracker.Clear();
            return await RecordFailureAsync(
                "installation_identity_enrollment_conflict", actorUserId, identity.KeyId, cancellationToken);
        }
        finally
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }
    }

    private async Task<CustomerInstallationIdentityEnrollmentResult> RejectWithinTransactionAsync(
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction? transaction,
        string errorCode,
        Guid? actorUserId,
        string keyId,
        CancellationToken cancellationToken)
    {
        _database.SecurityAuditEvents.Add(CreateAudit(
            "InstallationIdentityEnrollmentRejected", actorUserId, null,
            _timeProvider.GetUtcNow().UtcDateTime, new { errorCode, keyId }));
        await _database.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
        return Failure(errorCode);
    }

    private async Task<CustomerInstallationIdentityEnrollmentResult> RecordFailureAsync(
        string errorCode,
        Guid? actorUserId,
        string? keyId,
        CancellationToken cancellationToken)
    {
        try
        {
            _database.SecurityAuditEvents.Add(CreateAudit(
                "InstallationIdentityEnrollmentRejected", actorUserId, null,
                _timeProvider.GetUtcNow().UtcDateTime, new { errorCode, keyId }));
            await _database.SaveChangesAsync(cancellationToken);
            return Failure(errorCode);
        }
        catch (DbUpdateException)
        {
            return Failure("license_audit_unavailable");
        }
    }

    private static Domain.SecurityAuditEvent CreateAudit(
        string eventType,
        Guid? actorUserId,
        Domain.InstallationIdentity? identity,
        DateTime occurredAtUtc,
        object? details = null) => new()
    {
        UserId = actorUserId,
        EventType = eventType,
        EntityType = "InstallationIdentity",
        EntityId = identity is null
            ? null
            : System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity.InstallationId))).ToLowerInvariant(),
        OccurredAtUtc = occurredAtUtc,
        DetailsJson = JsonSerializer.Serialize(new
        {
            keyId = identity?.KeyId,
            assuranceLevel = identity?.AssuranceLevel,
            keyVersion = identity?.KeyVersion,
            details
        }, JsonOptions)
    };

    private async Task<bool> TryAcquireTransactionLockAsync(CancellationToken cancellationToken)
    {
        if (!_database.Database.IsSqlServer())
            return true;

        var result = new SqlParameter("@result", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        await _database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", EnrollmentLockResource),
                new SqlParameter("@timeout", LockTimeoutMilliseconds)
            },
            cancellationToken);
        return result.Value is int code && code >= 0;
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private static CustomerInstallationIdentityEnrollmentResult Failure(string errorCode) =>
        new(false, false, errorCode, null, null);
}
