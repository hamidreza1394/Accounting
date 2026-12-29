using Domain;
using Faranou.Licensing.Contracts;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Application.Parties;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Proformas;
using Microsoft.AspNetCore.Http;
using Infrastructure.DatabaseTopology;
using Infrastructure.Hosting;
using Infrastructure.Licensing;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Access;

/// <summary>Kind of server operation that touches module-owned data (not only HTTP).</summary>
public enum ModuleOperationSurface
{
    HttpEndpoint = 0,
    DirectService = 1,
    BackgroundJob = 2,
    Export = 3,
}

/// <summary>A module code and the single /api/v1 route prefix whose every endpoint it governs.</summary>
public sealed record ModuleRouteBinding(string ModuleCode, string RoutePrefix);

/// <summary>Why a route is outside every module gate.</summary>
public enum ModuleIndependenceStatus
{
    /// <summary>Genuinely module-independent (identity, installation level, RBAC, ...).</summary>
    Independent = 0,

    /// <summary>
    /// Module-backed data that is NOT gated today because the owner has not decided its module. This is a known
    /// gap, not an approval; the list is capped by <c>ModuleEnforcementCoverageTests</c>.
    /// </summary>
    KnownGapPendingOwnerDecision = 1,
}

/// <summary>An /api/v1 route (group) that is outside every module gate, with the reason and its status.</summary>
public sealed record ModuleIndependentRoute(
    string Pattern,
    string Reason,
    bool Exact = false,
    ModuleIndependenceStatus Status = ModuleIndependenceStatus.Independent);

/// <summary>A non-HTTP service that operates on module data and the mechanism that enforces the module.</summary>
public sealed record ModuleDirectOperation(string ModuleCode, ModuleOperationSurface Surface, Type ServiceType, string Enforcement);

/// <summary>A hosted/background service that is deliberately module-independent, with the reason.</summary>
public sealed record ModuleIndependentBackgroundService(Type ServiceType, string Reason);

/// <summary>
/// The single, data-driven registry of server-side module enforcement (D-059/D-060/D-137). UI hiding is not
/// security: every API route is either claimed by exactly one module here (and must then carry the module gate),
/// or is listed once, with a reason, as module-independent. The guard test
/// <c>ModuleEnforcementCoverageTests</c> enumerates the real endpoint table against this data, and
/// <see cref="CompanyModuleGateMiddleware"/> denies (fail-closed) a request to a claimed route whose endpoint
/// lacks the matching gate, so a forgotten annotation cannot silently bypass the policy.
/// </summary>
/// <remarks>
/// The per-request decision itself stays in <see cref="ModuleAccessPolicy"/> (valid license entitlement v1/v2/v3,
/// company activation, Dedicated/Cloud expiry semantics, tenant/company ownership from server context) and
/// user permission checks stay in <see cref="CompanyAccessService"/>; this registry only decides WHICH operations
/// are subject to it. Precedence at the middleware: the module of <see cref="CompanyModuleEndpointMetadata"/> wins;
/// without it a <c>TradeGateMarker</c> counts as <c>TRADE_IMPORT</c>; the effective module must equal the module
/// that claims the request path, otherwise the request is denied.
/// </remarks>
public static class ModuleEnforcementRegistry
{
    public const string ApiPrefix = "/api/v1";

    /// <summary>
    /// One entry per <see cref="CompanyModuleSubsystems.All"/> code. Only TRADE_IMPORT has routes today; the other
    /// prefixes (<c>/api/v1/{code}</c>) are a reservation: a future endpoint there is denied unless gated.
    /// </summary>
    public static IReadOnlyList<ModuleRouteBinding> Modules { get; } =
    [
        new(CompanyModuleSubsystems.TradeImport, ApiPrefix + "/trade"),
        new(CompanyModuleSubsystems.Finance, ApiPrefix + "/finance"),
        new(CompanyModuleSubsystems.Sales, ApiPrefix + "/sales"),
        new(CompanyModuleSubsystems.Inventory, ApiPrefix + "/inventory"),
        new(CompanyModuleSubsystems.Treasury, ApiPrefix + "/treasury"),
    ];

