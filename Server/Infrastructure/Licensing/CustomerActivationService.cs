using System.ComponentModel.DataAnnotations;
using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Infrastructure.Settings;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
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

/// <summary>Write-free answer about an activation file, given only after every signature and binding check passed.</summary>
public sealed record CustomerActivationInspection(
    bool Success,
    string? ErrorCode,
    string? CompanyName,
    bool RequiresAdministrator)
{
    public static CustomerActivationInspection Failure(string errorCode) => new(false, errorCode, null, false);
}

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

    private static readonly System.Text.RegularExpressions.Regex AdoptableInstallationId =
        new(@"\A[A-Za-z0-9._-]{8,64}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>
    /// One activation at a time per process; the SQL application lock extends this across processes. The
    /// background identity recovery (<see cref="InstallationIdentityRecoveryService"/>) writes the same binding
    /// and therefore takes the same gate for its check-and-save.
    /// </summary>
    internal static readonly SemaphoreSlim ProcessGate = new(1, 1);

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
    private readonly ApplicationSettings _applicationSettings;
    private readonly IServiceProvider _services;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CustomerActivationService> _logger;
    private readonly InstallationBindingStore _binding;
    private readonly IActivationKeyProvisioner _keys;
    private readonly IOptions<WindowsCngCustomerAcknowledgementSigningOptions> _signing;
    private readonly IConfiguration _configuration;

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
        ApplicationSettings applicationSettings,
        IServiceProvider services,
        TimeProvider timeProvider,
        ILogger<CustomerActivationService> logger,
        InstallationBindingStore binding,
        IActivationKeyProvisioner keys,
        IOptions<WindowsCngCustomerAcknowledgementSigningOptions> signing,
        IConfiguration configuration)
    {
        _binding = binding;
        _keys = keys;
        _signing = signing;
        _configuration = configuration;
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
        _applicationSettings = applicationSettings;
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
        var adopting = await CanAdoptIdentityAsync(cancellationToken);
        var configured = adopting || !string.IsNullOrWhiteSpace(installationId);
        var phase = adopting ? ActivationPhase.Unlicensed
            : configured ? await ComputePhaseAsync(installationId, cancellationToken)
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

    /// <summary>Cheap, write-free refusals that need neither the database nor any signature.</summary>
    private string? ReadBundle(string? bundleJson, out CustomerActivationBundle? bundle)
    {
        bundle = null;
        if (IsCloud)
            return "activation_cloud_blocked";

        if (!CustomerActivationBundle.TryParse(bundleJson, out bundle) || bundle is null ||
            bundle.FormatVersion != CustomerActivationBundle.CurrentFormatVersion ||
            string.IsNullOrWhiteSpace(bundle.LicenseEnvelopeJson) ||
            bundle.RevocationSnapshot is null ||
            bundle.ProvisioningPackages is not { Count: > 0 } packages ||
            packages.Count > CustomerActivationBundle.MaximumProvisioningPackages ||
            packages.Any(package => package is null))
            return "activation_bundle_invalid";

        return null;
    }

    /// <summary>Checks an activation file without writing anything, not even an audit row.</summary>
    public async Task<CustomerActivationInspection> InspectAsync(string? bundleJson, CancellationToken cancellationToken)
    {
        var refusal = ReadBundle(bundleJson, out var bundle);
        if (refusal is not null)
            return CustomerActivationInspection.Failure(refusal);

        var adopting = await CanAdoptIdentityAsync(cancellationToken);
        var installationId = _settings.Value.InstallationId;
        if (!adopting && !IsUsableInstallationId(installationId))
            return CustomerActivationInspection.Failure("installation_not_configured");
        var phase = adopting ? ActivationPhase.Unlicensed : await ComputePhaseAsync(installationId, cancellationToken);
        if (phase is not (ActivationPhase.Unlicensed or ActivationPhase.BootstrapPending))
            return CustomerActivationInspection.Failure("activation_closed");

        var (errorCode, checkedBundle) = await PreValidateAsync(bundle!, adopting, phase, cancellationToken);
        return checkedBundle is null
            ? CustomerActivationInspection.Failure(errorCode!)
            : new CustomerActivationInspection(
                true, null, checkedBundle.Packages[0].Payload.CompanyName, checkedBundle.RequiresAdministrator);
    }

    public async Task<CustomerActivationResult> ActivateAsync(
        string? bundleJson,
        bool confirmSoftwareProviderRisk,
        string? remoteIpAddress,
        CancellationToken cancellationToken,
        CustomerProvisioningAdministrator? administrator = null)
    {
        var refusal = ReadBundle(bundleJson, out var bundle);
        if (refusal is not null)
            return CustomerActivationResult.Failure(refusal);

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
                bundle!, administrator, confirmSoftwareProviderRisk, remoteIpAddress, cancellationToken);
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

    /// <param name="ExpiredSnapshotAccepted">
    /// The file's revocation snapshot has already expired and is accepted only because the license tolerates it
    /// (D-163): reported in the log and the activation audit, never silently.
    /// </param>
    private sealed record CheckedBundle(
        LicensePayload License,
        LicenseStatus LicenseStatus,
        IReadOnlyList<(CustomerProvisioningPackage Package, CustomerProvisioningPayload Payload)> Packages,
        CustomerProvisioningSettings Identity,
        bool ExpiredSnapshotAccepted)
    {
        public bool RequiresAdministrator => Packages.Any(item =>
            item.Payload.SchemaVersion == CustomerProvisioningPackageValidator.LocalAdministratorPayloadSchemaVersion);

        /// <summary>A perpetual Dedicated license is activated even with an expired revocation snapshot.</summary>
        public bool ToleratesExpiredSnapshot => ExpiredRevocationSnapshotTolerance.AppliesTo(License);
    }

    private static bool IsUsableInstallationId(string? installationId) =>
        !string.IsNullOrWhiteSpace(installationId) && installationId.Length <= 128;

    /// <summary>
    /// A server with no configured installation ID takes its identity from the first genuine activation file.
    /// Configuration always wins, and the adoption is final once any license row exists.
    /// </summary>
    private async Task<bool> CanAdoptIdentityAsync(CancellationToken cancellationToken)
    {
        var settings = _settings.Value;
        if (IsCloud || !string.IsNullOrWhiteSpace(settings.InstallationId) && !settings.InstallationIdFromBinding)
            return false;

        return !await _database.InstalledLicenses.AsNoTracking().AnyAsync(cancellationToken) &&
               !await _database.Users.AsNoTracking().AnyAsync(cancellationToken) &&
               !await _database.Companies.AsNoTracking().AnyAsync(cancellationToken);
    }

    /// <summary>
    /// Once an identity row or an accepted revocation state exists, the local keys and anchors belong to that
    /// installation ID; another file must not move them. Returns the refusal code, or null when the signed
    /// identity may be adopted.
    /// </summary>
    private async Task<string?> FindIdentityPinAsync(string installationId, CancellationToken cancellationToken)
    {
        // An identity row of any state names the installation its enrolled key belongs to.
        if (await _database.InstallationIdentities.AsNoTracking()
                .AnyAsync(item => item.InstallationId != installationId, cancellationToken))
            return "provisioning_installation_mismatch";

        var bound = _binding.Current;
        var boundToThis = bound is not null &&
                          string.Equals(bound.InstallationId, installationId, StringComparison.Ordinal);

        // A revocation state (ledger and rollback anchor) was accepted under the installation ID of the binding
        // saved before it; the anchor is protected with that ID. Only a binding naming this very ID proves the
        // state belongs to this file's installation: another binding pins the identity, and without any binding
        // (a lost data directory) nothing may be adopted — the binding is restored from the data-directory
        // backup, or the identity is configured explicitly.
        if (await _database.CustomerOfflineRevocationStates.AsNoTracking().AnyAsync(cancellationToken) && !boundToThis)
            return bound is null ? "installation_binding_missing" : "provisioning_installation_mismatch";

        return bound is not null && !boundToThis &&
               await _database.InstallationIdentities.AsNoTracking().AnyAsync(cancellationToken)
            ? "provisioning_installation_mismatch"
            : null;
    }

    /// <summary>The identity every signed package of the file agrees on; configured fields still win.</summary>
    private (string? ErrorCode, CustomerProvisioningSettings? Identity) ReadSignedIdentity(CustomerActivationBundle bundle)
    {
        string? installationId = null;
        string? customerReference = null;
        foreach (var package in bundle.ProvisioningPackages!)
        {
            if (!_packageVerifier.TryVerifySignature(package, out var payload, out var error) || payload is null)
                return (string.IsNullOrWhiteSpace(error) ? "activation_bundle_invalid" : error, null);
            if (installationId is not null &&
                (!string.Equals(installationId, payload.InstallationId, StringComparison.Ordinal) ||
                 !string.Equals(customerReference, payload.CustomerReference, StringComparison.Ordinal)))
                return ("activation_binding_mismatch", null);
            installationId = payload.InstallationId;
            customerReference = payload.CustomerReference;
        }

        // The shape Vendor issues and the local key names accept.
        if (installationId is null || !AdoptableInstallationId.IsMatch(installationId))
            return ("provisioning_installation_mismatch", null);

        var settings = _settings.Value;
        var configuredReference = settings.CustomerReferenceFromBinding ? string.Empty : settings.CustomerReference;
        var boundary = !settings.CustomerBoundaryIdFromBinding && settings.CustomerBoundaryId != Guid.Empty
            ? settings.CustomerBoundaryId
            : _binding.Current is { } previous && previous.InstallationId == installationId
                ? previous.CustomerBoundaryId
                : Guid.NewGuid();
        return (null, new CustomerProvisioningSettings
        {
            InstallationId = installationId,
            CustomerReference = string.IsNullOrWhiteSpace(configuredReference) ? customerReference! : configuredReference,
            CustomerBoundaryId = boundary,
            AllowAnyCustomerReference = settings.AllowAnyCustomerReference,
            RequireRegisteredTenant = settings.RequireRegisteredTenant
        });
    }

    /// <summary>
    /// Creates missing local keys (only while no identity row of any state exists) and remembers an adopted
    /// identity, updating the cached options so no restart is needed. Runs inside the activation lock.
    /// </summary>
    private async Task<string?> PrepareInstallationAsync(
        CustomerProvisioningSettings identity,
        bool adopting,
        bool confirmSoftwareProviderRisk,
        CancellationToken cancellationToken)
    {
        // With an identity row nothing is created, but the existing acknowledgement public half is read back.
        var createMissing = !await _database.InstallationIdentities.AsNoTracking().AnyAsync(cancellationToken);
        var keys = _keys.Ensure(identity.InstallationId, confirmSoftwareProviderRisk, createMissing);
        if (!keys.Success)
            return keys.ErrorCode ?? "installation_identity_key_unavailable";

        if (!adopting && keys.AcknowledgementPublicKey is null)
            return null;

        // A configured identity replaces an unreadable file; an adopted one never gets here with one.
        var previous = _binding.TryGetCurrent() is { } current && current.InstallationId == identity.InstallationId
            ? current
            : null;
        var binding = new InstallationBinding(
            InstallationBinding.CurrentFormatVersion,
            identity.InstallationId,
            identity.CustomerReference,
            identity.CustomerBoundaryId,
            keys.AcknowledgementKeyId ?? previous?.AcknowledgementKeyId,
            keys.AcknowledgementPublicKey ?? previous?.AcknowledgementPublicKey,
            keys.AcknowledgementProviderName ?? previous?.AcknowledgementProviderName);
        try
        {
            _binding.Save(binding);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogError("The installation binding could not be saved. ExceptionType={ExceptionType}.",
                exception.GetType().FullName);
            return "installation_binding_unavailable";
        }

        InstallationBindingOptionsSetup.Apply(_settings.Value, binding);
        InstallationBindingOptionsSetup.Apply(_signing.Value, binding, _configuration);
        return null;
    }

    /// <summary>Every signature and binding check of an activation file. Writes nothing.</summary>
    private async Task<(string? ErrorCode, CheckedBundle? Bundle)> PreValidateAsync(
        CustomerActivationBundle bundle,
        bool adopting,
        ActivationPhase phase,
        CancellationToken cancellationToken)
    {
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
            return ("activation_bundle_invalid", null);

        // Individual (scope-only) licenses cannot be provisioned until AccountingScope exists (D-141 PR-5).
        // The classification reads the still-untrusted payload bytes and can only ever REJECT: a forged
        // classification gains nothing, because the signature check below covers those exact bytes.
        if (IsIndividualScopePayload(envelope.PayloadJson))
            return ("activation_individual_scope_not_supported", null);

        // Packages first: their verifier names a file of another customer or installation precisely, which the
        // license validator cannot.
        var identity = _settings.Value;
        if (adopting)
        {
            var (identityError, signed) = ReadSignedIdentity(bundle);
            if (signed is null)
                return (identityError, null);
            if (await FindIdentityPinAsync(signed.InstallationId, cancellationToken) is { } pinError)
                return (pinError, null);
            identity = signed;
        }

        var installationId = identity.InstallationId;
        var verified = new List<(CustomerProvisioningPackage Package, CustomerProvisioningPayload Payload)>();
        foreach (var package in bundle.ProvisioningPackages!)
        {
            if (!_packageVerifier.TryVerify(package!, identity, out var payload, out var packageError) || payload is null)
                return (string.IsNullOrWhiteSpace(packageError) ? "activation_bundle_invalid" : packageError, null);
            verified.Add((package!, payload));
        }

        var preValidation = ActivatorUtilities.CreateInstance<LicenseEnvelopeValidator>(_services)
            .Validate(envelope, installationId);
        if (!preValidation.Success || preValidation.Payload is null)
            return (preValidation.ErrorCode ?? "license_validation_failed", null);

        var license = preValidation.Payload;
        var entitledReferences = (license.CompanyEntitlements ?? Array.Empty<CompanyLicenseEntitlement?>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.CompanyReference))
            .Select(item => item!.CompanyReference)
            .ToHashSet(StringComparer.Ordinal);
        if (entitledReferences.Count == 0)
            return ("activation_binding_mismatch", null);

        // A locally typed administrator belongs to one company: a v6 package must be alone in its bundle.
        if (verified.Count > 1 && verified.Any(item =>
                item.Payload.SchemaVersion == CustomerProvisioningPackageValidator.LocalAdministratorPayloadSchemaVersion))
            return ("activation_bundle_invalid", null);

        var seenRequests = new HashSet<string>(StringComparer.Ordinal);
        var seenCompanies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, payload) in verified)
        {
            // Cross binding: the package must belong to THIS license and to a company it entitles.
            if (!string.Equals(payload.LicenseId, license.LicenseId, StringComparison.Ordinal) ||
                payload.Sequence != license.Sequence ||
                string.IsNullOrWhiteSpace(payload.CompanyReference) ||
                !entitledReferences.Contains(payload.CompanyReference))
                return ("activation_binding_mismatch", null);

            if (!seenRequests.Add(payload.RequestId) || !seenCompanies.Add(payload.CompanyReference))
                return ("activation_bundle_invalid", null);

            // Write-free entitlement check (the same rule the provisioning apply step enforces later): a package asking for
            // a subsystem the signed license does not grant must be refused BEFORE the license is imported, so a rejected
            // bundle never leaves a license without its company behind.
            if (!CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(
                    license, payload.CompanyReference, payload.Subsystems, _timeProvider.GetUtcNow()))
                return ("provisioning_not_entitled_for_company", null);
        }

        if (CustomerCompanyEntitlementResolver.GetMaxCompanies(license) is { } maxCompanies && verified.Count > maxCompanies)
            return ("provisioning_company_capacity_exceeded", null);

        if (!TryReadSnapshotInstant(bundle.RevocationSnapshot!, "issuedAtUtc", out var snapshotIssuedAt))
            return ("activation_bundle_invalid", null);
        if (snapshotIssuedAt < license.IssuedAtUtc - SnapshotClockSkew)
            return ("activation_snapshot_older_than_license", null);

        var tolerateExpired = ExpiredRevocationSnapshotTolerance.AppliesTo(license);
        var snapshotCheck = await RunRevocationStepAsync(
            () => tolerateExpired
                ? _revocationStep.VerifyAllowingExpiredAsync(bundle.RevocationSnapshot!, cancellationToken)
                : _revocationStep.VerifyAsync(bundle.RevocationSnapshot!, cancellationToken));
        if (!snapshotCheck.Success)
            return (snapshotCheck.ErrorCode ?? UnavailableActivationRevocationStep.ErrorCode, null);
        // Read only after the signature check above. Applying it would leave a revocation state and no license.
        if (SnapshotRevokes(bundle.RevocationSnapshot!, license.LicenseId))
            return ("license_revoked", null);
        // Only the tolerance (D-163) lets an expired snapshot through the check above; that acceptance is reported.
        var expiredSnapshotAccepted = tolerateExpired &&
            TryReadSnapshotInstant(bundle.RevocationSnapshot!, "expiresAtUtc", out var snapshotExpiresAt) &&
            snapshotExpiresAt <= _timeProvider.GetUtcNow();

        // A pending installation accepts only the very same license: the anonymous path never replaces one.
        if (phase == ActivationPhase.BootstrapPending)
        {
            var current = await _database.InstalledLicenses.AsNoTracking()
                .SingleOrDefaultAsync(item =>
                    item.InstallationId == installationId && item.State == Domain.InstalledLicense.StateCurrent,
                    cancellationToken);
            if (current is null ||
                !string.Equals(current.EnvelopeJson, bundle.LicenseEnvelopeJson, StringComparison.Ordinal))
                return ("activation_closed", null);
        }

        return (null, new CheckedBundle(license, preValidation.Status, verified, identity, expiredSnapshotAccepted));
    }

    private async Task<ActivationRevocationStepResult> RunRevocationStepAsync(
        Func<Task<ActivationRevocationStepResult>> step)
    {
        try
        {
            return await step();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError("Activation revocation step failed. ExceptionType={ExceptionType}.", exception.GetType().FullName);
            return ActivationRevocationStepResult.Failed(UnavailableActivationRevocationStep.ErrorCode);
        }
    }

    /// <summary>
    /// The policy of every new account, plus one rule: the configured Infrastructure name always signs in as that
    /// account, so a company administrator with the same name could never sign in.
    /// </summary>
    private string? FindAdministratorError(CustomerProvisioningAdministrator administrator)
    {
        var userName = administrator.UserName.Trim();
        var email = administrator.Email.Trim();
        if (!new RegularExpressionAttribute(Constants.RegularExpression.Username).IsValid(userName) ||
            userName.Length is < Constants.MinLength.Username or > Constants.MaxLength.Username ||
            string.Equals(userName, _applicationSettings.MasterUsername, StringComparison.OrdinalIgnoreCase) ||
            email.Length is 0 or > Constants.MaxLength.EmailAddress ||
            !new RegularExpressionAttribute(Constants.RegularExpression.EmailAddress).IsValid(email) ||
            !System.Net.Mail.MailAddress.TryCreate(email, out _))
            return "activation_administrator_invalid";

        var password = administrator.Password;
        if (string.IsNullOrWhiteSpace(password) ||
            password.Length < Constants.MinLength.UserPassword ||
            password.Length > Constants.MaxLength.UserPassword ||
            password.Any(char.IsControl) ||
            !new ViewModels.Validation.NotCommonPasswordAttribute().IsValid(password))
            return "activation_password_policy";

        return null;
    }

    private async Task<CustomerActivationResult> ActivateLockedAsync(
        CustomerActivationBundle bundle,
        CustomerProvisioningAdministrator? administrator,
        bool confirmSoftwareProviderRisk,
        string? remoteIpAddress,
        CancellationToken cancellationToken)
    {
        // The phase is evaluated INSIDE the lock: there is no check-then-act window between two requests.
        var adopting = await CanAdoptIdentityAsync(cancellationToken);
        var installationId = _settings.Value.InstallationId;
        if (!adopting && !IsUsableInstallationId(installationId))
            return CustomerActivationResult.Failure("installation_not_configured");
        var phase = adopting ? ActivationPhase.Unlicensed : await ComputePhaseAsync(installationId, cancellationToken);
        if (phase is not (ActivationPhase.Unlicensed or ActivationPhase.BootstrapPending))
            return await RejectAsync("activation_closed", phase, remoteIpAddress, cancellationToken);

        // ---- write-free pre-validation (no state is changed before everything below has passed) ----
        var (checkError, checkedBundle) = await PreValidateAsync(bundle, adopting, phase, cancellationToken);
        if (checkedBundle is null)
            return await RejectAsync(checkError!, phase, remoteIpAddress, cancellationToken);
        var (license, licenseStatus, verified, identity, _) = checkedBundle;
        installationId = identity.InstallationId;

        // An administrator refusal is the typing user's to correct: it writes nothing at all.
        var administratorError = checkedBundle.RequiresAdministrator
            ? administrator is null ? "activation_administrator_required" : FindAdministratorError(administrator)
            : administrator is null ? null : "activation_administrator_invalid";
        if (administratorError is not null)
        {
            _logger.LogWarning("First activation refused: {ErrorCode}.", administratorError);
            return CustomerActivationResult.Failure(administratorError);
        }

        // A taken name or e-mail is also the typing user's to correct, so it is refused here, before any key,
        // binding, revocation state or license exists; the apply step repeats the check inside its transaction.
        if (checkedBundle.RequiresAdministrator &&
            await _provisioningApply.CheckAdministratorAvailableAsync(
                administrator!.UserName, administrator.Email, cancellationToken) is not null)
        {
            _logger.LogWarning("First activation refused: {ErrorCode}.", "activation_administrator_invalid");
            return CustomerActivationResult.Failure("activation_administrator_invalid");
        }

        var prepareError = await PrepareInstallationAsync(identity, adopting, confirmSoftwareProviderRisk, cancellationToken);
        // The operator's to answer: nothing is written, the same file is sent again with the consent.
        if (prepareError == WindowsCngActivationKeyProvisioner.ConsentRequired)
            return CustomerActivationResult.Failure(prepareError);
        if (prepareError is not null)
            return await RejectAsync(prepareError, phase, remoteIpAddress, cancellationToken);

        // Without a working acknowledgement signer the apply step cannot finish, so stop before the first database
        // write. The probe signs with this installation's acknowledgement key and verifies against the public half
        // the binding publishes, so it can only run once that key and binding exist (the key provisioner has
        // already proven the key signs). What a refusal here leaves behind is the provisional, secret-free binding
        // and the local keys: both are reused unchanged by the next attempt with the same file, and until a
        // license row exists another genuine file may still replace the binding (D-164).
        var signerError = await _provisioningApply.CheckAcknowledgementSignerAsync(cancellationToken);
        if (signerError is not null)
        {
            if (adopting)
                _logger.LogWarning(
                    "First activation stopped at the acknowledgement signer check ({ErrorCode}); the provisional installation binding and local keys stay for the next attempt.",
                    signerError);
            return await RejectAsync(signerError, phase, remoteIpAddress, cancellationToken);
        }

        // ---- ordered, idempotent steps (D-142 decision 3) ----
        if (checkedBundle.ExpiredSnapshotAccepted)
            _logger.LogWarning(
                "First activation accepts an EXPIRED offline revocation snapshot because the license is perpetual and Dedicated (D-163). " +
                "Revocations issued after that snapshot take effect only when a newer snapshot is imported. LicenseSequence={LicenseSequence}.",
                license.Sequence);
        var revocation = await RunRevocationStepAsync(
            () => checkedBundle.ToleratesExpiredSnapshot
                ? _revocationStep.ApplyAllowingExpiredAsync(bundle.RevocationSnapshot!, cancellationToken)
                : _revocationStep.ApplyAsync(bundle.RevocationSnapshot!, cancellationToken));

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
            var applied = await _provisioningApply.ApplyAsync(
                package, cancellationToken, checkedBundle.RequiresAdministrator ? administrator : null);
            if (!applied.Success)
            {
                var applyError = checkedBundle.RequiresAdministrator &&
                    applied.ErrorCode == CustomerProvisioningApplyService.AdministratorConflict
                    ? "activation_administrator_invalid"
                    : applied.ErrorCode ?? "provisioning_apply_failed";
                return await RejectAsync(applyError, phase, remoteIpAddress, cancellationToken);
            }

            if (!applied.Replayed)
                anyNew = true;
            companies.Add(new ActivatedCompany(
                payload.CompanyReference!, payload.CompanyName,
                payload.InitialAdminUserName ?? administrator!.UserName.Trim(), applied.EnrollmentToken));
        }

        if (anyNew)
            await WriteAuditQuietlyAsync(
                "InstallationActivationApplied", phase, null, remoteIpAddress,
                new
                {
                    companies = companies.Count,
                    licenseSequence = license.Sequence,
                    expiredSnapshotAccepted = checkedBundle.ExpiredSnapshotAccepted
                }, cancellationToken);

        return new CustomerActivationResult(
            true, null, !anyNew, licenseStatus.ToString(), companies);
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

    /// <summary>Reads one instant (<c>issuedAtUtc</c>, <c>expiresAtUtc</c>) of the snapshot list, before or after its signature check.</summary>
    private static bool TryReadSnapshotInstant(OfflineRevocationListEnvelope snapshot, string propertyName, out DateTimeOffset instant)
    {
        instant = default;
        if (string.IsNullOrWhiteSpace(snapshot.PayloadJson) ||
            snapshot.PayloadJson.Length > OfflineRevocationListValidator.MaxPayloadJsonChars)
            return false;
        try
        {
            using var document = JsonDocument.Parse(snapshot.PayloadJson);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase) &&
                    property.Value.ValueKind == JsonValueKind.String &&
                    DateTimeOffset.TryParse(
                        property.Value.GetString(), CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal, out instant))
                    return true;
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }

    private static bool SnapshotRevokes(OfflineRevocationListEnvelope snapshot, string licenseId)
    {
        using var document = JsonDocument.Parse(snapshot.PayloadJson);
        return document.RootElement.TryGetProperty("revokedLicenseIds", out var revoked) &&
               revoked.ValueKind == JsonValueKind.Array &&
               revoked.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.String &&
                   string.Equals(item.GetString(), licenseId, StringComparison.Ordinal));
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
                new SqlParameter("@resource", LockResource),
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
                new SqlParameter("@resource", LockResource));
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or SqlException)
        {
            // The lock dies with the connection when it is closed right after; never mask the result.
            _logger.LogWarning("Could not release the activation lock explicitly. ExceptionType={ExceptionType}.", exception.GetType().FullName);
        }
    }
}
