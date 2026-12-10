using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// Phase of the first activation, derived only from durable server state (D-142 section 3.2).
/// Anonymous activation is possible only in <see cref="Unlicensed"/> (pristine) and
/// <see cref="BootstrapPending"/> (license applied, no administrator credential set yet).
/// </summary>
public enum ActivationPhase
{
    Unlicensed = 0,
    BootstrapPending = 1,
    Completed = 2,
    RecoveryRequired = 3
}

/// <summary>Public, license-detail-free projection used by the anonymous state endpoint.</summary>
public sealed record ActivationStateSnapshot(
    ActivationPhase Phase,
    string DeploymentMode,
    bool InstallationConfigured,
    bool SoftwareKeyConsentRequired,
    bool CloudBlocked);

public sealed record ActivatedCompany(
    string CompanyReference,
    string CompanyName,
    string InitialAdminUserName,
    string? EnrollmentToken);

public sealed record CustomerActivationResult(
    bool Success,
    string? ErrorCode,
    bool AlreadyActivated,
    string? LicenseStatus,
    IReadOnlyList<ActivatedCompany> Companies)
{
    public static CustomerActivationResult Failure(string errorCode) =>
        new(false, errorCode, false, null, Array.Empty<ActivatedCompany>());
}

/// <summary>
/// Orchestrates the first activation of a pristine customer installation (D-142, Issue #929). It owns
/// ONLY the order and the guards; every step reuses an existing component: revocation snapshot (port),
/// installation identity enrollment, license import, provisioning apply. It never creates a session,
/// cookie, claim or permission: after success the user authenticates through the normal login.
/// </summary>
public sealed class CustomerActivationService
{
    private const string LockResource = "faranou:licensing:first-activation";
    private const int SqlLockTimeoutMilliseconds = 5_000;
    private static readonly TimeSpan SnapshotClockSkew = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions AuditJson = new(JsonSerializerDefaults.Web);

    // One activation at a time per process; the SQL application lock extends this across processes.
    private static readonly SemaphoreSlim ProcessGate = new(1, 1);

    private readonly Data.DatabaseContext _database;
    private readonly IOptions<CustomerProvisioningSettings> _settings;
    private readonly IOptions<LicenseRuntimeGateOptions> _gate;
    private readonly IOptions<WindowsCngLicenseInstallationKeyOptions> _keyOptions;
    private readonly ILicenseRuntimeStateService _stateService;
    private readonly IActivationRevocationStep _revocationStep;
    private readonly CustomerInstallationIdentityEnrollmentService _identityEnrollment;
    private readonly CustomerLicenseImportService _importService;
    private readonly CustomerProvisioningApplyService _provisioningApply;
    private readonly CustomerProvisioningPackageVerifier _packageVerifier;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CustomerActivationService> _logger;

