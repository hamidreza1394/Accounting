using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Licensing;

/// <summary>
/// Switches on what an installation-wide (v1) license allows for the companies provisioned for this installation's
/// customer. It only adds what is missing, so it can run after every license import and after provisioning, in either
/// order. Existing activation rows are never touched: a module an administrator turned off stays off.
/// </summary>
internal static class LicensedModuleReconciler
{
    public const string AuditEventType = "ModuleActivationPurchased";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>Adds the missing rows to the context; the caller saves them in its own transaction.</summary>
    public static async Task ReconcileAsync(
        Data.DatabaseContext database,
        Infrastructure.Provisioning.CustomerProvisioningSettings? settings,
        LicensePayload license,
        Guid? actorUserId,
        DateTime now,
        ILogger logger,
        CancellationToken cancellationToken,
        bool soleCompanyOnly = false)
    {
        if (license.FormatVersion != LicensePayload.LegacyFormatVersion)
            return;

        // A shared installation hosts several customers under one license, so nothing there says which of them
        // bought a module: activation stays a per-company decision.
        if (settings is null || settings.AllowAnyCustomerReference || string.IsNullOrWhiteSpace(settings.CustomerReference))
        {
            logger.LogWarning(
                "Modules of license {LicenseId} were not activated automatically: no single customer is configured for this installation.",
                license.LicenseId);
            return;
        }

        // Only companies created by this customer's own signed setup packages. A company added by hand, or one of
        // another customer, is not covered.
        var claims = await database.ProvisioningRequestClaims.AsNoTracking()
            .Where(claim => claim.InstallationId == license.InstallationId &&
                claim.CustomerReference == settings.CustomerReference)
            .Select(claim => new { claim.CompanyId, claim.SubsystemsJson })
            .ToListAsync(cancellationToken);
        if (claims.Count == 0)
            return;

        var companyIds = claims.Select(claim => claim.CompanyId).Distinct().ToArray();
        // Right after provisioning a further company, its own package states what it gets.
        if (soleCompanyOnly && companyIds.Length > 1)
        {
            logger.LogInformation(
                "Several companies exist; if license {LicenseId} arrived during setup, import it again to complete activation.",
                license.LicenseId);
            return;
        }
        var roles = await database.CompanyRoles
            .Include(role => role.RolePermissions)
            .Where(role => companyIds.Contains(role.CompanyId) &&
                role.Code == "company-admin" && role.IsSystemRole && role.IsActive)
            .ToListAsync(cancellationToken);
        if (roles.Count == 0)
        {
            logger.LogWarning(
                "Modules of license {LicenseId} are waiting for a company administrator role; import the license again after setup.",
                license.LicenseId);
            return;
        }

        // What was bought after the first license is granted too, although the company's setup package predates it.
        var firstPayloadJson = await database.InstalledLicenses.AsNoTracking()
            .Where(item => item.InstallationId == license.InstallationId && item.LicenseId == license.LicenseId)
            .OrderBy(item => item.Sequence)
            .Select(item => item.PayloadJson)
            .FirstOrDefaultAsync(cancellationToken);
        var first = firstPayloadJson is null
            ? license
            : JsonSerializer.Deserialize<LicensePayload>(firstPayloadJson, JsonOptions) ?? license;
        var boughtLater = license.Limits.Subsystems.Except(first.Limits.Subsystems, StringComparer.Ordinal).ToArray();

        // A license replaced before it was ever imported here leaves no earlier row to compare with. What no
        // setup package of this customer ordered can then only have been bought after those packages.
        // Only for a single company: with several, nothing local says which of them the module was bought for.
        var singleCompany = companyIds.Length == 1;
        if (first.Sequence > 1 && singleCompany)
        {
            var orderedByAnyone = claims
                .SelectMany(claim => JsonSerializer.Deserialize<string[]>(claim.SubsystemsJson) ?? []);
            boughtLater = boughtLater
                .Union(license.Limits.Subsystems.Except(orderedByAnyone, StringComparer.Ordinal), StringComparer.Ordinal)
                .ToArray();
        }

        var definedCodes = await database.PermissionDefinitions.AsNoTracking()
            .Select(permission => permission.Code)
            .ToListAsync(cancellationToken);
        var existing = await database.CompanyModuleActivations.AsNoTracking()
            .Where(item => companyIds.Contains(item.CompanyId))
            .Select(item => new { item.CompanyId, item.SubsystemCode })
            .ToListAsync(cancellationToken);

        foreach (var role in roles)
        {
            var ordered = claims.Where(claim => claim.CompanyId == role.CompanyId)
                .SelectMany(claim => JsonSerializer.Deserialize<string[]>(claim.SubsystemsJson) ?? []);
            var target = license.Limits.Subsystems
                .Intersect(ordered.Concat(boughtLater), StringComparer.Ordinal)
                .Where(Domain.CompanyModuleSubsystems.IsAllowed)
                .ToArray();

            var activated = new List<string>();
            foreach (var code in target.Where(code =>
                         !existing.Any(item => item.CompanyId == role.CompanyId && item.SubsystemCode == code)))
            {
                database.CompanyModuleActivations.Add(new Domain.CompanyModuleActivation
                {
                    // A company set up without a registered tenant has a null TenantId; the module gate matches it as such.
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

            var codes = Infrastructure.Provisioning.CustomerProvisioningSubsystemCatalog
                .ResolveExistingPermissionCodes(target, definedCodes);
            var held = role.RolePermissions.Select(item => item.PermissionId).ToArray();
            var permissions = await database.PermissionDefinitions
                .Where(permission => codes.Contains(permission.Code) && !held.Contains(permission.Id))
                .ToListAsync(cancellationToken);
            foreach (var permission in permissions)
            {
                database.Add(new Domain.CompanyRolePermission
                {
                    RoleId = role.Id,
                    Role = role,
                    PermissionId = permission.Id,
                    Permission = permission
                });
            }

            if (activated.Count == 0 && permissions.Count == 0)
                continue;

            database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
            {
                UserId = actorUserId,
                TenantId = role.TenantId,
                CompanyId = role.CompanyId,
                EventType = AuditEventType,
                EntityType = nameof(Domain.CompanyModuleActivation),
                EntityId = role.CompanyId.ToString("D"),
                OccurredAtUtc = now,
                // A count, not the codes: DetailsJson is capped and a long list would fail the whole write.
                DetailsJson = JsonSerializer.Serialize(
                    new { license.LicenseId, license.Sequence, activated, grantedCount = permissions.Count }, JsonOptions)
            });
        }
    }
}
