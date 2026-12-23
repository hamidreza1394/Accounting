using System.Data;
using Microsoft.Data.SqlClient;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

public sealed record CustomerLicenseImportResult(
    bool Success,
    bool AlreadyInstalled,
    string? ErrorCode,
    LicenseStatus? Status);

/// <summary>
/// Imports a signed customer license only after the revocation-aware validator accepts it.
/// The database row is durable state, never an independent source of license validity.
/// </summary>
public sealed class CustomerLicenseImportService
{
    private const int MaximumEnvelopeJsonLength = 300_000;
    private const string ImportLockResource = "faranou:licensing:customer-import";
    private const int LockTimeoutMilliseconds = 15_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly Data.DatabaseContext _database;
    private readonly ICustomerLicenseEnvelopeValidator _validator;
    private readonly IInstallationIdentityProofVerifier _identityProofVerifier;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CustomerLicenseImportService> _logger;
    private readonly IOptions<SubjectEntitlementEnforcementOptions>? _subjectEnforcement;
    private readonly IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings>? _provisioningSettings;
    private readonly IAccountingScopeProvisioner? _scopeProvisioner;

    public CustomerLicenseImportService(
        Data.DatabaseContext database,
        ICustomerLicenseEnvelopeValidator validator,
        IInstallationIdentityProofVerifier identityProofVerifier,
        TimeProvider timeProvider,
        ILogger<CustomerLicenseImportService> logger,
        IOptions<SubjectEntitlementEnforcementOptions>? subjectEnforcement = null,
        IOptions<Infrastructure.Provisioning.CustomerProvisioningSettings>? provisioningSettings = null,
        IAccountingScopeProvisioner? scopeProvisioner = null)
    {
        _provisioningSettings = provisioningSettings;
        _scopeProvisioner = scopeProvisioner;
        _subjectEnforcement = subjectEnforcement;
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _validator = validator ?? throw new ArgumentNullException(nameof(validator));
        _identityProofVerifier = identityProofVerifier ?? throw new ArgumentNullException(nameof(identityProofVerifier));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<CustomerLicenseImportResult> ImportAsync(
        string envelopeJson,
        string localInstallationId,
        Guid? actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(localInstallationId) || localInstallationId.Length > 128)
            return await RejectAsync("installation_id_invalid", localInstallationId, null, actorUserId, cancellationToken);

        if (string.IsNullOrWhiteSpace(envelopeJson) || envelopeJson.Length > MaximumEnvelopeJsonLength)
            return await RejectAsync("envelope_json_invalid", localInstallationId, null, actorUserId, cancellationToken);

        LicenseEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<LicenseEnvelope>(envelopeJson, JsonOptions);
        }
        catch (JsonException)
        {
            return await RejectAsync("envelope_json_invalid", localInstallationId, null, actorUserId, cancellationToken);
        }

        if (envelope is null)
            return await RejectAsync("envelope_json_invalid", localInstallationId, null, actorUserId, cancellationToken);

        var validation = await _validator.ValidateAsync(envelope, localInstallationId, cancellationToken);
        if (!validation.Success || validation.Payload is null)
            return await RejectAsync(validation.ErrorCode ?? "license_validation_failed",
                localInstallationId, null, actorUserId, cancellationToken);

        // Defence in depth for the payload v3 switch (OFF by default): whatever the injected validator
        // returned, a v3 payload is never imported unless Licensing:SubjectEntitlementEnforcement:Enabled is true.
        // The rejection is identical to the one of a Customer that does not know v3.
        if (validation.Payload.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion &&
            !SubjectEntitlementEnforcementOptions.IsEnabled(_subjectEnforcement))
            return await RejectAsync(SubjectEntitlementEnforcementOptions.DisabledRejectionCode,
                localInstallationId, null, actorUserId, cancellationToken);

        // D-059 accepts Restricted as a valid signed entitlement state so the customer can
        // persist it and later enter read/export/recovery mode. Grace is not accepted:
        // term expiry has no implicit grace period. Runtime enforcement is a separate slice.
        if (validation.Status is not (LicenseStatus.Valid or LicenseStatus.ExpiringSoon or LicenseStatus.Restricted))
            return await RejectAsync("license_status_policy_unapproved",
                localInstallationId, validation.Payload.LicenseId, actorUserId, cancellationToken);

        var payload = validation.Payload;
        var payloadDigest = System.Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant();