    public CustomerActivationService(
        Data.DatabaseContext database,
        IOptions<CustomerProvisioningSettings> settings,
        IOptions<LicenseRuntimeGateOptions> gate,
        IOptions<WindowsCngLicenseInstallationKeyOptions> keyOptions,
        ILicenseRuntimeStateService stateService,
        IActivationRevocationStep revocationStep,
        CustomerInstallationIdentityEnrollmentService identityEnrollment,
        CustomerLicenseImportService importService,
        CustomerProvisioningApplyService provisioningApply,
        CustomerProvisioningPackageVerifier packageVerifier,
        IServiceProvider services,
        TimeProvider timeProvider,
        ILogger<CustomerActivationService> logger)
    {
        _database = database;
        _settings = settings;
        _gate = gate;
        _keyOptions = keyOptions;
        _stateService = stateService;
        _revocationStep = revocationStep;
        _identityEnrollment = identityEnrollment;
        _importService = importService;
        _provisioningApply = provisioningApply;
        _packageVerifier = packageVerifier;
        _services = services;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    private bool IsCloud => string.Equals(
        _gate.Value.NormalisedDeploymentMode, LicenseDeploymentModes.Cloud, StringComparison.Ordinal);

    // ---------------------------------------------------------------------------------------------
    // State
    // ---------------------------------------------------------------------------------------------

    public async Task<ActivationStateSnapshot> GetStateAsync(CancellationToken cancellationToken)
    {
        var installationId = _settings.Value.InstallationId;
        var configured = !string.IsNullOrWhiteSpace(installationId);
        var phase = configured
            ? await ComputePhaseAsync(installationId, cancellationToken)
            : ActivationPhase.Completed;
        return new ActivationStateSnapshot(
            phase,
            _gate.Value.NormalisedDeploymentMode.ToLowerInvariant(),
            configured,
            string.Equals(
                _keyOptions.Value.ProviderName,
                WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                StringComparison.Ordinal),
            IsCloud);
    }

    /// <summary>
    /// Pure function of durable state (no cache): Unlicensed = no license row of any state, no user and no
    /// company; BootstrapPending = a Current usable license, no consumed enrollment and no user outside the
    /// provisioned administrators; everything else is closed to anonymous callers.
    /// </summary>
    internal async Task<ActivationPhase> ComputePhaseAsync(string installationId, CancellationToken cancellationToken)
    {
        var anyLicenseRow = await _database.InstalledLicenses.AsNoTracking()
            .AnyAsync(item => item.InstallationId == installationId, cancellationToken);
        var anyUser = await _database.Users.AsNoTracking().AnyAsync(cancellationToken);
        var anyCompany = await _database.Companies.AsNoTracking().AnyAsync(cancellationToken);

        if (!anyLicenseRow && !anyUser && !anyCompany)
            return ActivationPhase.Unlicensed;

        var hasCurrent = anyLicenseRow && await _database.InstalledLicenses.AsNoTracking().AnyAsync(
            item => item.InstallationId == installationId && item.State == Domain.InstalledLicense.StateCurrent,
            cancellationToken);
        if (!hasCurrent)
            return ActivationPhase.Completed;

        var consumed = await _database.ProvisioningRequestClaims.AsNoTracking()
            .AnyAsync(claim => claim.InstallationId == installationId && claim.EnrollmentConsumedAtUtc != null, cancellationToken);
        if (consumed)
            return ActivationPhase.Completed;

        var provisionedAdmins = _database.ProvisioningRequestClaims.AsNoTracking()
            .Where(claim => claim.InstallationId == installationId)
            .Select(claim => claim.AdminUserId);
        var foreignUser = await _database.Users.AsNoTracking()
            .AnyAsync(user => !provisionedAdmins.Contains(user.Id), cancellationToken);
        if (foreignUser)
            return ActivationPhase.Completed;

        var runtime = await _stateService.ResolveAsync(cancellationToken);
        return runtime.State == LicenseRuntimeState.Active
            ? ActivationPhase.BootstrapPending
            : ActivationPhase.RecoveryRequired;
    }

    // ---------------------------------------------------------------------------------------------
    // Activation
    // ---------------------------------------------------------------------------------------------

    public async Task<CustomerActivationResult> ActivateAsync(
        string? bundleJson,
        bool confirmSoftwareProviderRisk,
        string? remoteIpAddress,
        CancellationToken cancellationToken)
    {
        // Cheap, write-free refusals come first.
        if (IsCloud)
            return CustomerActivationResult.Failure("activation_cloud_blocked");

        var installationId = _settings.Value.InstallationId;
        if (string.IsNullOrWhiteSpace(installationId) || installationId.Length > 128)
            return CustomerActivationResult.Failure("installation_not_configured");

        if (!CustomerActivationBundle.TryParse(bundleJson, out var bundle) || bundle is null ||
            bundle.FormatVersion != CustomerActivationBundle.CurrentFormatVersion ||
            string.IsNullOrWhiteSpace(bundle.LicenseEnvelopeJson) ||
            bundle.RevocationSnapshot is null ||
            bundle.ProvisioningPackages is not { Count: > 0 } packages ||
            packages.Count > CustomerActivationBundle.MaximumProvisioningPackages ||
            packages.Any(package => package is null))
            return CustomerActivationResult.Failure("activation_bundle_invalid");

        if (!await ProcessGate.WaitAsync(0, cancellationToken))
            return CustomerActivationResult.Failure("activation_busy");

        var sqlLockHeld = false;
        var connectionOpened = false;
        try
        {
            if (_database.Database.IsSqlServer())
            {
                // A session-owned applock belongs to the physical connection. OpenConnectionAsync keeps this
                // context's connection checked out of the pool for the whole flow, so no other request can
                // reuse it. The lock is ALWAYS released explicitly in the finally block below (sp_releaseapplock)
                // before the connection returns to the pool; pooling's sp_reset_connection is only a backstop.
                await _database.Database.OpenConnectionAsync(cancellationToken);
                connectionOpened = true;
                sqlLockHeld = await TryAcquireSqlLockAsync(cancellationToken);
                if (!sqlLockHeld)
                    return CustomerActivationResult.Failure("activation_busy");
            }

            return await ActivateLockedAsync(
                bundle, packages, installationId, confirmSoftwareProviderRisk, remoteIpAddress, cancellationToken);
        }
        finally
        {
            if (sqlLockHeld)
                await ReleaseSqlLockQuietlyAsync();
            if (connectionOpened)
                await _database.Database.CloseConnectionAsync();
            ProcessGate.Release();
        }
    }

    private async Task<CustomerActivationResult> ActivateLockedAsync(
        CustomerActivationBundle bundle,
        IReadOnlyList<CustomerProvisioningPackage> packages,
        string installationId,
        bool confirmSoftwareProviderRisk,
        string? remoteIpAddress,
        CancellationToken cancellationToken)
    {
        // The phase is evaluated INSIDE the lock: there is no check-then-act window between two requests.
        var phase = await ComputePhaseAsync(installationId, cancellationToken);
        if (phase is not (ActivationPhase.Unlicensed or ActivationPhase.BootstrapPending))
            return await RejectAsync("activation_closed", phase, remoteIpAddress, cancellationToken);

        // ---- write-free pre-validation (no state is changed before everything below has passed) ----
        LicenseEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<LicenseEnvelope>(
                bundle.LicenseEnvelopeJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException)
        {
            envelope = null;
        }

        if (envelope is null || string.IsNullOrWhiteSpace(envelope.PayloadJson))
            return await RejectAsync("activation_bundle_invalid", phase, remoteIpAddress, cancellationToken);

        // Individual (scope-only) licenses cannot be provisioned until AccountingScope exists (D-141 PR-5).
        // The classification reads the still-untrusted payload bytes and can only ever REJECT: a forged
        // classification gains nothing, because the signature check below covers those exact bytes.
        if (IsIndividualScopePayload(envelope.PayloadJson))
            return await RejectAsync("activation_individual_scope_not_supported", phase, remoteIpAddress, cancellationToken);

        var preValidation = ActivatorUtilities.CreateInstance<LicenseEnvelopeValidator>(_services)
            .Validate(envelope, installationId);
        if (!preValidation.Success || preValidation.Payload is null)
            return await RejectAsync(preValidation.ErrorCode ?? "license_validation_failed", phase, remoteIpAddress, cancellationToken);

        var license = preValidation.Payload;
        var entitledReferences = (license.CompanyEntitlements ?? Array.Empty<CompanyLicenseEntitlement?>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.CompanyReference))
            .Select(item => item!.CompanyReference)
            .ToHashSet(StringComparer.Ordinal);
        if (entitledReferences.Count == 0)
            return await RejectAsync("activation_binding_mismatch", phase, remoteIpAddress, cancellationToken);

        var verified = new List<(CustomerProvisioningPackage Package, CustomerProvisioningPayload Payload)>();
        var seenRequests = new HashSet<string>(StringComparer.Ordinal);
        var seenCompanies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var package in packages)
        {
            if (!_packageVerifier.TryVerify(package, out var payload, out var packageError) || payload is null)
                return await RejectAsync(string.IsNullOrWhiteSpace(packageError) ? "activation_bundle_invalid" : packageError,
                    phase, remoteIpAddress, cancellationToken);

            // Cross binding: the package must belong to THIS license and to a company it entitles.
            if (!string.Equals(payload.LicenseId, license.LicenseId, StringComparison.Ordinal) ||
                payload.Sequence != license.Sequence ||
                string.IsNullOrWhiteSpace(payload.CompanyReference) ||
                !entitledReferences.Contains(payload.CompanyReference))
                return await RejectAsync("activation_binding_mismatch", phase, remoteIpAddress, cancellationToken);

            if (!seenRequests.Add(payload.RequestId) || !seenCompanies.Add(payload.CompanyReference))
                return await RejectAsync("activation_bundle_invalid", phase, remoteIpAddress, cancellationToken);

            // Write-free entitlement check (the same rule the provisioning apply step enforces later): a package asking for
            // a subsystem the signed license does not grant must be refused BEFORE the license is imported, so a rejected
            // bundle never leaves a license without its company behind.
            if (!CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(
                    license, payload.CompanyReference, payload.Subsystems, _timeProvider.GetUtcNow()))
                return await RejectAsync("provisioning_not_entitled_for_company", phase, remoteIpAddress, cancellationToken);

            verified.Add((package, payload));
        }