    /// <summary>
    /// Module-independent /api/v1 routes. Matching is by whole path segments against the route template.
    /// A new route that is neither under a module prefix nor listed here fails the guard test.
    /// </summary>
    public static IReadOnlyList<ModuleIndependentRoute> IndependentRoutes { get; } =
    [
        new(ApiPrefix + "/session", "Session identity and logout; no module data."),
        new(ApiPrefix + "/antiforgery", "Anti-forgery token issuance; no module data."),
        new(ApiPrefix + "/me", "Own profile, sessions, permissions and membership requests of the signed-in user; no module data."),
        new(ApiPrefix + "/context", "Work-context (company and fiscal period) selection; module gates consume it, it holds no module data."),
        new(ApiPrefix + "/companies", "Directory of the companies the user belongs to (CompanyAccessService); no module data.", Exact: true),
        new(ApiPrefix + "/companies/{companyId:guid}/overview", "Company overview header (name, periods); no module data.", Exact: true),
        new(ApiPrefix + "/companies/{companyId:guid}/users", "Company user directory and provisioning (RBAC/membership), must stay reachable while a module is unlicensed."),
        new(ApiPrefix + "/companies/{companyId:guid}/org", "HR organisational structure: no server module code exists for HR (CompanyModuleSubsystems) and hr.* permissions are module-ungated by CompanyModulePermissionClassifier; owner decision pending (D-137 stage 3 PendingOwnerDecision). Known gap, not an approval.",
            Status: ModuleIndependenceStatus.KnownGapPendingOwnerDecision),
        new(ApiPrefix + "/corporate-groups", "Corporate group directory (D-033..D-038); authorised per CompanyAccessService, not a licensed module."),
        new(ApiPrefix + "/operator/customer-boundaries", "Infrastructure operator boundary tooling; not tenant module data."),
        new(ApiPrefix + "/provisioning", "Installation provisioning/enrollment; installation level, no company module data."),
        new(ApiPrefix + "/licensing", "Licensing status/import/amendments; installation level, must work while a module is unlicensed."),
        new(ApiPrefix + "/admin/tenants", "Tenant administration (installation administrator)."),
        new(ApiPrefix + "/admin/file-storage", "File storage of the installation (installation administrator); serves no file content."),
        new(ApiPrefix + "/admin/users", "User and session administration (identity/security)."),
        new(ApiPrefix + "/admin/security", "Security audit administration (identity/security)."),
        new(ApiPrefix + "/admin/access/catalog", "Access catalog (subsystems/menus/forms) metadata."),
        new(ApiPrefix + "/admin/permission-catalog", "Permission catalog metadata."),
        new(ApiPrefix + "/admin/permission-templates", "Permission template metadata."),
        new(ApiPrefix + "/admin/companies", "Administrative company list.", Exact: true),
        new(ApiPrefix + "/admin/companies/{companyId:guid}/modules", "Module activation administration; must stay reachable while a module is unlicensed so an administrator can recover."),
        new(ApiPrefix + "/admin/companies/{companyId:guid}/fiscal-periods", "Core fiscal year administration; not owned by a licensed module."),
        new(ApiPrefix + "/admin/companies/{companyId:guid}/roles", "Company role administration (RBAC)."),
        new(ApiPrefix + "/admin/companies/{companyId:guid}/effective-permissions", "Effective permission inspection (RBAC)."),
        new(ApiPrefix + "/admin/companies/{companyId:guid}/membership-requests", "Membership request approval (RBAC)."),
    ];

    /// <summary>
    /// Non-HTTP services that operate on module data. Every one of them enforces the module itself, so they are
    /// safe to call from jobs/imports/exports as well as from HTTP. No module-owned job or export exists today.
    /// </summary>
    public static IReadOnlyList<ModuleDirectOperation> DirectOperations { get; } =
    [
        Trade(typeof(PartyService)),
        Trade(typeof(ProductService)),
        Trade(typeof(ProformaService)),
        Trade(typeof(ImportCaseService)),
        Trade(typeof(TradeBusinessProfileService)),
    ];

    /// <summary>Hosted services of the Server host; none operates on module-owned data.</summary>
    public static IReadOnlyList<ModuleIndependentBackgroundService> IndependentBackgroundServices { get; } =
    [
        new(typeof(PendingDatabaseMigrationCheckService), "Reads migration state only."),
        new(typeof(DatabaseTopologyStartupSnapshot), "Reads database topology configuration only."),
        new(typeof(Infrastructure.Licensing.KeyProtection.KeyProtectionDiagnosticsHostedService),
            "Writes the secret-free key-protection selection report only; reads no module-owned data."),
        new(typeof(Infrastructure.Licensing.InstallationIdentityRecoveryService),
            "Restores a lost installation ID from the installed license; reads no module-owned data."),
        new(typeof(Infrastructure.Files.FileMaintenanceService),
            "Retention of stored files by reference only; never reads or changes a module record."),
    ];

    private static ModuleDirectOperation Trade(Type serviceType) =>
        new(CompanyModuleSubsystems.TradeImport, ModuleOperationSurface.DirectService, serviceType,
            "Constructor-injected ITradeModuleEntitlement (CompanyModuleTradeEntitlement -> ModuleAccessPolicy) checked in every operation");