        IDbContextTransaction? transaction = null;
        try
        {
            if (_database.Database.IsRelational())
                transaction = await _database.Database.BeginTransactionAsync(
                    IsolationLevel.Serializable, cancellationToken);

            if (!await TryAcquireTransactionLockAsync(localInstallationId, cancellationToken))
            {
                await RollbackQuietlyAsync(transaction, cancellationToken);
                if (transaction is not null)
                {
                    await transaction.DisposeAsync();
                    transaction = null;
                }
                return await RejectAsync("license_import_busy", localInstallationId,
                    payload.LicenseId, actorUserId, cancellationToken);
            }

            var identity = await _database.InstallationIdentities
                .SingleOrDefaultAsync(item =>
                    item.InstallationId == localInstallationId &&
                    item.State == Domain.InstallationIdentity.StateCurrent,
                    cancellationToken);

            if (identity is null)
                return await RejectWithinTransactionAsync(
                    transaction, "installation_identity_missing", localInstallationId,
                    payload.LicenseId, actorUserId, cancellationToken);

            var identityProof = await _identityProofVerifier.VerifyAsync(identity, cancellationToken);
            if (identityProof == InstallationIdentityProofStatus.InstallationChanged)
            {
                var changedAt = _timeProvider.GetUtcNow().UtcDateTime;
                identity.State = Domain.InstallationIdentity.StateReactivationRequired;
                identity.RetiredAtUtc = changedAt;
                _database.SecurityAuditEvents.Add(CreateAudit(
                    "InstallationIdentityChanged", localInstallationId, payload.LicenseId,
                    actorUserId, changedAt, new { reasonCode = "os_installation_or_key_changed" }));
                await _database.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);
                return new CustomerLicenseImportResult(
                    false, false, "installation_identity_changed_reactivation_required", LicenseStatus.Invalid);
            }

            if (identityProof != InstallationIdentityProofStatus.Valid)
                return await RejectWithinTransactionAsync(
                    transaction, "installation_identity_proof_unavailable", localInstallationId,
                    payload.LicenseId, actorUserId, cancellationToken);

            identity.LastVerifiedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;

            var current = await _database.InstalledLicenses
                .SingleOrDefaultAsync(item =>
                    item.InstallationId == localInstallationId &&
                    item.State == Domain.InstalledLicense.StateCurrent,
                    cancellationToken);

            var highestSequence = await _database.InstalledLicenses
                .Where(item => item.InstallationId == localInstallationId)
                .Select(item => (int?)item.Sequence)
                .MaxAsync(cancellationToken) ?? 0;

            // A retry is identified by the currently installed signed payload, not the outer JSON
            // serialization. This lets Amendment re-delivery repair deferred scopes while preventing
            // an older/superseded payload from authorizing provisioning.
            if (current is not null &&
                current.LicenseId == payload.LicenseId &&
                current.Sequence == payload.Sequence &&
                string.Equals(current.PayloadDigest, payloadDigest, StringComparison.Ordinal))
            {
                await _database.SaveChangesAsync(cancellationToken);
                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);

                // An identical replay is the operator's recovery path after a deferred or failed scope
                // provisioning (missing tenant, interruption): the provisioner is idempotent and keeps every
                // eligibility guard, so re-running it here completes the missed work without touching the license.
                await ProvisionIndividualScopesQuietlyAsync(payload, localInstallationId, validation.Status, cancellationToken);

