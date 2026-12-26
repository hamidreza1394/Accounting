using System.Data;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Infrastructure.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Infrastructure.Access;

public enum CompanyModuleQueryStatus
{
    Succeeded = 0,
    CompanyNotFound = 1,
}

public enum CompanyModuleMutationStatus
{
    Succeeded = 0,
    CompanyNotFound = 1,
    InvalidSubsystemCode = 2,
    InvalidChangeReason = 3,
    InvalidRowVersion = 4,
    DeniedByLicenseCeiling = 5,
    ConcurrencyConflict = 6,
}

public sealed record CompanyModuleStateItem(
    string SubsystemCode,
    string Title,
    string EntitlementScope,
    bool IsLicenseEntitled,
    string? LicenseDenyCode,
    bool IsActivatedInCompany,
    bool IsEffectivelyEnabled,
    string? Source,
    DateTime? UpdatedAtUtc,
    Guid? UpdatedByUserId,
    string? ChangeReason,
    string? RowVersion,
    // D-169: effective Development runtime access is reported separately from the persisted
    // activation above. IsActivatedInCompany/IsEffectivelyEnabled always describe the saved row
    // and the actual license; this flag only says the Development runtime gate for this module
    // is open right now. It never creates or rewrites a CompanyModuleActivation row.
    bool IsDevelopmentBypassAccessible = false);

public sealed record CompanyModulesSnapshot(
    Guid CompanyId,
    Guid? TenantId,
    string? CompanyReference,
    bool LicenseUsable,
    string? LicenseStatus,
    string? LicenseErrorCode,
    IReadOnlyList<CompanyModuleStateItem> Modules,
    // D-169: whether effective Development runtime access (not license usability) is open.
    // LicenseUsable above stays the actual installed-license result.
    bool DevelopmentTestBypassEnabled = false);

public sealed record CompanyModuleQueryResult(
    CompanyModuleQueryStatus Status,
    CompanyModulesSnapshot? Snapshot);

public sealed record SetCompanyModuleActivationCommand(
    Guid CompanyId,
    Guid? RequiredTenantId,
    string SubsystemCode,
    bool IsEnabled,
    string? RowVersionBase64,
    string? ChangeReason,
    Guid ActorUserId,
    bool ActorIsInstallationAdministrator,
    string? IpAddress);

public sealed record CompanyModuleMutationResult(
    CompanyModuleMutationStatus Status,
    string? ErrorCode,
    string? ErrorMessage,
    CompanyModuleStateItem? Module);

public sealed record CompanyModuleRuntimeAccessDecision(
    bool Allowed,
    string? DenyCode,
    Guid? CompanyTenantId = null)
{
    public static CompanyModuleRuntimeAccessDecision Allow(Guid? companyTenantId) =>
        new(true, null, companyTenantId);

    public static CompanyModuleRuntimeAccessDecision Deny(string denyCode) =>
        new(false, denyCode, null);
}

/// <summary>
/// Evaluates and mutates per-company module activations (<see cref="CompanyModuleActivation"/>)
/// strictly bounded by the validated customer license ceiling
/// (<see cref="ICustomerLicenseRuntimeEvaluator"/> + <see cref="EntitlementPolicyEngine"/>).
/// </summary>
/// <remarks>
/// <para>
/// Every license decision re-validates the current signed envelope through
/// <see cref="ICustomerLicenseRuntimeEvaluator"/> (signature, installation binding, key trust,
/// time policy, and offline revocation). There is no in-memory entitlement cache.
/// </para>
/// <para>
/// Effective availability is fail-closed: <c>IsEffectivelyEnabled = IsLicenseEntitled &amp;&amp; IsActivatedInCompany</c>.
/// A persisted <c>IsEnabled = true</c> row never overrides a missing, invalid, revoked, or unentitled
/// license, and a licensed module stays inactive for a company until provisioned or explicitly enabled.
/// Under <see cref="LicenseStatus.Restricted"/> (expired subscription term read-only mode, D-059 §7 / D-098),
/// dedicated installations intentionally preserve read-level module visibility (<c>IsEffectivelyEnabled</c>
/// does not grant write access), while all state-changing writes are blocked separately.
/// </para>
/// <para>
/// Commercial-license entitlement and company activation are always evaluated from the installed
/// license and the persisted activation rows. The temporary D-169 Development bypass does not
/// soften either: it only opens the live runtime gates (<see cref="EvaluateModuleAccessAsync"/>/
/// <see cref="EvaluateFeatureAccessAsync"/>) as separate effective Development access, is reported
/// separately (<see cref="CompanyModuleStateItem.IsDevelopmentBypassAccessible"/>), and never
/// creates, rewrites or misreports a persisted <see cref="CompanyModuleActivation"/> row — writes
/// stay bounded by the actual license above.
/// </para>
/// </remarks>
public sealed class CompanyModuleActivationService
{
    public const string EventActivated = "CompanyModuleActivated";
    public const string EventDeactivated = "CompanyModuleDeactivated";
    public const string EventDenied = "CompanyModuleActivationDenied";