        if (CustomerCompanyEntitlementResolver.GetMaxCompanies(license) is { } maxCompanies && verified.Count > maxCompanies)
            return await RejectAsync("provisioning_company_capacity_exceeded", phase, remoteIpAddress, cancellationToken);

        if (!TryReadSnapshotIssuedAt(bundle.RevocationSnapshot!, out var snapshotIssuedAt))
            return await RejectAsync("activation_bundle_invalid", phase, remoteIpAddress, cancellationToken);
        if (snapshotIssuedAt < license.IssuedAtUtc - SnapshotClockSkew)
            return await RejectAsync("activation_snapshot_older_than_license", phase, remoteIpAddress, cancellationToken);

        // A pending installation accepts only the very same license: the anonymous path never replaces one.
        if (phase == ActivationPhase.BootstrapPending)
        {
            var current = await _database.InstalledLicenses.AsNoTracking()
                .SingleOrDefaultAsync(item =>
                    item.InstallationId == installationId && item.State == Domain.InstalledLicense.StateCurrent,
                    cancellationToken);
            if (current is null ||
                !string.Equals(current.EnvelopeJson, bundle.LicenseEnvelopeJson, StringComparison.Ordinal))
                return await RejectAsync("activation_closed", phase, remoteIpAddress, cancellationToken);
        }

