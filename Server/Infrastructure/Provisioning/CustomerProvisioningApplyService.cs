using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Provisioning;

public sealed record CustomerProvisioningAcknowledgementSigningResult(
    bool Success,
    string? KeyId,
    string? SignatureBase64,
    string? ErrorCode);

/// <summary>
/// Customer-side acknowledgement signer. Production implementations must delegate to an
/// independently configured protected signing provider; this interface never owns key material.
/// </summary>
public interface ICustomerProvisioningAcknowledgementSigningProvider
{
    Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalAcknowledgementUtf8,
        CancellationToken cancellationToken);
}

/// <summary>Safe default: customer acknowledgements cannot be signed until a protected provider is configured.</summary>
public sealed class UnavailableCustomerProvisioningAcknowledgementSigningProvider
    : ICustomerProvisioningAcknowledgementSigningProvider
{
    public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
        ReadOnlyMemory<byte> canonicalAcknowledgementUtf8,
        CancellationToken cancellationToken) =>
        Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
            false, null, null, "provisioning_acknowledgement_signer_unavailable"));
}

/// <summary>
/// The first administrator of a schema v6 package, typed by the customer and already validated by the caller.
/// Deliberately not a record: a generated <c>ToString</c> would print the password.
/// </summary>
public sealed class CustomerProvisioningAdministrator(string userName, string email, string password)
{
    public string UserName { get; } = userName;
    public string Email { get; } = email;
    public string Password { get; } = password;
}

public sealed record CustomerProvisioningApplyResult(
    bool Success,
    bool Replayed,
    string? ErrorCode,
    CustomerProvisioningAcknowledgementEnvelope? Acknowledgement,
    string? EnrollmentToken);

public sealed record CustomerProvisioningEnrollmentResult(bool Success, string? ErrorCode);
public sealed record CustomerProvisioningTokenReissueResult(bool Success, string? ErrorCode, string? EnrollmentToken);

/// <summary>
/// Applies a verified provisioning package in one customer-database transaction.
/// Raw enrollment tokens exist only in memory until the successful response is returned.
/// </summary>
public sealed class CustomerProvisioningApplyService
{
    // Provisioning and enrollment are rare, operator-driven actions. Each one takes a transaction-scoped
    // application lock first, so concurrent duplicates queue instead of deadlocking under SERIALIZABLE.
    private const string ApplyLockResource = "faranou:provisioning:apply";
    private const string EnrollmentLockResource = "faranou:provisioning:enrollment";
    private const int LockTimeoutMilliseconds = 15_000;

    private const string SignerUnavailable = "provisioning_acknowledgement_signer_unavailable";
    private const string SignerKeyUntrusted = "provisioning_acknowledgement_signer_key_untrusted";
    private const string SignatureInvalid = "provisioning_acknowledgement_signature_invalid";

    // Company-bound (schema v5) rejection codes; stable, non-sensitive, replayed exactly like every
    // other stored rejection. Issue #392 / D-059 §14.
    private const string LicenseNotInstalled = "provisioning_license_not_installed";
    private const string NotEntitledForCompany = "provisioning_not_entitled_for_company";
    private const string CompanyReferenceConflict = "provisioning_company_reference_conflict";
    private const string CompanyCapacityExceeded = "provisioning_company_capacity_exceeded";

    // Schema v6 carries no administrator: only the first activation can supply one.
    public const string AdministratorRequired = "provisioning_administrator_required";
    public const string AdministratorConflict = "provisioning_initial_admin_conflict";
    private const string LicenseUnavailable = "provisioning_license_unavailable";

    // D-089: CustomerReference -> Tenant resolution fails closed without auto-creating a Tenant.
    public const string TenantNotFound = "provisioning_tenant_not_found";

    private static readonly TimeSpan EnrollmentLifetime = TimeSpan.FromMinutes(30);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly Data.DatabaseContext _database;
    private readonly CustomerProvisioningPackageVerifier _verifier;
    private readonly ICustomerProvisioningAcknowledgementSigningProvider _acknowledgementSigner;
    private readonly ICustomerProvisioningAcknowledgementTrustStore _acknowledgementTrustStore;
    private readonly ILogger<CustomerProvisioningApplyService> _logger;
    private readonly CustomerProvisioningSettings _settings;
    private readonly Security.PasswordHashService _passwordHasher;
    private readonly TimeProvider _timeProvider;
    private readonly Tenancy.TrustedTenantResolver? _tenantResolver;
    private readonly Microsoft.AspNetCore.Http.IHttpContextAccessor? _httpContextAccessor;
    private readonly Licensing.ICustomerLicenseRuntimeEvaluator? _licenseEvaluator;
    private readonly Licensing.ICompanySeatEnforcementService? _seatEnforcement;
    private readonly Licensing.CompanySeatEnforcementOptions? _seatEnforcementOptions;

    public CustomerProvisioningApplyService(
        Data.DatabaseContext database,
        CustomerProvisioningPackageVerifier verifier,
        ICustomerProvisioningAcknowledgementSigningProvider acknowledgementSigner,
        ICustomerProvisioningAcknowledgementTrustStore acknowledgementTrustStore,
        IOptions<CustomerProvisioningSettings> settings,
        Security.PasswordHashService passwordHasher,
        TimeProvider timeProvider,
        ILogger<CustomerProvisioningApplyService> logger,
        Tenancy.TrustedTenantResolver? tenantResolver = null,
        Microsoft.AspNetCore.Http.IHttpContextAccessor? httpContextAccessor = null,
        Licensing.ICustomerLicenseRuntimeEvaluator? licenseEvaluator = null,
        Licensing.ICompanySeatEnforcementService? seatEnforcement = null,
        IOptions<Licensing.CompanySeatEnforcementOptions>? seatEnforcementOptions = null)
    {
        _database = database;
        _verifier = verifier;
        _acknowledgementSigner = acknowledgementSigner;
        _acknowledgementTrustStore = acknowledgementTrustStore;
        _logger = logger;
        _settings = settings.Value;
        _passwordHasher = passwordHasher;
        _timeProvider = timeProvider;
        _tenantResolver = tenantResolver;
        _httpContextAccessor = httpContextAccessor;
        _licenseEvaluator = licenseEvaluator;
        _seatEnforcement = seatEnforcement;
        _seatEnforcementOptions = seatEnforcementOptions?.Value;
    }