    private static readonly IReadOnlyDictionary<string, AccessCatalogRegistry.AccessSubsystem> CatalogByCode =
        AccessCatalogRegistry.Subsystems
            .Where(item => CompanyModuleSubsystems.IsAllowed(item.Code))
            .ToDictionary(item => item.Code, StringComparer.Ordinal);

    private readonly Data.DatabaseContext _database;
    private readonly ICustomerLicenseRuntimeEvaluator _licenseEvaluator;
    private readonly CustomerProvisioningSettings _provisioningSettings;
    private readonly TimeProvider _timeProvider;
    private readonly Microsoft.Extensions.Logging.ILogger<CompanyModuleActivationService> _logger;
    private readonly string _deploymentMode;
    // D-169 (temporary, Development only): effective runtime access for module/feature gates.
    // Captured from the same gate options whose startup validation rejects the switch outside
    // Development. It never softens persisted-state reporting or activation writes.
    private readonly bool _developmentTestBypass;

    public CompanyModuleActivationService(
        Data.DatabaseContext database,
        ICustomerLicenseRuntimeEvaluator licenseEvaluator,
        IOptions<CustomerProvisioningSettings> provisioningSettings,
        TimeProvider timeProvider,
        Microsoft.Extensions.Logging.ILogger<CompanyModuleActivationService>? logger = null,
        IOptions<LicenseRuntimeGateOptions>? runtimeGateOptions = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _licenseEvaluator = licenseEvaluator ?? throw new ArgumentNullException(nameof(licenseEvaluator));
        ArgumentNullException.ThrowIfNull(provisioningSettings);
        _provisioningSettings = provisioningSettings.Value;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<CompanyModuleActivationService>.Instance;
        _deploymentMode = runtimeGateOptions?.Value?.DeploymentMode ?? LicenseDeploymentModes.Dedicated;
        _developmentTestBypass = runtimeGateOptions?.Value?.DevelopmentTestBypass == true;
    }

    public async Task<CompanyModuleQueryResult> GetCompanyModulesAsync(
        Guid companyId,
        Guid? requiredTenantId = null,
        CancellationToken cancellationToken = default)
    {
        var companyScope = await ResolveActiveCompanyAsync(companyId, requiredTenantId, cancellationToken);
        if (companyScope is null)
            return new CompanyModuleQueryResult(CompanyModuleQueryStatus.CompanyNotFound, null);

        var licenseContext = await EvaluateCompanyLicenseContextAsync(companyId, cancellationToken);
        var activations = await _database.CompanyModuleActivations
            .AsNoTracking()
            .Where(item => item.CompanyId == companyId)
            .ToListAsync(cancellationToken);

        var bySubsystem = activations.ToDictionary(item => item.SubsystemCode, StringComparer.Ordinal);
        var items = new List<CompanyModuleStateItem>(CompanyModuleSubsystems.All.Count);

        foreach (var code in CompanyModuleSubsystems.All)
        {
            bySubsystem.TryGetValue(code, out var row);
            var item = BuildModuleStateItem(code, companyScope.TenantId, licenseContext, row, _deploymentMode);
            items.Add(item);
        }

        // LicenseUsable/Status/ErrorCode report the actual installed license even under the
        // D-169 Development bypass; effective Development access travels in its own flag.
        var snapshot = new CompanyModulesSnapshot(
            companyScope.CompanyId,
            companyScope.TenantId,
            licenseContext.BoundCompanyReference,
            licenseContext.RuntimeResult.IsUsable,
            licenseContext.RuntimeResult.Status?.ToString(),
            licenseContext.RuntimeResult.ErrorCode,
            items,
            _developmentTestBypass);

        return new CompanyModuleQueryResult(CompanyModuleQueryStatus.Succeeded, snapshot);
    }