                return new CustomerLicenseImportResult(true, true, null, validation.Status);
            }

            if (current is not null &&
                !string.Equals(current.LicenseId, payload.LicenseId, StringComparison.Ordinal))
            {
                return await RejectWithinTransactionAsync(
                    transaction, "license_id_change_requires_reactivation", localInstallationId,
                    payload.LicenseId, actorUserId, cancellationToken);
            }

            if (payload.Sequence <= highestSequence)
            {
                return await RejectWithinTransactionAsync(
                    transaction, "license_sequence_replay_or_downgrade", localInstallationId,
                    payload.LicenseId, actorUserId, cancellationToken);
            }

            if (current is not null)
                current.State = Domain.InstalledLicense.StateSuperseded;

            var now = _timeProvider.GetUtcNow().UtcDateTime;
            _database.InstalledLicenses.Add(new Domain.InstalledLicense
            {
                InstallationIdentityId = identity.Id,
                InstallationId = payload.InstallationId,
                LicenseId = payload.LicenseId,
                Sequence = payload.Sequence,
                FormatVersion = envelope.FormatVersion,
                Kid = envelope.Kid,
                Algorithm = envelope.Algorithm,
                PayloadJson = envelope.PayloadJson,
                SignatureBase64 = envelope.SignatureBase64,
                EnvelopeJson = envelopeJson,
                PayloadDigest = payloadDigest,
                ImportedAtUtc = now,
                State = Domain.InstalledLicense.StateCurrent
            });

            _database.SecurityAuditEvents.Add(CreateAudit(
                current is null ? "LicenseImported" : "LicenseReplaced",
                localInstallationId,
                payload.LicenseId,
                actorUserId,
                now,
                new { payload.Sequence, payloadDigest, validation.Status }));

            if (current is not null)
                await ActivatePurchasedSubsystemsAsync(current.PayloadJson, payload, now, actorUserId, cancellationToken);

            await _database.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);

            // D-141 A2 (owner-approved via the 2026-12-19 mission order): after the import committed,
            // provision the individual accounting scopes the signature-validated v3 payload carries.
            // Never fatal: the license acceptance above is authoritative; a scope problem is logged and
            // the next import/amendment retry re-runs the idempotent provisioning. Dedicated only —
            // Cloud scope provisioning stays closed until the D-093 identity/anchor decision.
            await ProvisionIndividualScopesQuietlyAsync(payload, localInstallationId, validation.Status, cancellationToken);

            return new CustomerLicenseImportResult(true, false, null, validation.Status);
        }
        catch (DbUpdateConcurrencyException)
        {
            await RollbackQuietlyAsync(transaction, cancellationToken);
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
                transaction = null;
            }
            _database.ChangeTracker.Clear();
            return await RejectAsync("license_import_concurrency_conflict",
                localInstallationId, payload.LicenseId, actorUserId, cancellationToken);
        }
        catch (Exception exception) when (CompanySeatConcurrency.IsRetryableFailure(exception))
        {
            // Deadlock victim inside the serializable transaction: nothing was persisted, the import can be retried.
            await RollbackQuietlyAsync(transaction, cancellationToken);
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
                transaction = null;
            }
            _database.ChangeTracker.Clear();
            return await RejectAsync("license_import_busy",
                localInstallationId, payload.LicenseId, actorUserId, cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            await RollbackQuietlyAsync(transaction, cancellationToken);
            if (transaction is not null)
            {
                await transaction.DisposeAsync();
                transaction = null;
            }
            _database.ChangeTracker.Clear();
            _logger.LogWarning("Customer license import conflicted with persisted state. ExceptionType={ExceptionType}.", exception.GetType().FullName);
            return await RejectAsync("license_import_conflict",
                localInstallationId, payload.LicenseId, actorUserId, cancellationToken);
        }
        finally
        {
            if (transaction is not null)
                await transaction.DisposeAsync();
        }
    }

    /// <summary>
    /// A replacement installation-wide (v1) license may add subsystems the customer bought later. Those, and only
    /// those, are switched on for the provisioned companies together with their administrator permissions.
    /// Existing activation rows are never touched, so a module an administrator turned off stays off.
    /// </summary>
    private async Task ActivatePurchasedSubsystemsAsync(
        string previousPayloadJson, LicensePayload payload, DateTime now, Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        if (payload.FormatVersion != LicensePayload.LegacyFormatVersion)
            return;

        var previous = JsonSerializer.Deserialize<LicensePayload>(previousPayloadJson, JsonOptions);
        if (previous?.FormatVersion != LicensePayload.LegacyFormatVersion)
            return;

        var purchased = payload.Limits.Subsystems
            .Except(previous.Limits.Subsystems, StringComparer.Ordinal)
            .Where(Domain.CompanyModuleSubsystems.IsAllowed)
            .ToArray();
        if (purchased.Length == 0)
            return;

        // A shared installation hosts several customers under one license: one customer's purchase must not
        // switch a module on for the others, so activation stays a per-company decision there.
        if (_provisioningSettings?.Value.AllowAnyCustomerReference == true)
        {
            _logger.LogWarning(
                "Purchased subsystems of license {LicenseId} were not activated automatically: this is a shared installation.",
                payload.LicenseId);
            return;
        }

        // A company provisioned without a registered tenant has a null TenantId; the module gate matches it as such.
        var roles = await _database.CompanyRoles
            .Include(role => role.RolePermissions)
            .Where(role => role.Code == "company-admin" && role.IsSystemRole && role.IsActive)
            .ToListAsync(cancellationToken);
        if (roles.Count == 0)
        {
            _logger.LogWarning(
                "Purchased subsystems of license {LicenseId} were not activated: no company administrator role exists yet.",
                payload.LicenseId);
            return;
        }

        var allCodes = await _database.PermissionDefinitions.AsNoTracking()
            .Select(permission => permission.Code)
            .ToListAsync(cancellationToken);
        var codes = Infrastructure.Provisioning.CustomerProvisioningSubsystemCatalog
            .ResolveExistingPermissionCodes(purchased, allCodes);
        var permissions = await _database.PermissionDefinitions
            .Where(permission => codes.Contains(permission.Code))
            .ToListAsync(cancellationToken);

        var companyIds = roles.Select(role => role.CompanyId).ToArray();
        var existing = await _database.CompanyModuleActivations.AsNoTracking()
            .Where(item => companyIds.Contains(item.CompanyId))
            .Select(item => new { item.CompanyId, item.SubsystemCode })
            .ToListAsync(cancellationToken);

        foreach (var role in roles)
        {
            var activated = new List<string>();
            var granted = new List<string>();
            foreach (var code in purchased)
            {
                if (existing.Any(item => item.CompanyId == role.CompanyId && item.SubsystemCode == code))
                    continue;

                _database.CompanyModuleActivations.Add(new Domain.CompanyModuleActivation
                {
                    TenantId = role.TenantId,
                    CompanyId = role.CompanyId,
                    SubsystemCode = code,
                    IsEnabled = true,
                    Source = Domain.CompanyModuleActivationSources.Provisioning,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                activated.Add(code);
            }

            foreach (var permission in permissions.Where(permission =>
                         role.RolePermissions.All(item => item.PermissionId != permission.Id)))
            {
                _database.Add(new Domain.CompanyRolePermission
                {
                    RoleId = role.Id,
                    Role = role,
                    PermissionId = permission.Id,
                    Permission = permission
                });
                granted.Add(permission.Code);
            }

            if (activated.Count == 0 && granted.Count == 0)
                continue;

            _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
            {
                UserId = actorUserId,
                TenantId = role.TenantId,
                CompanyId = role.CompanyId,
                EventType = "ModuleActivationPurchased",
                EntityType = nameof(Domain.CompanyModuleActivation),
                EntityId = role.CompanyId.ToString("D"),
                OccurredAtUtc = now,
                DetailsJson = JsonSerializer.Serialize(
                    // A count, not the codes: DetailsJson is capped and a long list would fail the whole import.
                    new { payload.LicenseId, payload.Sequence, activated, grantedCount = granted.Count }, JsonOptions)
            });
        }
    }

    private async Task<CustomerLicenseImportResult> RejectWithinTransactionAsync(
        IDbContextTransaction? transaction,
        string errorCode,
        string installationId,
        string? licenseId,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        _database.SecurityAuditEvents.Add(CreateAudit(
            "LicenseImportRejected", installationId, licenseId, actorUserId,
            _timeProvider.GetUtcNow().UtcDateTime, new { errorCode }));
        await _database.SaveChangesAsync(cancellationToken);
        if (transaction is not null)
            await transaction.CommitAsync(cancellationToken);
        return new CustomerLicenseImportResult(false, false, errorCode, LicenseStatus.Invalid);
    }

    private async Task<CustomerLicenseImportResult> RejectAsync(
        string errorCode,
        string installationId,
        string? licenseId,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        try
        {
            _database.SecurityAuditEvents.Add(CreateAudit(
                "LicenseImportRejected", installationId, licenseId, actorUserId,
                _timeProvider.GetUtcNow().UtcDateTime, new { errorCode }));
            await _database.SaveChangesAsync(cancellationToken);
            return new CustomerLicenseImportResult(false, false, errorCode, LicenseStatus.Invalid);
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException)
        {
            _logger.LogError("Could not persist customer license rejection audit event. ExceptionType={ExceptionType}.", exception.GetType().FullName);
            return new CustomerLicenseImportResult(false, false, "license_audit_unavailable", LicenseStatus.Invalid);
        }
    }

    private static Domain.SecurityAuditEvent CreateAudit(
        string eventType,
        string installationId,
        string? licenseId,
        Guid? actorUserId,
        DateTime occurredAtUtc,
        object details) => new()
    {
        UserId = actorUserId,
        EventType = eventType,
        EntityType = "Installation",
        EntityId = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(installationId))).ToLowerInvariant(),
        OccurredAtUtc = occurredAtUtc,
        DetailsJson = JsonSerializer.Serialize(new
        {
            licenseId,
            details
        }, JsonOptions)
    };

    private async Task<bool> TryAcquireTransactionLockAsync(string installationId, CancellationToken cancellationToken)
    {
        if (!_database.Database.IsSqlServer())
            return true;

        var result = new SqlParameter("@result", SqlDbType.Int)
        {
            Direction = System.Data.ParameterDirection.Output
        };
        await _database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", ImportLockResource + ":" + installationId),
                new SqlParameter("@timeout", LockTimeoutMilliseconds)
            },
            cancellationToken);

        return result.Value is int code && code >= 0;
    }

    private static async Task RollbackQuietlyAsync(
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is null)
            return;

        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        catch (Exception)
        {
            // Preserve the original persistence error; the transaction is disposed by the caller.
        }
    }

    private async Task ProvisionIndividualScopesQuietlyAsync(
        LicensePayload payload, string localInstallationId, LicenseStatus validatedStatus, CancellationToken cancellationToken)
    {
        if (_scopeProvisioner is null ||
            payload.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion ||
            payload.ScopeEntitlements is null || payload.ScopeEntitlements.Count == 0 ||
            !SubjectEntitlementEnforcementOptions.IsEnabled(_subjectEnforcement) ||
            !string.Equals(payload.DeploymentModel, LicenseDeploymentModels.Dedicated, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            var customerReference = _provisioningSettings?.Value.CustomerReference;
            if (string.IsNullOrWhiteSpace(customerReference))
            {
                _logger.LogWarning(
                    "Individual scope provisioning deferred for license {LicenseId}: the installation has no CustomerReference to resolve the tenant from.",
                    payload.LicenseId);
                return;
            }

            var tenant = await _database.Tenants.AsNoTracking()
                .SingleOrDefaultAsync(item => item.CustomerReference == customerReference, cancellationToken);
            if (tenant is null || !tenant.IsActive)
            {
                _logger.LogWarning(
                    "Individual scope provisioning deferred for license {LicenseId}: no active tenant is registered for the installation's CustomerReference.",
                    payload.LicenseId);
                return;
            }

            // The trust chain already ran in this call: the validator returned the usable payload of the
            // just-imported envelope, so building the evaluation result here is the same evidence the
            // runtime evaluator would produce — never a database-row shortcut.
            var evaluation = CustomerLicenseRuntimeResult.Usable(validatedStatus, payload);
            foreach (var scopeEntitlement in payload.ScopeEntitlements)
            {
                if (scopeEntitlement is null)
                    continue;

                var validated = CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(
                    evaluation, scopeEntitlement.ScopeReference, scopeEntitlement.SubjectReference, payload.InstallationId);
                if (validated is null)
                {
                    _logger.LogWarning(
                        "Individual scope provisioning skipped for {ScopeReference} of license {LicenseId}: the scope resolver refused it (fail-closed).",
                        scopeEntitlement.ScopeReference, payload.LicenseId);
                    continue;
                }

                var result = await _scopeProvisioner.EnsureProvisionedAsync(validated, tenant.Id, cancellationToken);
                if (!result.Succeeded)
                {
                    _logger.LogWarning(
                        "Individual scope provisioning refused for {ScopeReference} of license {LicenseId}: Outcome={Outcome} ErrorCode={ErrorCode}.",
                        scopeEntitlement.ScopeReference, payload.LicenseId, result.Outcome, result.ErrorCode);
                }
            }
        }
        catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
        {
            // The license transaction has already committed. Scope provisioning is best-effort, so
            // cancellation must not hide the durable import result or prevent the caller from ACKing it.
            _logger.LogWarning(
                "Individual scope provisioning was cancelled after license {LicenseId} committed; the accepted import result is preserved and provisioning can be retried. ExceptionType={ExceptionType}.",
                payload.LicenseId, exception.GetType().Name);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(
                "Individual scope provisioning failed for license {LicenseId} and is left to the next import/amendment retry. ExceptionType={ExceptionType}.",
                payload.LicenseId, exception.GetType().FullName);
        }
    }
}