    /// <summary>Finds the module that claims <paramref name="path"/> (whole-segment prefix match).</summary>
    public static bool TryResolveModuleForPath(string? path, out string moduleCode)
    {
        foreach (var binding in Modules)
        {
            if (MatchesSegmentPrefix(path, binding.RoutePrefix, exact: false))
            {
                moduleCode = binding.ModuleCode;
                return true;
            }
        }

        moduleCode = string.Empty;
        return false;
    }

    public static bool IsModuleIndependent(string? pattern) =>
        IndependentRoutes.Any(route => MatchesSegmentPrefix(pattern, route.Pattern, route.Exact));

    internal static bool MatchesSegmentPrefix(string? path, string prefix, bool exact)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        var normalized = path.Length > 1 ? path.TrimEnd('/') : path;
        if (string.Equals(normalized, prefix, StringComparison.OrdinalIgnoreCase))
            return true;

        return !exact &&
               normalized.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// Input of the module access decision: server-derived values only, never client-supplied tenant ids.
/// <see cref="FeatureCode"/> (with <see cref="RequestedFeatureCount"/>) is optional: when set, the decision
/// additionally requires the cataloged feature to be entitled for the company in the same installed license
/// (D-137 stage 3), evaluated by the same single decision point — never a per-endpoint re-implementation.
/// </summary>
public sealed record ModuleAccessRequest(
    Guid CompanyId,
    string ModuleCode,
    bool IsWriteIntent,
    Guid? RequiredTenantId,
    string? FeatureCode = null,
    int? RequestedFeatureCount = null);

public enum ModuleScopeOutcome
{
    /// <summary>No additional scope restriction; the company-scoped decision applies unchanged.</summary>
    CompanyScope = 0,
    Denied = 1,
}

public sealed record ModuleScopeResolution(ModuleScopeOutcome Outcome, string? DenyCode = null)
{
    public static ModuleScopeResolution CompanyScope { get; } = new(ModuleScopeOutcome.CompanyScope);