    /// <summary>
    /// Write-free preview of the administrator conflict rule the apply step enforces inside its transaction, for a
    /// locally typed first administrator (schema v6): the user corrects a taken name or e-mail BEFORE anything of the
    /// activation is persisted. Same scope as that check: the name within the package's tenant, the e-mail across the
    /// server. Returns <see cref="AdministratorConflict"/> or null.
    /// </summary>
    public async Task<string?> CheckAdministratorAvailableAsync(
        string userName, string email, string customerReference, CancellationToken cancellationToken)
    {
        var normalizedUserName = (userName ?? string.Empty).Trim().ToLowerInvariant();
        var normalizedEmail = (email ?? string.Empty).Trim().ToLowerInvariant();
        var tenantId = (await _database.Tenants.AsNoTracking()
            .SingleOrDefaultAsync(tenant => tenant.CustomerReference == customerReference, cancellationToken))?.Id;
        var taken = await _database.Users.AsNoTracking().AnyAsync(user =>
                (user.TenantId == tenantId && user.Username != null && user.Username.ToLower() == normalizedUserName) ||
                user.EmailAddress.ToLower() == normalizedEmail,
            cancellationToken);
        return taken ? AdministratorConflict : null;
    }

    /// <summary>
    /// Proves, without writing anything, that the acknowledgement signer works and that its key is trusted, so a
    /// caller can stop before it changes state that an unsignable apply would leave half done. The signed bytes
    /// are not acknowledgement JSON and can never be accepted as one.
    /// </summary>
    public async Task<string?> CheckAcknowledgementSignerAsync(CancellationToken cancellationToken)
    {
        var probe = Encoding.UTF8.GetBytes("faranou:acknowledgement-signer-probe:v1:" + Guid.NewGuid().ToString("N"));
        CustomerProvisioningAcknowledgementSigningResult signing;
        try
        {
            signing = await _acknowledgementSigner.SignAsync(probe, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.LogError(
                "The acknowledgement signing provider failed with {ExceptionType}.", exception.GetType().Name);
            return SignerUnavailable;
        }

        if (signing is null || !signing.Success || string.IsNullOrWhiteSpace(signing.KeyId) ||
            string.IsNullOrWhiteSpace(signing.SignatureBase64))
            return SignerUnavailable;
        if (!_acknowledgementTrustStore.TryGetPublicKey(signing.KeyId, out var trustedPublicKey))
            return SignerKeyUntrusted;

        try
        {
            using var publicKey = ECDsa.Create();
            publicKey.ImportSubjectPublicKeyInfo(trustedPublicKey, out _);
            return publicKey.VerifyData(
                probe, System.Convert.FromBase64String(signing.SignatureBase64), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? null
                : SignatureInvalid;
        }
        catch (Exception exception) when (exception is FormatException or CryptographicException)
        {
            return SignatureInvalid;
        }
    }

    public async Task<CustomerProvisioningApplyResult> ApplyAsync(
        CustomerProvisioningPackage package,
        CancellationToken cancellationToken,
        CustomerProvisioningAdministrator? administrator = null)
    {
        try
        {
            return await ApplyOnceAsync(package, administrator, cancellationToken);
        }
        catch (Exception exception) when (Licensing.CompanySeatConcurrency.IsRetryableFailure(exception))
        {
            // Deadlock victim or lock timeout, for example against a license import: the transaction was rolled back.
            _database.ChangeTracker.Clear();
            _logger.LogWarning(
                "A provisioning package lost a lock race and can be retried. ExceptionType={ExceptionType}.",
                exception.GetType().Name);
            return Failure("provisioning_apply_busy");
        }
    }

    private async Task<CustomerProvisioningApplyResult> ApplyOnceAsync(
        CustomerProvisioningPackage package,
        CustomerProvisioningAdministrator? administrator,
        CancellationToken cancellationToken)
    {
        if (!_verifier.TryVerify(package, out var payload, out var verificationError) || payload is null)
            return Failure(verificationError);

        var localAdministrator =
            payload.SchemaVersion == CustomerProvisioningPackageValidator.LocalAdministratorPayloadSchemaVersion;
        if (localAdministrator && administrator is null)
            return Failure(AdministratorRequired);
        var adminUserName = (localAdministrator ? administrator!.UserName : payload.InitialAdminUserName!).Trim();
        var adminEmail = (localAdministrator ? administrator!.Email : payload.InitialAdminEmail!).Trim();

        var requestId = Guid.ParseExact(payload.RequestId, "D");
        var payloadHash = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(package.PayloadJson)))
            .ToLowerInvariant();
        var nonceHash = HashHex(payload.Nonce);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // The runtime evaluator re-validates signature, trust, binding and offline revocation and opens its own
        // transaction on the shared DbContext (revocation state store), so it must run BEFORE the apply transaction.
        // Its result is the only licence source for this request (never a raw database row).
        var runtimeEvaluation = _licenseEvaluator is null
            ? null
            : await _licenseEvaluator.EvaluateCurrentAsync(_settings.InstallationId, cancellationToken);
        if (runtimeEvaluation is { IsUsable: false })
            _logger.LogWarning(
                "Provisioning licence evaluation was not usable: {ErrorCode}.", runtimeEvaluation.ErrorCode);

        // An apply claims a user name and e-mail, so it stays apart from a running activation (inside an activation
        // this is the same session and is granted).
        await using var activationHold = await Licensing.ActivationSqlLock.TryHoldOffActivationAsync(
            _database, _logger, cancellationToken);
        if (activationHold is null)
            return Failure("provisioning_apply_busy");

        await using var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        if (!await TryAcquireTransactionLockAsync(ApplyLockResource, cancellationToken))
            return Failure("provisioning_apply_busy");

        var storedAcknowledgement = await FindAcknowledgementAsync(payload.RequestId, cancellationToken);
        if (storedAcknowledgement is not null)
        {
            CustomerProvisioningAcknowledgement? storedPayload;
            try
            {
                storedPayload = JsonSerializer.Deserialize<CustomerProvisioningAcknowledgement>(
                    storedAcknowledgement.AcknowledgementJson, JsonOptions);
            }
            catch (JsonException)
            {
                return Failure("provisioning_acknowledgement_corrupt");
            }

            if (storedPayload is null ||
                !string.Equals(storedPayload.RequestId, payload.RequestId, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(storedPayload.Nonce, payload.Nonce, StringComparison.Ordinal) ||
                !string.Equals(storedPayload.PayloadSha256, payloadHash, StringComparison.Ordinal) ||
                !string.Equals(storedPayload.CustomerReference, payload.CustomerReference, StringComparison.Ordinal) ||
                !string.Equals(storedPayload.InstallationId, payload.InstallationId, StringComparison.Ordinal))
                return Failure("provisioning_request_id_conflict");

            var claim = await _database.ProvisioningRequestClaims.AsNoTracking()
                .SingleOrDefaultAsync(item => item.RequestId == requestId, cancellationToken);
            if (claim is not null &&
                storedPayload.Result is "Applied" or "AlreadyApplied" &&
                string.Equals(claim.PayloadSha256, payloadHash, StringComparison.Ordinal) &&
                string.Equals(claim.NonceHash, nonceHash, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken);
                return new CustomerProvisioningApplyResult(true, true, null, storedAcknowledgement, null);
            }

            if (claim is null && storedPayload.Result == "Rejected")
            {
                // A stored rejection is replayed exactly; no side effect or new secret is produced.
                await transaction.CommitAsync(cancellationToken);
                return new CustomerProvisioningApplyResult(false, true, "provisioning_request_rejected",
                    storedAcknowledgement, null);
            }

            return Failure("provisioning_request_id_conflict");
        }

        var existingRequest = await _database.ProvisioningRequestClaims.AsNoTracking()
            .SingleOrDefaultAsync(item => item.RequestId == requestId, cancellationToken);
        if (existingRequest is not null)
            return Failure("provisioning_acknowledgement_missing");

        var existingNonce = await _database.ProvisioningRequestClaims.AsNoTracking()
            .AnyAsync(item => item.NonceHash == nonceHash, cancellationToken);
        if (existingNonce)
            return Failure("provisioning_nonce_replayed");

        // A package applied before has got its stored answer by now; the checks below are for a new one.
        // A license imported after the evaluation above saw no company to activate its modules for, and this
        // package would still use the old license. Reading the row here also keeps it from changing until commit.
        var installedLicense = await _database.InstalledLicenses.AsNoTracking()
            .Where(item => item.InstallationId == _settings.InstallationId &&
                item.State == Domain.InstalledLicense.StateCurrent)
            .Select(item => new { item.LicenseId, item.Sequence })
            .FirstOrDefaultAsync(cancellationToken);
        if (runtimeEvaluation is not null)
        {
            var changedMeanwhile = installedLicense is not null && (runtimeEvaluation.Sequence is { } evaluatedSequence
                ? installedLicense.Sequence != evaluatedSequence ||
                  !string.Equals(installedLicense.LicenseId, runtimeEvaluation.LicenseId, StringComparison.Ordinal)
                : runtimeEvaluation.ErrorCode is "license_missing" or "license_state_unavailable");
            if (changedMeanwhile)
                return Failure("provisioning_apply_busy");
        }

        // The package was made for an earlier licence version, and what was bought since then can only be read
        // from a licence that evaluates. Nothing is stored, so the package can be applied once it does.
        if (runtimeEvaluation is { IsUsable: false } && payload.CompanyReference is null &&
            !_settings.AllowAnyCustomerReference &&
            installedLicense is not null && installedLicense.Sequence > payload.Sequence &&
            string.Equals(installedLicense.LicenseId, payload.LicenseId, StringComparison.Ordinal))
            return Failure("provisioning_license_unavailable");

        var registeredTenant = await _database.Tenants.AsNoTracking()
            .SingleOrDefaultAsync(tenant => tenant.CustomerReference == payload.CustomerReference, cancellationToken);
        var hasRegisteredTenants = registeredTenant is not null ||
            await _database.Tenants.AsNoTracking().AnyAsync(cancellationToken);
        if (_settings.AllowAnyCustomerReference || _settings.RequireRegisteredTenant || hasRegisteredTenants)
        {
            if (registeredTenant is null || !registeredTenant.IsActive)
            {
                return await StoreRejectedAcknowledgementAsync(
                    payload, payloadHash, TenantNotFound, now, transaction, cancellationToken);
            }
        }

        var resolvedTenantId = registeredTenant?.Id;

        Guid effectiveCustomerBoundaryId;
        if (_settings.AllowAnyCustomerReference)
        {
            var existingCustomerBoundaries = await (
                from claim in _database.ProvisioningRequestClaims.AsNoTracking()
                join existingCompany in _database.Companies.AsNoTracking()
                    on claim.CompanyId equals existingCompany.Id
                where claim.CustomerReference == payload.CustomerReference &&
                    claim.InstallationId == _settings.InstallationId &&
                    existingCompany.TenantId == resolvedTenantId &&
                    existingCompany.CustomerBoundaryId != null
                select existingCompany.CustomerBoundaryId!.Value)
                .Distinct()
                .Take(2)
                .ToListAsync(cancellationToken);

            if (existingCustomerBoundaries.Count > 1)
            {
                return await StoreRejectedAcknowledgementAsync(
                    payload, payloadHash, "provisioning_customer_boundary_conflict", now, transaction, cancellationToken, resolvedTenantId);
            }

            if (existingCustomerBoundaries.Count == 1)
            {
                var candidateBoundaryId = existingCustomerBoundaries[0];
                var sharedAcrossTenantsOrCustomers = await _database.Companies.AsNoTracking()
                        .Where(otherCompany => otherCompany.CustomerBoundaryId == candidateBoundaryId)
                        .AnyAsync(otherCompany => otherCompany.TenantId != resolvedTenantId, cancellationToken)
                    || await (
                        from otherClaim in _database.ProvisioningRequestClaims.AsNoTracking()
                        join otherCompany in _database.Companies.AsNoTracking()
                            on otherClaim.CompanyId equals otherCompany.Id
                        where otherCompany.CustomerBoundaryId == candidateBoundaryId &&
                            otherClaim.CustomerReference != payload.CustomerReference
                        select otherClaim.Id)
                        .AnyAsync(cancellationToken);

                if (sharedAcrossTenantsOrCustomers)
                {
                    return await StoreRejectedAcknowledgementAsync(
                        payload, payloadHash, "provisioning_customer_boundary_conflict", now, transaction, cancellationToken, resolvedTenantId);
                }

                effectiveCustomerBoundaryId = candidateBoundaryId;
            }
            else
            {
                effectiveCustomerBoundaryId = Guid.NewGuid();
            }
        }
        else
        {
            effectiveCustomerBoundaryId = _settings.CustomerBoundaryId;
        }

        var parentResolution = await CustomerProvisioningParentClaimResolver.ResolveAsync(
            _database,
            payload.CompanyType,
            payload.ParentCompanyReference,
            _settings,
            now,
            cancellationToken,
            resolvedTenantId,
            payload.CustomerReference,
            effectiveCustomerBoundaryId);
        if (parentResolution.ErrorCode is not null)
            return await StoreRejectedAcknowledgementAsync(
                payload, payloadHash, parentResolution.ErrorCode, now, transaction, cancellationToken, resolvedTenantId);

        var normalizedAdminUsername = adminUserName.ToLowerInvariant();
        var normalizedAdminEmail = adminEmail.ToLowerInvariant();
        if (await _database.Users.AnyAsync(user =>
                (user.TenantId == resolvedTenantId &&
                 user.Username != null &&
                 user.Username.ToLower() == normalizedAdminUsername) ||
                user.EmailAddress.ToLower() == normalizedAdminEmail,
                cancellationToken))
        {
            // A locally typed name can simply be typed again, so it must not poison the signed request.
            if (localAdministrator)
                return Failure(AdministratorConflict);
            return await StoreRejectedAcknowledgementAsync(
                payload, payloadHash, AdministratorConflict, now, transaction, cancellationToken, resolvedTenantId);
        }

        var company = new Domain.Company
        {
            Name = payload.CompanyName,
            TenantId = resolvedTenantId,
            CustomerBoundaryId = effectiveCustomerBoundaryId,
            IsActive = true
        };

        // Company-bound (schema v5) packages are validated against the latest accepted signed
        // license on this installation (D-059 §14). The check order is fixed — entitlement,
        // duplicate, capacity — so a repeated request always produces the same rejection code and
        // a package that is not entitled learns nothing about existing mappings. The cap counts
        // every company of the installation (D-059 §2); over-limit blocks only new provisioning
        // and never removes or deactivates existing companies (D-059 §6). An absent MaxCompanies
        // means the vendor signed no numeric cap; the entitlement list still bounds the references.
        Domain.CompanySetupRecord? companySetupRecord = null;
        if (payload.CompanyReference is not null)
        {
            // The licence comes only from the signature-, trust-, binding- and revocation-checked runtime evaluator
            // (never from an installed-license row on its own). Without an evaluator the package is rejected.
            var license = CustomerCompanyEntitlementResolver.SelectValidatedCompanyLicense(
                runtimeEvaluation, payload.LicenseId, _settings.InstallationId);

            // A licence that cannot be evaluated right now says nothing final about this package: nothing is
            // stored, so the same file works once the licence, or its revocation state, is readable again.
            if (runtimeEvaluation is { IsUsable: false } && IsMomentary(runtimeEvaluation.ErrorCode))
                return Failure(LicenseUnavailable);

            if (license is null)
                return await StoreRejectedAcknowledgementAsync(
                    payload, payloadHash, LicenseNotInstalled, now, transaction, cancellationToken, resolvedTenantId);

            if (!CustomerCompanyEntitlementResolver.IsReferenceEntitled(license, payload.CompanyReference) ||
                !CustomerCompanyEntitlementResolver.AreSubsystemsEntitled(
                    license, payload.CompanyReference, payload.Subsystems, _timeProvider.GetUtcNow()))
                return await StoreRejectedAcknowledgementAsync(
                    payload, payloadHash, NotEntitledForCompany, now, transaction, cancellationToken, resolvedTenantId);

            if (await _database.CompanySetupRecords.AsNoTracking().AnyAsync(
                    record => record.CompanyReference == payload.CompanyReference, cancellationToken))
                return await StoreRejectedAcknowledgementAsync(
                    payload, payloadHash, CompanyReferenceConflict, now, transaction, cancellationToken, resolvedTenantId);

            var existingCompanyCount = resolvedTenantId is { } countTenantId
                ? await _database.Companies.AsNoTracking().CountAsync(
                    item => item.TenantId == countTenantId || (!_settings.AllowAnyCustomerReference && item.TenantId == null),
                    cancellationToken)
                : await _database.Companies.AsNoTracking().CountAsync(cancellationToken);

            if (CustomerCompanyEntitlementResolver.GetMaxCompanies(license) is { } maxCompanies &&
                existingCompanyCount >= maxCompanies)
            {
                _logger.LogInformation(
                    "Company-bound provisioning request {RequestId} exceeded the installation company cap of {MaxCompanies}.",
                    payload.RequestId, maxCompanies);
                return await StoreRejectedAcknowledgementAsync(
                    payload, payloadHash, CompanyCapacityExceeded, now, transaction, cancellationToken, resolvedTenantId);
            }

            companySetupRecord = new Domain.CompanySetupRecord
            {
                CompanyId = company.Id,
                CompanyReference = payload.CompanyReference,
                InstallationId = payload.InstallationId,
                CreatedAtUtc = now
            };
        }

        // D-132 §8: the initial company-admin membership is a new active membership, so it consumes
        // one seat of the signed company entitlement exactly like any other membership. The central
        // seat service decides (company-scoped, fail-closed); its reservation joins this serializable
        // transaction and the per-company lock is released by this transaction's commit or rollback.
        // Nothing has been written yet, so a refusal stores only the signed rejection.
        if (_seatEnforcementOptions?.Enabled == true && _seatEnforcement is null)
        {
            _logger.LogError(
                "Company seat enforcement is enabled but the seat service is not available; provisioning fails closed.");
            return Failure("provisioning_seat_enforcement_unavailable");
        }

        if (_seatEnforcement is not null)
        {
            try
            {
                await using var seatReservation = await _seatEnforcement.ReserveForProvisioningAsync(
                    company.Id, payload.CompanyReference, payload.InstallationId, cancellationToken);
                if (!seatReservation.Decision.Allowed)
                {
                    var denyCode = seatReservation.Decision.DenyCode;
                    if (string.IsNullOrWhiteSpace(denyCode))
                    {
                        // A denial without a stable code is an internal inconsistency, never an outcome.
                        _logger.LogError(
                            "Company seat enforcement denied provisioning request {RequestId} without a deny code.",
                            payload.RequestId);
                        return Failure("provisioning_seat_enforcement_unavailable");
                    }

                    if (string.Equals(denyCode, Licensing.CompanySeatEnforcementService.DenyLockUnavailable, StringComparison.Ordinal))
                    {
                        // The per-company lock could not be taken in time: nothing was written and the
                        // outcome is not final, so no rejection is stored and the request may be retried.
                        _logger.LogWarning(
                            "Provisioning request {RequestId} could not take the company seat lock in time and can be retried.",
                            payload.RequestId);
                        return Failure("provisioning_apply_busy");
                    }

                    _logger.LogInformation(
                        "Provisioning request {RequestId} was refused by company seat enforcement. DenyCode={DenyCode}.",
                        payload.RequestId,
                        denyCode);
                    return await StoreRejectedAcknowledgementAsync(
                        payload,
                        payloadHash,
                        denyCode,
                        now,
                        transaction,
                        cancellationToken,
                        resolvedTenantId);
                }
            }
            catch (Exception exception) when (Licensing.CompanySeatConcurrency.IsRetryableFailure(exception))
            {
                // Deadlock victim or lock timeout: nothing was written, so the request may be retried.
                _logger.LogWarning(
                    "Provisioning request {RequestId} lost a seat-lock race and can be retried. ExceptionType={ExceptionType}.",
                    payload.RequestId,
                    exception.GetType().Name);
                return Failure("provisioning_apply_busy");
            }
        }

        var fiscalPeriod = new Domain.FiscalPeriod
        {
            TenantId = resolvedTenantId,
            CompanyId = company.Id,
            Company = company,
            Title = payload.FiscalPeriodTitle!,
            StartDate = payload.FiscalPeriodStartDate!.Value,
            EndDate = payload.FiscalPeriodEndDate!.Value,
            Status = Domain.FiscalPeriodStatus.Open
        };
        var role = new Domain.CompanyRole
        {
            TenantId = resolvedTenantId,
            CompanyId = company.Id,
            Company = company,
            Code = "company-admin",
            Name = "مدیر شرکت",
            IsSystemRole = true,
            IsActive = true
        };

        // Without a locally typed password the account stays unusable until the one-time enrollment.
        var admin = new Domain.User(adminEmail)
        {
            TenantId = resolvedTenantId,
            Username = adminUserName,
            Password = _passwordHasher.Hash(localAdministrator ? administrator!.Password : CreateOpaqueSecret()),
            IsActive = true,
            IsSystemic = false,
            IsProgrammer = false,
            IsUndeletable = false,
            IsEmailAddressVerified = false,
            DefaultCompanyId = null
        };
        var membership = new Domain.UserCompanyMembership
        {
            TenantId = resolvedTenantId,
            CompanyId = company.Id,
            Company = company,
            RoleId = role.Id,
            Role = role,
            UserId = admin.Id,
            IsActive = true,
            CreatedAtUtc = now
        };

        // No usable evaluation (or no evaluator): no legacy licence, fail-closed.
        var legacyLicense = payload.CompanyReference is null && runtimeEvaluation is
            { IsUsable: true, ValidatedPayload: { FormatVersion: LicensePayload.LegacyFormatVersion } evaluatedLegacy }
            ? evaluatedLegacy
            : null;
        // The package can be older than the installed licence; what was bought in between belongs to it too.
        var grantedSubsystems = payload.Subsystems
            .Union(await ResolvePurchasedSincePackageAsync(payload, legacyLicense, cancellationToken), StringComparer.Ordinal)
            .ToArray();

        var permissionCodes = CustomerProvisioningSubsystemCatalog.ResolveExistingPermissionCodes(
            grantedSubsystems,
            await _database.PermissionDefinitions.AsNoTracking()
                .Select(permission => permission.Code)
                .ToListAsync(cancellationToken));
        var permissions = await _database.PermissionDefinitions
            .Where(permission => permissionCodes.Contains(permission.Code))
            .ToListAsync(cancellationToken);
        foreach (var permission in permissions)
        {
            role.RolePermissions.Add(new Domain.CompanyRolePermission
            {
                RoleId = role.Id,
                Role = role,
                PermissionId = permission.Id,
                Permission = permission
            });
        }

        var enrollmentToken = CreateOpaqueSecret();
        var claimEntity = new Domain.ProvisioningRequestClaim
        {
            RequestId = requestId,
            NonceHash = nonceHash,
            PayloadSha256 = payloadHash,
            CompanyType = payload.CompanyType,
            ParentCompanyId = parentResolution.ParentCompanyId,
            SubsystemsJson = JsonSerializer.Serialize(payload.Subsystems.Order(StringComparer.Ordinal)),
            CustomerReference = payload.CustomerReference,
            InstallationId = payload.InstallationId,
            CompanyId = company.Id,
            FiscalPeriodId = fiscalPeriod.Id,
            AdminUserId = admin.Id,
            EnrollmentTokenHash = HashHex(enrollmentToken),
            // With a local password the enrollment is consumed in this same transaction and its token is
            // never handed out, so no usable bootstrap secret ever exists.
            EnrollmentExpiresAtUtc = localAdministrator ? now : now.Add(EnrollmentLifetime),
            EnrollmentConsumedAtUtc = localAdministrator ? now : null,
            AppliedAtUtc = now,
            MustChangePassword = !localAdministrator
        };

        var acknowledgement = CreateAcknowledgement(payload, payloadHash, "Applied", null, now);
        var (signedAcknowledgement, signingError) = await SignAcknowledgementAsync(acknowledgement, cancellationToken);
        if (signedAcknowledgement is null)
            return Failure(signingError ?? SignerUnavailable);

        System.Collections.Generic.IEnumerable<string> entitledProvisionedSubsystems;
        if (payload.CompanyReference is not null)
        {
            entitledProvisionedSubsystems = payload.Subsystems.Where(Domain.CompanyModuleSubsystems.IsAllowed);
        }
        else
        {
            entitledProvisionedSubsystems = legacyLicense is null
                ? Array.Empty<string>()
                : grantedSubsystems.Where(code =>
                    Domain.CompanyModuleSubsystems.IsAllowed(code) &&
                    EntitlementPolicyEngine.EvaluateLegacySubsystem(legacyLicense, code).Allowed);
        }

        var provisionedModuleActivations = entitledProvisionedSubsystems
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .Select(subsystemCode => new Domain.CompanyModuleActivation
            {
                TenantId = resolvedTenantId,
                CompanyId = company.Id,
                Company = company,
                SubsystemCode = subsystemCode,
                IsEnabled = true,
                Source = Domain.CompanyModuleActivationSources.Provisioning,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                UpdatedByUserId = null,
                ChangeReason = null
            })
            .ToArray();

        _database.Companies.Add(company);
        _database.FiscalPeriods.Add(fiscalPeriod);
        _database.CompanyRoles.Add(role);
        _database.CompanyModuleActivations.AddRange(provisionedModuleActivations);
        _database.Users.Add(admin);
        _database.UserCompanyMemberships.Add(membership);
        _database.ProvisioningRequestClaims.Add(claimEntity);
        if (companySetupRecord is not null)
            _database.CompanySetupRecords.Add(companySetupRecord);
        _database.SecurityAuditEvents.Add(CreateAcknowledgementAudit(
            resolvedTenantId, company.Id, payload.RequestId, signedAcknowledgement, "ProvisioningApplied", now));

        try
        {
            await _database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (!Licensing.CompanySeatConcurrency.IsRetryableFailure(exception))
        {
            await transaction.RollbackAsync(cancellationToken);
            _database.ChangeTracker.Clear();
            var concurrentClaim = await _database.ProvisioningRequestClaims.AsNoTracking()
                .SingleOrDefaultAsync(item => item.RequestId == requestId, cancellationToken);
            if (concurrentClaim is not null &&
                string.Equals(concurrentClaim.PayloadSha256, payloadHash, StringComparison.Ordinal) &&
                string.Equals(concurrentClaim.NonceHash, nonceHash, StringComparison.Ordinal))
            {
                var concurrentAck = await FindAcknowledgementAsync(payload.RequestId, cancellationToken);
                if (concurrentAck is not null)
                    return new CustomerProvisioningApplyResult(true, true, null, concurrentAck, null);
            }

            return Failure("provisioning_apply_conflict");
        }

        return new CustomerProvisioningApplyResult(
            true, false, null, signedAcknowledgement, localAdministrator ? null : enrollmentToken);
    }

    private static bool IsMomentary(string? licenseEvaluationError) => licenseEvaluationError is
        "license_state_unavailable" or
        "offline_revocation_unavailable" or "offline_revocation_anchor_unavailable";

    /// <summary>
    /// Subsystems the installed v1 licence sells beyond the licence version the package was made for. Unknown
    /// when that version was never imported here; then only the package's own subsystems apply.
    /// </summary>
    private async Task<string[]> ResolvePurchasedSincePackageAsync(
        CustomerProvisioningPayload payload, LicensePayload? currentLicense, CancellationToken cancellationToken)
    {
        // On a shared installation a purchase of one customer never switches a module on for another.
        if (currentLicense is null || _settings.AllowAnyCustomerReference ||
            !string.Equals(currentLicense.LicenseId, payload.LicenseId, StringComparison.Ordinal))
            return [];

        var packageLicense = await _database.InstalledLicenses.AsNoTracking()
            .Where(item => item.InstallationId == payload.InstallationId &&
                item.LicenseId == payload.LicenseId && item.Sequence == payload.Sequence)
            .Select(item => item.PayloadJson)
            .SingleOrDefaultAsync(cancellationToken);
        return Licensing.CustomerLicenseImportService.PurchasedSubsystems(packageLicense, currentLicense);
    }

    public async Task<CustomerProvisioningTokenReissueResult> ReissueEnrollmentTokenAsync(
        Guid requestId,
        string reasonCode,
        string? remoteIpAddress,
        CancellationToken cancellationToken)
    {
        if (requestId == Guid.Empty ||
            reasonCode is not ("delivery_lost" or "expired" or "suspected_exposure"))
            return new CustomerProvisioningTokenReissueResult(false, "enrollment_reissue_invalid", null);

        await using var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        if (!await TryAcquireTransactionLockAsync(EnrollmentLockResource, cancellationToken))
            return new CustomerProvisioningTokenReissueResult(false, "enrollment_busy", null);
        var claim = await _database.ProvisioningRequestClaims
            .SingleOrDefaultAsync(item => item.RequestId == requestId, cancellationToken);
        if (claim is null || !claim.MustChangePassword || claim.EnrollmentConsumedAtUtc is not null)
            return new CustomerProvisioningTokenReissueResult(false, "enrollment_reissue_not_allowed", null);

        var companyTenantId = await _database.Companies.AsNoTracking()
            .Where(item => item.Id == claim.CompanyId)
            .Select(item => item.TenantId)
            .FirstOrDefaultAsync(cancellationToken);

        var token = CreateOpaqueSecret();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        claim.EnrollmentTokenHash = HashHex(token);
        claim.EnrollmentExpiresAtUtc = now.Add(EnrollmentLifetime);
        _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
        {
            TenantId = companyTenantId,
            CompanyId = claim.CompanyId,
            EventType = "ProvisioningEnrollmentTokenReissued",
            EntityType = "ProvisioningRequestClaim",
            EntityId = claim.Id.ToString("D"),
            OccurredAtUtc = now,
            IpAddress = NormalizeIp(remoteIpAddress),
            DetailsJson = JsonSerializer.Serialize(new { reasonCode })
        });

        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new CustomerProvisioningTokenReissueResult(true, null, token);
    }

    public async Task<CustomerProvisioningEnrollmentResult> CompleteEnrollmentAsync(
        string? username,
        string? enrollmentToken,
        string? newPassword,
        string? remoteIpAddress,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(username) || username.Length > 64 ||
            string.IsNullOrWhiteSpace(enrollmentToken) || enrollmentToken.Length != 43 ||
            enrollmentToken.Any(character => !(char.IsAsciiLetterOrDigit(character) || character is '-' or '_')) ||
            // D-073 §5: the first administrator credential follows the same password policy
            // as every other new password (minimum 15, maximum 128, no common password).
            string.IsNullOrWhiteSpace(newPassword) ||
            newPassword.Length < Constants.MinLength.UserPassword ||
            newPassword.Length > Constants.MaxLength.UserPassword ||
            newPassword.Any(char.IsControl) ||
            !new ViewModels.Validation.NotCommonPasswordAttribute().IsValid(newPassword))
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");

        var normalizedUsername = username.Trim().ToLowerInvariant();
        Guid? resolvedTenantId = null;
        var hasHttpRequest = _httpContextAccessor?.HttpContext is not null;
        if (_tenantResolver is not null)
        {
            var tenantResolution = await _tenantResolver.ResolveAsync(
                _httpContextAccessor?.HttpContext, cancellationToken);
            if (tenantResolution.Outcome == Tenancy.TenantResolutionOutcome.Unresolved)
                return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");

            resolvedTenantId = tenantResolution.TenantId;
        }

        await using var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        if (!await TryAcquireTransactionLockAsync(EnrollmentLockResource, cancellationToken))
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_busy");

        if (resolvedTenantId is { } tid)
        {
            var tenantActive = await _database.Tenants.AsNoTracking()
                .AnyAsync(item => item.Id == tid && item.IsActive, cancellationToken);
            if (!tenantActive)
                return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");
        }
        else if (hasHttpRequest)
        {
            var activeTenantCount = await _database.Tenants.AsNoTracking()
                .Where(item => item.IsActive)
                .Take(2)
                .CountAsync(cancellationToken);
            if (activeTenantCount > 1)
                return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");
        }

        var candidateUsersQuery = _database.Users
            .Where(item => item.IsActive && item.Username != null && item.Username.ToLower() == normalizedUsername);
        if (resolvedTenantId is { } targetTenantId)
        {
            candidateUsersQuery = candidateUsersQuery.Where(item => item.TenantId == targetTenantId);
        }

        var candidateUsers = await candidateUsersQuery.ToListAsync(cancellationToken);
        if (candidateUsers.Count == 0)
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");

        var candidateUserIds = candidateUsers.Select(item => item.Id).ToArray();
        var candidateClaims = await _database.ProvisioningRequestClaims
            .Where(item => candidateUserIds.Contains(item.AdminUserId) && item.MustChangePassword && item.EnrollmentConsumedAtUtc == null)
            .ToListAsync(cancellationToken);
        if (candidateClaims.Count == 0)
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (candidateClaims.All(item => item.EnrollmentExpiresAtUtc <= now))
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_expired");

        var candidateClaimIds = candidateClaims.Select(item => item.Id.ToString("D")).ToArray();
        var failureWindowStart = now.AddMinutes(-15);
        var failureCountsByClaim = await _database.SecurityAuditEvents.AsNoTracking()
            .Where(audit => audit.EventType == "ProvisioningEnrollmentFailed" &&
                audit.EntityType == "ProvisioningRequestClaim" &&
                audit.EntityId != null &&
                candidateClaimIds.Contains(audit.EntityId) &&
                audit.OccurredAtUtc >= failureWindowStart)
            .GroupBy(audit => audit.EntityId!)
            .Select(group => new { ClaimId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.ClaimId, item => item.Count, cancellationToken);

        var suppliedHash = HashHex(enrollmentToken);
        Domain.ProvisioningRequestClaim? matchedClaim = null;
        foreach (var candidate in candidateClaims)
        {
            if (FixedHashEquals(candidate.EnrollmentTokenHash, suppliedHash))
            {
                matchedClaim = candidate;
            }
        }

        if (matchedClaim is null)
        {
            var unthrottledCandidates = candidateClaims
                .Where(candidate =>
                    !failureCountsByClaim.TryGetValue(candidate.Id.ToString("D"), out var count) || count < 5)
                .ToList();

            if (unthrottledCandidates.Count == 0)
            {
                return new CustomerProvisioningEnrollmentResult(false, "enrollment_rate_limited");
            }

            var candidateCompanyIds = unthrottledCandidates.Select(item => item.CompanyId).Distinct().ToArray();
            var tenantByCompany = await _database.Companies.AsNoTracking()
                .Where(item => candidateCompanyIds.Contains(item.Id))
                .Select(item => new { item.Id, item.TenantId })
                .ToDictionaryAsync(item => item.Id, item => item.TenantId, cancellationToken);

            foreach (var candidate in unthrottledCandidates)
            {
                tenantByCompany.TryGetValue(candidate.CompanyId, out var candTenantId);
                _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
                {
                    TenantId = candTenantId,
                    CompanyId = candidate.CompanyId,
                    EventType = "ProvisioningEnrollmentFailed",
                    EntityType = "ProvisioningRequestClaim",
                    EntityId = candidate.Id.ToString("D"),
                    OccurredAtUtc = now,
                    IpAddress = NormalizeIp(remoteIpAddress),
                    DetailsJson = "{\"reasonCode\":\"invalid_token\"}"
                });
            }

            await _database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");
        }

        if (matchedClaim.EnrollmentExpiresAtUtc <= now)
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_expired");

        if (failureCountsByClaim.TryGetValue(matchedClaim.Id.ToString("D"), out var recentFailures) &&
            recentFailures >= 5)
        {
            return new CustomerProvisioningEnrollmentResult(false, "enrollment_rate_limited");
        }

        var user = candidateUsers.Single(item => item.Id == matchedClaim.AdminUserId);
        var companyTenantId = await _database.Companies.AsNoTracking()
            .Where(item => item.Id == matchedClaim.CompanyId)
            .Select(item => item.TenantId)
            .FirstOrDefaultAsync(cancellationToken);

        var effectiveEnrollmentTenantId = user.TenantId ?? companyTenantId;
        if (effectiveEnrollmentTenantId is { } activeCheckTenantId)
        {
            var enrollmentTenantIsActive = await _database.Tenants.AsNoTracking()
                .AnyAsync(item => item.Id == activeCheckTenantId && item.IsActive, cancellationToken);
            if (!enrollmentTenantIsActive)
            {
                return new CustomerProvisioningEnrollmentResult(false, "enrollment_invalid");
            }
        }

        matchedClaim.EnrollmentConsumedAtUtc = now;
        matchedClaim.MustChangePassword = false;
        user.Password = _passwordHasher.Hash(newPassword);
        user.SetUpdateDateTime();
        _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
        {
            UserId = user.Id,
            TenantId = companyTenantId,
            CompanyId = matchedClaim.CompanyId,
            EventType = "ProvisioningEnrollmentCompleted",
            EntityType = "ProvisioningRequestClaim",
            EntityId = matchedClaim.Id.ToString("D"),
            OccurredAtUtc = now,
            IpAddress = NormalizeIp(remoteIpAddress),
            DetailsJson = "{\"passwordSet\":true}"
        });

        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new CustomerProvisioningEnrollmentResult(true, null);
    }

    private async Task<CustomerProvisioningApplyResult> StoreRejectedAcknowledgementAsync(
        CustomerProvisioningPayload payload,
        string payloadHash,
        string errorCode,
        DateTime now,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction,
        CancellationToken cancellationToken,
        Guid? resolvedTenantId = null)
    {
        var acknowledgement = CreateAcknowledgement(payload, payloadHash, "Rejected", errorCode, now);
        var (envelope, signingError) = await SignAcknowledgementAsync(acknowledgement, cancellationToken);
        if (envelope is null)
            return Failure(signingError ?? SignerUnavailable);

        _database.SecurityAuditEvents.Add(CreateAcknowledgementAudit(
            resolvedTenantId, null, payload.RequestId, envelope, "ProvisioningRejected", now));
        await _database.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new CustomerProvisioningApplyResult(false, false, errorCode, envelope, null);
    }

    private async Task<CustomerProvisioningAcknowledgementEnvelope?> FindAcknowledgementAsync(
        string requestId,
        CancellationToken cancellationToken)
    {
        var item = await _database.SecurityAuditEvents.AsNoTracking()
            .Where(audit => audit.EntityType == "ProvisioningRequest" &&
                audit.EntityId == requestId &&
                (audit.EventType == "ProvisioningApplied" || audit.EventType == "ProvisioningRejected"))
            .OrderBy(audit => audit.OccurredAtUtc)
            .Select(audit => audit.DetailsJson)
            .FirstOrDefaultAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(item))
            return null;

        try
        {
            return JsonSerializer.Deserialize<CustomerProvisioningAcknowledgementEnvelope>(item, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Signs through the protected provider and then verifies the result offline against the customer-side
    /// trusted acknowledgement keys. Nothing the provider returns is stored before that verification,
    /// and every failure is fail-closed with a distinct, non-sensitive error code.
    /// </summary>
    private async Task<(CustomerProvisioningAcknowledgementEnvelope? Envelope, string? ErrorCode)> SignAcknowledgementAsync(
        CustomerProvisioningAcknowledgement acknowledgement,
        CancellationToken cancellationToken)
    {
        var canonicalJson = CustomerProvisioningAcknowledgementValidator.Serialize(acknowledgement);

        CustomerProvisioningAcknowledgementSigningResult signing;
        try
        {
            signing = await _acknowledgementSigner.SignAsync(
                Encoding.UTF8.GetBytes(canonicalJson), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Only the exception type is logged; provider messages may contain key or endpoint details.
            _logger.LogError(
                "The acknowledgement signing provider failed with {ExceptionType}.",
                exception.GetType().Name);
            return (null, SignerUnavailable);
        }

        if (signing is null ||
            !signing.Success ||
            string.IsNullOrWhiteSpace(signing.KeyId) ||
            signing.KeyId.Length > 128 ||
            string.IsNullOrWhiteSpace(signing.SignatureBase64))
            return (null, SignerUnavailable);

        byte[] signatureBytes;
        try
        {
            signatureBytes = System.Convert.FromBase64String(signing.SignatureBase64);
        }
        catch (FormatException)
        {
            return (null, SignatureInvalid);
        }

        if (signatureBytes.Length != 64)
            return (null, SignatureInvalid);

        var envelope = new CustomerProvisioningAcknowledgementEnvelope(
            CustomerProvisioningAcknowledgementValidator.CurrentSchemaVersion,
            signing.KeyId,
            LicenseAlgorithms.EcdsaP256Sha256,
            canonicalJson,
            signing.SignatureBase64);

        if (!_acknowledgementTrustStore.TryGetPublicKey(signing.KeyId, out var trustedPublicKey))
        {
            _logger.LogError("The acknowledgement signing key is not in the trusted acknowledgement key set.");
            return (null, SignerKeyUntrusted);
        }

        if (!CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
                envelope,
                trustedPublicKey,
                acknowledgement.RequestId,
                acknowledgement.Nonce,
                acknowledgement.PayloadSha256,
                acknowledgement.CustomerReference,
                acknowledgement.InstallationId,
                _timeProvider.GetUtcNow(),
                out _,
                out _))
        {
            _logger.LogError("The acknowledgement signing provider returned a signature that does not verify.");
            return (null, SignatureInvalid);
        }

        return (envelope, null);
    }

    /// <summary>
    /// Takes an exclusive SQL Server application lock owned by the current transaction (released on commit or
    /// rollback). Without it, concurrent identical requests each take shared range locks under SERIALIZABLE and
    /// then deadlock when they try to write. Raw SQL is used because EF Core has no API for application locks;
    /// the resource name is a constant and passed as a parameter.
    /// </summary>
    private async Task<bool> TryAcquireTransactionLockAsync(string resource, CancellationToken cancellationToken)
    {
        if (!_database.Database.IsSqlServer())
            return true;

        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
        await _database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", resource),
                new SqlParameter("@timeout", LockTimeoutMilliseconds),
            },
            cancellationToken);

        // 0 = granted immediately, 1 = granted after waiting; negative values are timeout, cancellation, deadlock, error.
        return result.Value is int code && code >= 0;
    }

    private static CustomerProvisioningAcknowledgement CreateAcknowledgement(
        CustomerProvisioningPayload payload,
        string payloadHash,
        string result,
        string? errorCode,
        DateTime now) =>
        new(
            CustomerProvisioningAcknowledgementValidator.CurrentSchemaVersion,
            payload.RequestId,
            payload.Nonce,
            payloadHash,
            payload.CustomerReference,
            payload.InstallationId,
            result,
            new DateTimeOffset(DateTime.SpecifyKind(now, DateTimeKind.Utc)),
            errorCode);

    private static Domain.SecurityAuditEvent CreateAcknowledgementAudit(
        Guid? tenantId,
        Guid? companyId,
        string requestId,
        CustomerProvisioningAcknowledgementEnvelope envelope,
        string eventType,
        DateTime now) =>
        new()
        {
            TenantId = tenantId,
            CompanyId = companyId,
            EventType = eventType,
            EntityType = "ProvisioningRequest",
            EntityId = requestId,
            OccurredAtUtc = now,
            DetailsJson = JsonSerializer.Serialize(envelope, JsonOptions)
        };

    private static CustomerProvisioningApplyResult Failure(string errorCode) =>
        new(false, false, errorCode, null, null);

    private static bool FixedHashEquals(string storedHash, string suppliedHash)
    {
        if (storedHash.Length != 64 || suppliedHash.Length != 64)
            return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                System.Convert.FromHexString(storedHash),
                System.Convert.FromHexString(suppliedHash));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string? NormalizeIp(string? value) =>
        System.Net.IPAddress.TryParse(value, out var address) ? address.ToString() : null;

    private static string HashHex(string value) =>
        System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static string CreateOpaqueSecret()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return System.Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