        // ---- ordered, idempotent steps (D-142 decision 3) ----
        ActivationRevocationStepResult revocation;
        try
        {
            revocation = await _revocationStep.ApplyAsync(bundle.RevocationSnapshot!, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError("Activation revocation step failed. ExceptionType={ExceptionType}.", exception.GetType().FullName);
            revocation = ActivationRevocationStepResult.Failed(UnavailableActivationRevocationStep.ErrorCode);
        }

        if (!revocation.Success)
            return await RejectAsync(
                revocation.ErrorCode ?? UnavailableActivationRevocationStep.ErrorCode, phase, remoteIpAddress, cancellationToken);

        var hasIdentity = await _database.InstallationIdentities.AsNoTracking().AnyAsync(
            item => item.InstallationId == installationId && item.State == Domain.InstallationIdentity.StateCurrent,
            cancellationToken);
        if (!hasIdentity)
        {
            var enrolled = await _identityEnrollment.EnrollAsync(
                null, confirmSoftwareProviderRisk, cancellationToken,
                CustomerInstallationIdentityEnrollmentService.SystemActorLabel);
            if (!enrolled.Success)
                return await RejectAsync(
                    enrolled.ErrorCode ?? "installation_identity_key_unavailable", phase, remoteIpAddress, cancellationToken);
        }

        var import = await _importService.ImportAsync(
            bundle.LicenseEnvelopeJson!, installationId, null, cancellationToken);
        if (!import.Success)
            return await RejectAsync(import.ErrorCode ?? "license_validation_failed", phase, remoteIpAddress, cancellationToken);

        var companies = new List<ActivatedCompany>();
        var anyNew = !import.AlreadyInstalled;
        foreach (var (package, payload) in verified)
        {
            var applied = await _provisioningApply.ApplyAsync(package, cancellationToken);
            if (!applied.Success)
                return await RejectAsync(applied.ErrorCode ?? "provisioning_apply_failed", phase, remoteIpAddress, cancellationToken);

            if (!applied.Replayed)
                anyNew = true;
            companies.Add(new ActivatedCompany(
                payload.CompanyReference!, payload.CompanyName, payload.InitialAdminUserName, applied.EnrollmentToken));
        }

        if (anyNew)
            await WriteAuditQuietlyAsync(
                "InstallationActivationApplied", phase, null, remoteIpAddress,
                new { companies = companies.Count, licenseSequence = license.Sequence }, cancellationToken);

        return new CustomerActivationResult(
            true, null, !anyNew, preValidation.Status.ToString(), companies);
    }