    public static ModuleScopeResolution Deny(string denyCode) => new(ModuleScopeOutcome.Denied, denyCode);
}

/// <summary>Thrown by adapters that must return a bool (Trade port) when the module decision itself failed.</summary>
public sealed class ModuleEvaluationFailedException : Exception
{
    public ModuleEvaluationFailedException()
        : base("Module access evaluation failed; access is denied (fail-closed).")
    {
    }
}

/// <summary>
/// Extension point for a future license-subject scope (for example Individual / AccountingScope): it can only
/// veto, never widen, the company decision, so plugging it in cannot grant access that the signed entitlement,
/// the company activation or the deployment-mode rules deny. Not implemented or registered here (the scope
/// runtime is a separate work item); without a registration <see cref="ModuleAccessPolicy"/> is company-scoped.
/// </summary>
/// <remarks>
/// <see cref="ModuleAccessRequest"/> carries only server-derived values (company from the verified work context or an
/// authorised company route, tenant from the trusted resolver). An implementation must treat every other input
/// (headers, query, body) as unverified and must not read a subject, scope or tenant from the client. A thrown
/// exception or a null result denies (fail-closed).
/// </remarks>
public interface IModuleScopeResolver
{
    Task<ModuleScopeResolution> ResolveAsync(ModuleAccessRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The single runtime decision used by the HTTP gate (layers 1-2) and <see cref="CompanyModuleServiceGuard"/>:
/// optional scope veto, then <see cref="CompanyModuleActivationService.EvaluateModuleAccessAsync"/>, which composes
/// the valid license entitlement (v1/v2/v3), company activation, Dedicated (support expiry never blocks) versus
/// Cloud (only that module's accessUntil blocks it) rules, subscription/Restricted state and tenant/company
/// ownership. Any evaluation error denies (fail-closed).
/// </summary>
public static class ModuleAccessPolicy
{
    /// <summary>DenyCode of a decision that could not be evaluated; HTTP maps it to 503 (not a business denial).</summary>
    public const string EvaluationFailedCode = "module_evaluation_failed";

    public static async Task<CompanyModuleRuntimeAccessDecision> EvaluateAsync(
        CompanyModuleActivationService activation,
        ModuleAccessRequest request,
        IModuleScopeResolver? scopeResolver,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(activation);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(logger);

        try
        {
            if (scopeResolver is not null)
            {
                var scope = await scopeResolver.ResolveAsync(request, cancellationToken);
                if (scope is null || scope.Outcome != ModuleScopeOutcome.CompanyScope)
                    return CompanyModuleRuntimeAccessDecision.Deny(scope?.DenyCode ?? "module_scope_denied");
            }

            return await activation.EvaluateModuleAccessAsync(
                request.CompanyId,
                request.ModuleCode,
                request.IsWriteIntent,
                request.RequiredTenantId,
                cancellationToken)
                .ContinueWithFeatureStepAsync(activation, request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            logger.LogError(
                exception,
                "Module access evaluation failed for module {ModuleCode}; denying fail-closed.",
                request.ModuleCode);
            return CompanyModuleRuntimeAccessDecision.Deny(EvaluationFailedCode);
        }
    }

    /// <summary>
    /// Evaluates only the signed module/feature entitlement for an Individual scope, using the existing
    /// scope binding and runtime evaluator result. This is NOT authorization: callers must independently
    /// authenticate the user, resolve an active scope membership and permissions from storage, enforce
    /// activation and request security, and obtain the tenant from the trusted server-side resolver.
    /// Never use a client-provided binding or tenant as proof. No endpoint is wired to this method yet.
    /// The runtime result must be freshly obtained from ICustomerLicenseRuntimeEvaluator, not a cached
    /// or hand-constructed result; this method does not itself validate signatures or revocation.
    /// </summary>
    public static EntitlementPolicyEngine.Decision EvaluateIndividualEntitlement(
        CustomerLicenseRuntimeResult? evaluation,
        StoredAccountingScope? storedScope,
        Guid? requiredTenantId,
        string? installationId,
        string? moduleCode,
        string? featureCode,
        int? requestedFeatureCount,
        DateTimeOffset nowUtc,
        bool enforcementEnabled,
        string? expectedDeploymentModel)
    {
        if (storedScope?.Binding is not { Kind: AccountingScopeKind.Individual } binding ||
            storedScope.TenantId == Guid.Empty ||
            requiredTenantId is null || requiredTenantId == Guid.Empty ||
            storedScope.TenantId != requiredTenantId ||
            string.IsNullOrWhiteSpace(installationId) ||
            !string.Equals(storedScope.InstallationId, installationId, StringComparison.Ordinal))
        {
            return EntitlementPolicyEngine.Decision.Deny("scope_not_entitled");
        }

        var license = CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(
            evaluation, binding.ScopeReference, binding.SubjectReference, installationId);
        var module = CustomerScopeEntitlementResolver.EvaluateModule(
            license, moduleCode, nowUtc, enforcementEnabled, expectedDeploymentModel);
        if (!module.Allowed)
            return module;

        if (featureCode is null)
            return requestedFeatureCount is null
                ? module
                : EntitlementPolicyEngine.Decision.Deny("feature_code_invalid");

        if (string.IsNullOrWhiteSpace(featureCode))
            return EntitlementPolicyEngine.Decision.Deny("feature_code_invalid");

        if (!LicenseFeatureCatalog.TryGetDefinition(featureCode, out var definition) || definition is null)
            return EntitlementPolicyEngine.Decision.Deny("feature_code_unknown");

        if (!string.Equals(definition.RequiredModule, moduleCode, StringComparison.Ordinal))
            return EntitlementPolicyEngine.Decision.Deny("feature_module_mismatch");

        return CustomerScopeEntitlementResolver.EvaluateFeature(
            license, featureCode, nowUtc, enforcementEnabled, expectedDeploymentModel, requestedFeatureCount);
    }

    /// <summary>
    /// The optional feature step of the same decision: when the request carries a feature code and the module
    /// decision allowed, the cataloged feature must also be entitled for the company right now (purchase,
    /// allocation, owning module validity and value/count via the pure policy engine). Any failure denies with
    /// its stable code; a thrown exception denies fail-closed like every other evaluation error.
    /// </summary>
    private static async Task<CompanyModuleRuntimeAccessDecision> ContinueWithFeatureStepAsync(
        this Task<CompanyModuleRuntimeAccessDecision> moduleTask,
        CompanyModuleActivationService activation,
        ModuleAccessRequest request,
        CancellationToken cancellationToken)
    {
        var moduleDecision = await moduleTask;
        if (!moduleDecision.Allowed || request.FeatureCode is null)
            return moduleDecision;

        // Null means the caller requested module-only access. A supplied but blank feature code is
        // a malformed requirement and must fail closed rather than silently downgrading to module-only.
        if (string.IsNullOrWhiteSpace(request.FeatureCode))
            return CompanyModuleRuntimeAccessDecision.Deny("feature_code_invalid");

        return await activation.EvaluateFeatureAccessAsync(
            request.CompanyId,
            request.FeatureCode,
            request.RequestedFeatureCount,
            request.IsWriteIntent,
            request.RequiredTenantId,
            cancellationToken);
    }
}