    /// <summary>
    /// Live fail-closed runtime entitlement + company-activation evaluation for a single module
    /// operation on <paramref name="companyId"/>. Re-validates the installation license envelope,
    /// deployment-mode <c>Restricted</c> rules (D-059 §7 / D-098), company entitlement ceiling,
    /// active company/tenant ownership, and persisted <see cref="CompanyModuleActivation"/> state.
    /// </summary>
    public async Task<CompanyModuleRuntimeAccessDecision> EvaluateModuleAccessAsync(
        Guid companyId,
        string subsystemCode,
        bool isWriteIntent,
        Guid? requiredTenantId = null,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty || !CompanyModuleSubsystems.IsAllowed(subsystemCode))
            return CompanyModuleRuntimeAccessDecision.Deny("module_code_invalid");

        var companyScope = await ResolveActiveCompanyAsync(companyId, requiredTenantId, cancellationToken);
        if (companyScope is null)
            return CompanyModuleRuntimeAccessDecision.Deny("company_not_found");

        // D-169: effective Development runtime access only. Company/tenant existence above is
        // still enforced; the persisted activation row and the actual license are untouched
        // (and are reported truthfully by GetCompanyModulesAsync/SetModuleActivationAsync).
        if (_developmentTestBypass)
            return CompanyModuleRuntimeAccessDecision.Allow(companyScope.TenantId);

        var licenseContext = await EvaluateCompanyLicenseContextAsync(companyId, cancellationToken);
        if (!licenseContext.RuntimeResult.IsUsable || licenseContext.RuntimeResult.ValidatedPayload is null)
        {
            return CompanyModuleRuntimeAccessDecision.Deny(
                licenseContext.RuntimeResult.ErrorCode ?? "license_invalid");
        }

        if (licenseContext.RuntimeResult.Status == LicenseStatus.Restricted)
        {
            if (isWriteIntent)
                return CompanyModuleRuntimeAccessDecision.Deny("license_restricted");

            if (string.Equals(_deploymentMode, LicenseDeploymentModes.Cloud, StringComparison.OrdinalIgnoreCase))
                return CompanyModuleRuntimeAccessDecision.Deny("license_cloud_expired");
        }

        var entitlement = EvaluateSubsystemEntitlement(licenseContext, subsystemCode);
        if (!entitlement.Allowed)
            return CompanyModuleRuntimeAccessDecision.Deny(entitlement.DenyCode ?? "module_not_entitled");