    // ---------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------

    private static bool IsIndividualScopePayload(string payloadJson)
    {
        if (!CanonicalJson.TryParsePayload(payloadJson, out var payload, out _) || payload is null)
            CanonicalJson.TryParseCanonicalPayloadV3(payloadJson, out payload, out _);

        return payload?.Subjects is { } subjects &&
            subjects.Any(subject => subject is not null &&
                string.Equals(subject.SubjectKind, LicenseSubjectKinds.Individual, StringComparison.Ordinal));
    }

    private static bool TryReadSnapshotIssuedAt(OfflineRevocationListEnvelope snapshot, out DateTimeOffset issuedAt)
    {
        issuedAt = default;
        if (string.IsNullOrWhiteSpace(snapshot.PayloadJson) ||
            snapshot.PayloadJson.Length > OfflineRevocationListValidator.MaxPayloadJsonChars)
            return false;
        try
        {
            using var document = JsonDocument.Parse(snapshot.PayloadJson);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "issuedAtUtc", StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(
                        property.Value.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out issuedAt))
                    return true;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }

    private async Task<CustomerActivationResult> RejectAsync(
        string errorCode,
        ActivationPhase phase,
        string? remoteIpAddress,
        CancellationToken cancellationToken)
    {
        await WriteAuditQuietlyAsync(
            "InstallationActivationRejected", phase, errorCode, remoteIpAddress, null, cancellationToken);
        return CustomerActivationResult.Failure(errorCode);
    }

    /// <summary>Audit never carries file content, tokens or passwords; its failure never blocks the response.</summary>
    private async Task WriteAuditQuietlyAsync(
        string eventType,
        ActivationPhase phase,
        string? errorCode,
        string? remoteIpAddress,
        object? details,
        CancellationToken cancellationToken)
    {
        try
        {
            _database.ChangeTracker.Clear();
            _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
            {
                EventType = eventType,
                EntityType = "Installation",
                EntityId = System.Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(_settings.Value.InstallationId))).ToLowerInvariant(),
                OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                IpAddress = System.Net.IPAddress.TryParse(remoteIpAddress, out var address) ? address.ToString() : null,
                DetailsJson = JsonSerializer.Serialize(new
                {
                    errorCode,
                    phase = phase.ToString(),
                    channel = "anonymous-local",
                    details
                }, AuditJson)
            });
            await _database.SaveChangesAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException)
        {
            _logger.LogError("Could not persist activation audit event. ExceptionType={ExceptionType}.", exception.GetType().FullName);
            _database.ChangeTracker.Clear();
        }
    }

    private async Task<bool> TryAcquireSqlLockAsync(CancellationToken cancellationToken)
    {
        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
        await _database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Session', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", LockResource + ":" + _settings.Value.InstallationId),
                new SqlParameter("@timeout", SqlLockTimeoutMilliseconds)
            },
            cancellationToken);
        return result.Value is int code && code >= 0;
    }

    private async Task ReleaseSqlLockQuietlyAsync()
    {
        try
        {
            await _database.Database.ExecuteSqlRawAsync(
                "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';",
                new SqlParameter("@resource", LockResource + ":" + _settings.Value.InstallationId));
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or SqlException)
        {
            // The lock dies with the connection when it is closed right after; never mask the result.
            _logger.LogWarning("Could not release the activation lock explicitly. ExceptionType={ExceptionType}.", exception.GetType().FullName);
        }
    }
}