        var activation = await _database.CompanyModuleActivations
            .AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.SubsystemCode == subsystemCode)
            .Select(item => new { item.TenantId, item.IsEnabled })
            .SingleOrDefaultAsync(cancellationToken);

        if (activation is null || activation.TenantId != companyScope.TenantId || !activation.IsEnabled)
            return CompanyModuleRuntimeAccessDecision.Deny("module_not_activated_in_company");

        return CompanyModuleRuntimeAccessDecision.Allow(companyScope.TenantId);
    }

    /// <summary>
    /// Feature-level counterpart of <see cref="EvaluateModuleAccessAsync"/> (D-137 stage 3): decides whether
    /// <paramref name="companyId"/> may use <paramref name="featureCode"/> now. The license payload comes only
    /// from the runtime evaluator (signature, trust, installation binding, revocation and the enforcement
    /// switch — never a database row) and the company binding only from the signed provisioning mapping, so a
    /// direct service call has exactly the same failure modes as the HTTP gate. For v3, the pure policy engine
    /// decides Subject purchase → Company allocation → owning-module validity → value/count. A v1/v2 payload
    /// carries no feature contract, so every cataloged feature denies (fail-closed); an unknown feature code
    /// denies as well. Restricted read-only semantics match the module path. This is the single feature
    /// decision point: callers must not re-implement the check in controllers or endpoints.
    /// </summary>
    public async Task<CompanyModuleRuntimeAccessDecision> EvaluateFeatureAccessAsync(
        Guid companyId,
        string featureCode,
        int? requestedCount,
        bool isWriteIntent,
        Guid? requiredTenantId = null,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty || string.IsNullOrWhiteSpace(featureCode))
            return CompanyModuleRuntimeAccessDecision.Deny("feature_code_invalid");

        if (!LicenseFeatureCatalog.TryGetDefinition(featureCode, out var definition) || definition is null)
            return CompanyModuleRuntimeAccessDecision.Deny("feature_code_unknown");

        var companyScope = await ResolveActiveCompanyAsync(companyId, requiredTenantId, cancellationToken);
        if (companyScope is null)
            return CompanyModuleRuntimeAccessDecision.Deny("company_not_found");

        // D-169: effective Development runtime access only. Company/tenant existence above is
        // still enforced; the persisted activation row and the actual license are untouched
        // (and are reported truthfully by GetCompanyModulesAsync/SetModuleActivationAsync).
        if (_developmentTestBypass)
            return CompanyModuleRuntimeAccessDecision.Allow(companyScope.TenantId);

        var licenseContext = await EvaluateCompanyLicenseContextAsync(companyId, cancellationToken);
        if (!licenseContext.RuntimeResult.IsUsable || licenseContext.RuntimeResult.ValidatedPayload is null)
        {
            return CompanyModuleRuntimeAccessDecision.Deny(
                licenseContext.RuntimeResult.ErrorCode ?? "license_invalid");
        }

        if (licenseContext.RuntimeResult.Status == LicenseStatus.Restricted)
        {
            if (isWriteIntent)
                return CompanyModuleRuntimeAccessDecision.Deny("license_restricted");

            if (string.Equals(_deploymentMode, LicenseDeploymentModes.Cloud, StringComparison.OrdinalIgnoreCase))
                return CompanyModuleRuntimeAccessDecision.Deny("license_cloud_expired");
        }

        var payload = licenseContext.RuntimeResult.ValidatedPayload;
        if (payload.FormatVersion != LicensePayload.SubjectEntitlementFormatVersion)
        {
            // v1/v2 carry no signed feature contract: a cataloged feature can never be granted from them.
            return CompanyModuleRuntimeAccessDecision.Deny("feature_not_in_license");
        }

        if (licenseContext.HasInstallationMismatch)
            return CompanyModuleRuntimeAccessDecision.Deny("company_installation_mismatch");

        if (string.IsNullOrWhiteSpace(licenseContext.BoundCompanyReference))
            return CompanyModuleRuntimeAccessDecision.Deny("company_not_entitled");

        var featureDecision = EntitlementPolicyEngine.EvaluateFeatureV3(
            payload, licenseContext.BoundCompanyReference, featureCode, _timeProvider.GetUtcNow(), requestedCount);
        if (!featureDecision.Allowed)
            return CompanyModuleRuntimeAccessDecision.Deny(featureDecision.DenyCode ?? "feature_not_entitled");

        // The owning module must also be enabled in the company (the same activation state the module gate
        // checks), so a feature can never be used inside a module the company deactivated.
        var activation = await _database.CompanyModuleActivations
            .AsNoTracking()
            .Where(item => item.CompanyId == companyId && item.SubsystemCode == definition.RequiredModule)
            .Select(item => new { item.TenantId, item.IsEnabled })
            .SingleOrDefaultAsync(cancellationToken);

        if (activation is null || activation.TenantId != companyScope.TenantId || !activation.IsEnabled)
            return CompanyModuleRuntimeAccessDecision.Deny("module_not_activated_in_company");

        return CompanyModuleRuntimeAccessDecision.Allow(companyScope.TenantId);
    }

    /// <summary>
    /// The cataloged owning module of a feature code, or null when the code is unknown. Gate and guard layers
    /// use it to refuse a feature declared on an endpoint/service operation of another module.
    /// </summary>
    public static string? GetOwningModule(string? featureCode) =>
        LicenseFeatureCatalog.TryGetDefinition(featureCode, out var definition) && definition is not null
            ? definition.RequiredModule
            : null;

    public async Task<CompanyModuleMutationResult> SetModuleActivationAsync(
        SetCompanyModuleActivationCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (command.ActorUserId == Guid.Empty)
            throw new ArgumentException("Authenticated actor user id is required.", nameof(command));

        if (!CompanyModuleSubsystems.IsAllowed(command.SubsystemCode))
        {
            return new CompanyModuleMutationResult(
                CompanyModuleMutationStatus.InvalidSubsystemCode,
                "module_code_invalid",
                "کد زیرسیستم معتبر نیست.",
                null);
        }

        var normalizedReason = NormalizeReason(command.ChangeReason, out var reasonValid);
        if (!reasonValid)
        {
            return new CompanyModuleMutationResult(
                CompanyModuleMutationStatus.InvalidChangeReason,
                "change_reason_invalid",
                "علت تغییر معتبر نیست یا از حد مجاز طولانی‌تر است.",
                null);
        }

        byte[]? expectedRowVersion = null;
        if (command.RowVersionBase64 is not null)
        {
            try
            {
                expectedRowVersion = System.Convert.FromBase64String(command.RowVersionBase64);
            }
            catch (FormatException)
            {
                return new CompanyModuleMutationResult(
                    CompanyModuleMutationStatus.InvalidRowVersion,
                    "row_version_invalid",
                    "نشانه هم‌زمانی (rowVersion) معتبر نیست.",
                    null);
            }
        }

        var companyScope = await ResolveActiveCompanyAsync(
            command.CompanyId, command.RequiredTenantId, cancellationToken);
        if (companyScope is null)
        {
            return new CompanyModuleMutationResult(
                CompanyModuleMutationStatus.CompanyNotFound,
                "company_not_found",
                "شرکت مورد نظر یافت نشد.",
                null);
        }

        var licenseContext = await EvaluateCompanyLicenseContextAsync(command.CompanyId, cancellationToken);
        var entitlement = EvaluateSubsystemEntitlement(licenseContext, command.SubsystemCode);
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        // Without a usable validated license on this installation, no module configuration write may proceed.
        if (!licenseContext.RuntimeResult.IsUsable || licenseContext.RuntimeResult.ValidatedPayload is null)
        {
            var licenseError = licenseContext.RuntimeResult.ErrorCode ?? "license_invalid";
            return await RecordDeniedMutationAsync(
                companyScope,
                command,
                normalizedReason,
                licenseError,
                "مجوز معتبر و فعال روی این نصب یافت نشد؛ تغییر وضعیت ماژول مجاز نیست.",
                now,
                cancellationToken);
        }

        // Restricted mode (D-059 §7 / D-098) blocks state-changing module configuration writes.
        if (licenseContext.RuntimeResult.Status == LicenseStatus.Restricted)
        {
            return await RecordDeniedMutationAsync(
                companyScope,
                command,
                normalizedReason,
                "license_restricted",
                "مجوز نصب در وضعیت محدود (فقط‌خواندنی) قرار دارد و تغییر وضعیت ماژول مجاز نیست.",
                now,
                cancellationToken);
        }

        // Enabling a module is strictly bounded by an active, validated license entitlement.
        if (command.IsEnabled && !entitlement.Allowed)
        {
            var denyCode = entitlement.DenyCode ?? "module_not_entitled";
            return await RecordDeniedMutationAsync(
                companyScope,
                command,
                normalizedReason,
                denyCode,
                "فعال‌سازی این زیرسیستم در سقف مجوز معتبر فعلی این شرکت مجاز نیست.",
                now,
                cancellationToken);
        }

        await using var transaction = _database.Database.IsRelational()
            ? await _database.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
            : null;

        var existing = await _database.CompanyModuleActivations
            .SingleOrDefaultAsync(
                item => item.CompanyId == command.CompanyId && item.SubsystemCode == command.SubsystemCode,
                cancellationToken);

        bool? previousEnabled = existing?.IsEnabled;
        string? previousSource = existing?.Source;
        CompanyModuleActivation targetRow;

        if (existing is not null)
        {
            if (existing.TenantId != companyScope.TenantId)
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(cancellationToken);

                return new CompanyModuleMutationResult(
                    CompanyModuleMutationStatus.ConcurrencyConflict,
                    "tenant_integrity_conflict",
                    "عدم تطابق مالکیت مستأجر در رکورد فعال‌سازی ماژول شناسایی شد.",
                    null);
            }

            if (expectedRowVersion is null)
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(cancellationToken);

                return new CompanyModuleMutationResult(
                    CompanyModuleMutationStatus.InvalidRowVersion,
                    "row_version_required",
                    "نشانه هم‌زمانی (rowVersion) برای به‌روزرسانی وضعیت ماژول الزامی است.",
                    null);
            }

            if (!existing.RowVersion.AsSpan().SequenceEqual(expectedRowVersion))
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(cancellationToken);

                return new CompanyModuleMutationResult(
                    CompanyModuleMutationStatus.ConcurrencyConflict,
                    "concurrency_conflict",
                    "وضعیت این ماژول هم‌زمان توسط کاربر دیگری تغییر کرده است؛ صفحه را تازه‌سازی کنید.",
                    null);
            }

            _database.Entry(existing).Property(item => item.RowVersion).OriginalValue = expectedRowVersion;

            var effectiveUpdatedAt = now >= existing.CreatedAtUtc ? now : existing.CreatedAtUtc;
            existing.IsEnabled = command.IsEnabled;
            existing.Source = CompanyModuleActivationSources.Administration;
            existing.UpdatedAtUtc = effectiveUpdatedAt;
            existing.UpdatedByUserId = command.ActorUserId;
            existing.ChangeReason = normalizedReason;
            // Force a row update even when IsEnabled is unchanged so SQL Server advances RowVersion.
            _database.Entry(existing).Property(item => item.UpdatedAtUtc).IsModified = true;
            targetRow = existing;
        }
        else
        {
            if (command.RowVersionBase64 is not null)
            {
                if (transaction is not null)
                    await transaction.RollbackAsync(cancellationToken);

                return new CompanyModuleMutationResult(
                    CompanyModuleMutationStatus.ConcurrencyConflict,
                    "concurrency_conflict",
                    "وضعیت این ماژول هم‌زمان تغییر کرده است؛ اطلاعات را تازه‌سازی کنید.",
                    null);
            }

            targetRow = new CompanyModuleActivation
            {
                TenantId = companyScope.TenantId,
                CompanyId = companyScope.CompanyId,
                SubsystemCode = command.SubsystemCode,
                IsEnabled = command.IsEnabled,
                Source = CompanyModuleActivationSources.Administration,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
                UpdatedByUserId = command.ActorUserId,
                ChangeReason = normalizedReason,
            };
            _database.CompanyModuleActivations.Add(targetRow);
        }

        _database.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            UserId = command.ActorUserId,
            TenantId = companyScope.TenantId,
            CompanyId = companyScope.CompanyId,
            EventType = command.IsEnabled ? EventActivated : EventDeactivated,
            EntityType = nameof(CompanyModuleActivation),
            EntityId = targetRow.Id.ToString("D"),
            OccurredAtUtc = now,
            CorrelationId = System.Diagnostics.Activity.Current?.Id,
            IpAddress = AuthenticationService.GetAuditIP(command.IpAddress),
            DetailsJson = InstallationAdminAudit.Serialize(new
            {
                subsystemCode = command.SubsystemCode,
                previousEnabled,
                isEnabled = command.IsEnabled,
                previousSource,
                source = CompanyModuleActivationSources.Administration,
                reason = normalizedReason,
                actorKind = command.ActorIsInstallationAdministrator
                    ? "InstallationAdministrator"
                    : "CompanyManager",
            }),
        });

        try
        {
            await _database.SaveChangesAsync(cancellationToken);
            if (transaction is not null)
                await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException ex)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(
                _logger,
                ex,
                "Optimistic concurrency conflict while updating module {SubsystemCode} for company {CompanyId}.",
                command.SubsystemCode,
                command.CompanyId);

            if (transaction is not null)
                await transaction.RollbackAsync(cancellationToken);
            _database.ChangeTracker.Clear();

            return new CompanyModuleMutationResult(
                CompanyModuleMutationStatus.ConcurrencyConflict,
                "concurrency_conflict",
                "وضعیت این ماژول هم‌زمان توسط کاربر دیگری تغییر کرده است؛ صفحه را تازه‌سازی کنید.",
                null);
        }
        catch (DbUpdateException ex) when (IsRecognizedConcurrencyConflict(ex))
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogWarning(
                _logger,
                ex,
                "Unique-key or deadlock conflict while updating module {SubsystemCode} for company {CompanyId}.",
                command.SubsystemCode,
                command.CompanyId);

            if (transaction is not null)
                await transaction.RollbackAsync(cancellationToken);
            _database.ChangeTracker.Clear();

            return new CompanyModuleMutationResult(
                CompanyModuleMutationStatus.ConcurrencyConflict,
                "concurrency_conflict",
                "تغییر هم‌زمان روی همین زیرسیستم شناسایی شد؛ اطلاعات را تازه‌سازی کنید.",
                null);
        }
        catch (DbUpdateException ex)
        {
            Microsoft.Extensions.Logging.LoggerExtensions.LogError(
                _logger,
                ex,
                "Unexpected database update failure while updating module {SubsystemCode} for company {CompanyId}.",
                command.SubsystemCode,
                command.CompanyId);

            if (transaction is not null)
                await transaction.RollbackAsync(cancellationToken);
            _database.ChangeTracker.Clear();
            throw;
        }

        var updatedItem = BuildModuleStateItem(
            command.SubsystemCode, companyScope.TenantId, licenseContext, targetRow, _deploymentMode);

        return new CompanyModuleMutationResult(
            CompanyModuleMutationStatus.Succeeded,
            null,
            null,
            updatedItem);
    }

    private async Task<CompanyModuleMutationResult> RecordDeniedMutationAsync(
        ActiveCompanyScope companyScope,
        SetCompanyModuleActivationCommand command,
        string? normalizedReason,
        string denyCode,
        string errorMessage,
        DateTime occurredAtUtc,
        CancellationToken cancellationToken)
    {
        _database.SecurityAuditEvents.Add(new SecurityAuditEvent
        {
            UserId = command.ActorUserId,
            TenantId = companyScope.TenantId,
            CompanyId = companyScope.CompanyId,
            EventType = EventDenied,
            EntityType = nameof(CompanyModuleActivation),
            EntityId = command.SubsystemCode,
            OccurredAtUtc = occurredAtUtc,
            CorrelationId = System.Diagnostics.Activity.Current?.Id,
            IpAddress = AuthenticationService.GetAuditIP(command.IpAddress),
            DetailsJson = InstallationAdminAudit.Serialize(new
            {
                subsystemCode = command.SubsystemCode,
                requestedEnabled = command.IsEnabled,
                denyCode,
                reason = normalizedReason,
                actorKind = command.ActorIsInstallationAdministrator
                    ? "InstallationAdministrator"
                    : "CompanyManager",
            }),
        });

        await _database.SaveChangesAsync(cancellationToken);

        return new CompanyModuleMutationResult(
            CompanyModuleMutationStatus.DeniedByLicenseCeiling,
            denyCode,
            errorMessage,
            null);
    }

    private async Task<ActiveCompanyScope?> ResolveActiveCompanyAsync(
        Guid companyId,
        Guid? requiredTenantId,
        CancellationToken cancellationToken)
    {
        if (companyId == Guid.Empty)
            return null;

        var company = await _database.Companies
            .AsNoTracking()
            .Where(item => item.Id == companyId && item.IsActive)
            .Select(item => new { item.Id, item.TenantId })
            .SingleOrDefaultAsync(cancellationToken);
        if (company is null)
            return null;

        if (requiredTenantId.HasValue && company.TenantId != requiredTenantId.Value)
            return null;

        if (company.TenantId is { } tenantId)
        {
            var activeTenant = await _database.Tenants
                .AsNoTracking()
                .AnyAsync(tenant => tenant.Id == tenantId && tenant.IsActive, cancellationToken);
            if (!activeTenant)
                return null;
        }

        return new ActiveCompanyScope(company.Id, company.TenantId);
    }

    private async Task<CompanyLicenseEvaluationContext> EvaluateCompanyLicenseContextAsync(
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var installationId = _provisioningSettings.InstallationId?.Trim();
        var runtimeResult = string.IsNullOrWhiteSpace(installationId)
            ? CustomerLicenseRuntimeResult.Rejected("license_missing")
            : await _licenseEvaluator.EvaluateCurrentAsync(installationId, cancellationToken);

        var setupRecord = await _database.CompanySetupRecords
            .AsNoTracking()
            .Where(record => record.CompanyId == companyId)
            .Select(record => new { record.CompanyReference, record.InstallationId })
            .SingleOrDefaultAsync(cancellationToken);

        string? boundReference = null;
        var hasInstallationMismatch = false;
        if (setupRecord is not null)
        {
            if (!string.IsNullOrWhiteSpace(installationId) &&
                string.Equals(setupRecord.InstallationId, installationId, StringComparison.Ordinal))
            {
                boundReference = setupRecord.CompanyReference;
            }
            else
            {
                hasInstallationMismatch = true;
            }
        }

        return new CompanyLicenseEvaluationContext(runtimeResult, boundReference, hasInstallationMismatch);
    }

    private EntitlementPolicyEngine.Decision EvaluateSubsystemEntitlement(
        CompanyLicenseEvaluationContext context,
        string subsystemCode)
    {
        if (!context.RuntimeResult.IsUsable || context.RuntimeResult.ValidatedPayload is null)
        {
            return EntitlementPolicyEngine.Decision.Deny(
                context.RuntimeResult.ErrorCode ?? "license_invalid");
        }

        if (context.HasInstallationMismatch)
            return EntitlementPolicyEngine.Decision.Deny("company_installation_mismatch");

        var payload = context.RuntimeResult.ValidatedPayload;
        if (payload.FormatVersion == LicensePayload.CurrentFormatVersion)
        {
            if (string.IsNullOrWhiteSpace(context.BoundCompanyReference) ||
                !CustomerCompanyEntitlementResolver.IsReferenceEntitled(payload, context.BoundCompanyReference))
            {
                return EntitlementPolicyEngine.Decision.Deny("company_not_entitled");
            }

            return EntitlementPolicyEngine.EvaluateModule(
                payload, context.BoundCompanyReference, subsystemCode);
        }

        if (payload.FormatVersion == LicensePayload.LegacyFormatVersion)
            return EntitlementPolicyEngine.EvaluateLegacySubsystem(payload, subsystemCode);

        // Payload v3 reaches this point only when the runtime evaluator accepted it (Licensing:
        // SubjectEntitlementEnforcement:Enabled, signature, binding, canonical form, v3 validation, deployment
        // model). Subject -> Company -> Module and the per-module Cloud access period are decided by the pure
        // v3 policy; an unmapped company or any missing link denies and nothing is inherited.
        if (payload.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion)
        {
            if (string.IsNullOrWhiteSpace(context.BoundCompanyReference))
                return EntitlementPolicyEngine.Decision.Deny("company_not_entitled");

            return EntitlementPolicyEngine.EvaluateModuleV3(
                payload, context.BoundCompanyReference, subsystemCode, _timeProvider.GetUtcNow());
        }

        return EntitlementPolicyEngine.Decision.Deny("unsupported_license_format");
    }

    private CompanyModuleStateItem BuildModuleStateItem(
        string subsystemCode,
        Guid? companyTenantId,
        CompanyLicenseEvaluationContext licenseContext,
        CompanyModuleActivation? row,
        string deploymentMode)
    {
        var entitlement = EvaluateSubsystemEntitlement(licenseContext, subsystemCode);
        var validRow = row is not null && row.TenantId == companyTenantId ? row : null;
        var isActivatedInCompany = validRow?.IsEnabled == true;
        var isCloudRestricted = licenseContext.RuntimeResult.Status == LicenseStatus.Restricted &&
            string.Equals(deploymentMode, LicenseDeploymentModes.Cloud, StringComparison.OrdinalIgnoreCase);
        var isEffectivelyEnabled = entitlement.Allowed && isActivatedInCompany && !isCloudRestricted;

        var title = CatalogByCode.TryGetValue(subsystemCode, out var catalogItem)
            ? catalogItem.Title
            : subsystemCode;
        var scope = catalogItem?.EntitlementScope ?? AccessCatalogRegistry.EntitlementScopeCompany;

        // D-169: entitlement/deny code, persisted activation and license-effective enablement
        // stay truthful under the Development bypass (a saved deactivation therefore reports
        // IsActivatedInCompany=false here and in the SetModuleActivationAsync response).
        // Effective Development access is exposed only through the separate last flag.
        return new CompanyModuleStateItem(
            subsystemCode,
            title,
            scope,
            entitlement.Allowed,
            entitlement.DenyCode,
            isActivatedInCompany,
            isEffectivelyEnabled,
            validRow?.Source,
            validRow is null ? null : DateTime.SpecifyKind(validRow.UpdatedAtUtc, DateTimeKind.Utc),
            validRow?.UpdatedByUserId,
            validRow?.ChangeReason,
            validRow is null ? null : System.Convert.ToBase64String(validRow.RowVersion),
            _developmentTestBypass);
    }

    private static string? NormalizeReason(string? rawReason, out bool valid)
    {
        valid = true;
        if (string.IsNullOrWhiteSpace(rawReason))
            return null;

        var trimmed = rawReason.Trim();
        if (trimmed.Length > CompanyModuleActivationRules.MaxChangeReasonLength ||
            trimmed.Any(char.IsControl))
        {
            valid = false;
            return null;
        }

        return trimmed;
    }

    private static bool IsRecognizedConcurrencyConflict(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is Microsoft.Data.SqlClient.SqlException { Number: 2601 or 2627 or 1205 })
                return true;
        }

        return false;
    }

    private sealed record ActiveCompanyScope(Guid CompanyId, Guid? TenantId);

    private sealed record CompanyLicenseEvaluationContext(
        CustomerLicenseRuntimeResult RuntimeResult,
        string? BoundCompanyReference,
        bool HasInstallationMismatch);
}
