using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Tenancy;

public sealed record TenantBackfillManifest(
    IReadOnlyList<TenantBackfillManifestEntry> Tenants,
    string? ApprovedBy = null,
    string? ExpectedSha256 = null);

public sealed record TenantBackfillManifestEntry(
    Guid TenantId,
    string Name,
    string CustomerReference,
    string? CanonicalHost,
    IReadOnlyList<Guid> CompanyIds);

public sealed record TenantBackfillReport(
    bool Succeeded,
    bool DryRun,
    string? ErrorCode,
    string? ErrorMessage,
    int TenantsCreated,
    int CompaniesBackfilled,
    int UsersBackfilled,
    int ChildRowsBackfilled);

/// <summary>
/// Explicit operator-driven Tenant backfill from a reviewed manifest (D-092).
/// Never runs automatically during schema migrations or normal web startup, never guesses
/// Tenant groupings from company names or <c>CustomerBoundaryId</c>, and aborts fail-closed
/// if any corporate group, ownership link, or user spans multiple Tenants.
/// </summary>
public sealed class TenantManifestBackfillService(
    Data.DatabaseContext database,
    TimeProvider timeProvider,
    Settings.ApplicationSettings? applicationSettings = null)
{
    private const string LockResource = "faranou:tenancy:manifest-backfill";
    private const int LockTimeoutMilliseconds = 15_000;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static TenantBackfillManifest ParseManifest(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        return JsonSerializer.Deserialize<TenantBackfillManifest>(json, JsonOptions)
            ?? throw new InvalidOperationException("Manifest JSON deserialized to null.");
    }

    public static string ComputeManifestSha256(TenantBackfillManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var canonicalEntries = (manifest.Tenants ?? [])
            .OrderBy(entry => entry.TenantId)
            .Select(entry => new
            {
                entry.TenantId,
                Name = entry.Name?.Trim(),
                CustomerReference = entry.CustomerReference?.Trim(),
                CanonicalHost = TrustedTenantResolver.NormalizeHost(entry.CanonicalHost),
                CompanyIds = (entry.CompanyIds ?? []).OrderBy(id => id).ToArray(),
            })
            .ToArray();
        var canonicalJson = JsonSerializer.Serialize(canonicalEntries);
        return System.Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson)));
    }

    public static bool IsValidSha256Hex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var trimmed = value.Trim();
        return trimmed.Length == 64 && trimmed.All(char.IsAsciiHexDigit);
    }

    private static bool FixedSha256Equals(string leftHex, string rightHex)
    {
        var leftBytes = Encoding.ASCII.GetBytes(leftHex.Trim().ToLowerInvariant());
        var rightBytes = Encoding.ASCII.GetBytes(rightHex.Trim().ToLowerInvariant());
        return CryptographicOperations.FixedTimeEquals(leftBytes, rightBytes);
    }

    public async Task<TenantBackfillReport> ExecuteAsync(
        TenantBackfillManifest manifest,
        bool apply,
        CancellationToken cancellationToken = default,
        string? rawFileSha256 = null)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (manifest.Tenants is null || manifest.Tenants.Count == 0)
        {
            return Fail(apply, "manifest_empty", "The manifest must declare at least one tenant entry.");
        }

        if (!string.IsNullOrWhiteSpace(rawFileSha256) && !IsValidSha256Hex(rawFileSha256))
        {
            return Fail(apply, "manifest_digest_invalid",
                "The raw manifest file SHA-256 digest must be a 64-character hexadecimal string.");
        }

        var canonicalSha256 = ComputeManifestSha256(manifest);
        var effectiveSha256 = !string.IsNullOrWhiteSpace(rawFileSha256)
            ? rawFileSha256.Trim().ToLowerInvariant()
            : canonicalSha256;

        if (apply && string.IsNullOrWhiteSpace(manifest.ExpectedSha256))
        {
            return Fail(apply, "manifest_digest_required",
                "Applying a tenant backfill manifest requires an explicit ExpectedSha256 digest (D-092).");
        }

        if (!string.IsNullOrWhiteSpace(manifest.ExpectedSha256))
        {
            if (!IsValidSha256Hex(manifest.ExpectedSha256))
            {
                return Fail(apply, "manifest_digest_invalid",
                    "ExpectedSha256 must be a 64-character hexadecimal SHA-256 digest.");
            }

            var expected = manifest.ExpectedSha256.Trim().ToLowerInvariant();
            if (!FixedSha256Equals(expected, effectiveSha256) &&
                !FixedSha256Equals(expected, canonicalSha256))
            {
                return Fail(apply, "manifest_digest_mismatch",
                    "The manifest SHA-256 digest does not match ExpectedSha256.");
            }
        }

        var approver = manifest.ApprovedBy?.Trim();
        if (!string.IsNullOrEmpty(approver) && (approver.Length > 200 || approver.Any(char.IsControl)))
        {
            return Fail(apply, "manifest_approver_invalid",
                "ApprovedBy exceeds the maximum length or contains control characters.");
        }

        if (apply && string.IsNullOrWhiteSpace(approver))
        {
            return Fail(apply, "manifest_approver_required",
                "Applying a tenant backfill manifest requires an explicit ApprovedBy identity (D-092).");
        }

        var seenTenantIds = new HashSet<Guid>();
        var seenCustomerRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var companyToTenant = new Dictionary<Guid, Guid>();

        foreach (var entry in manifest.Tenants)
        {
            if (entry.TenantId == Guid.Empty)
                return Fail(apply, "manifest_invalid_tenant_id", "Every tenant entry must specify a non-empty TenantId.");
            if (!seenTenantIds.Add(entry.TenantId))
                return Fail(apply, "manifest_duplicate_tenant_id", $"Duplicate TenantId '{entry.TenantId}' in manifest.");
            if (string.IsNullOrWhiteSpace(entry.Name) || entry.Name.Trim().Length > 200)
                return Fail(apply, "manifest_invalid_tenant_name", $"Tenant '{entry.TenantId}' has an invalid Name.");
            if (string.IsNullOrWhiteSpace(entry.CustomerReference) || entry.CustomerReference.Trim().Length > 128)
                return Fail(apply, "manifest_invalid_customer_reference", $"Tenant '{entry.TenantId}' has an invalid CustomerReference.");
            if (!seenCustomerRefs.Add(entry.CustomerReference.Trim()))
                return Fail(apply, "manifest_duplicate_customer_reference", $"Duplicate CustomerReference '{entry.CustomerReference}'.");

            if (!string.IsNullOrWhiteSpace(entry.CanonicalHost))
            {
                var normalizedHost = TrustedTenantResolver.NormalizeHost(entry.CanonicalHost);
                if (normalizedHost is null)
                    return Fail(apply, "manifest_invalid_canonical_host", $"Tenant '{entry.TenantId}' has an invalid CanonicalHost.");
                if (!seenHosts.Add(normalizedHost))
                    return Fail(apply, "manifest_duplicate_canonical_host", $"Duplicate CanonicalHost '{normalizedHost}'.");
            }

            if (entry.CompanyIds is null || entry.CompanyIds.Count == 0)
                return Fail(apply, "manifest_empty_company_list", $"Tenant '{entry.TenantId}' must list at least one CompanyId.");

            foreach (var companyId in entry.CompanyIds)
            {
                if (companyId == Guid.Empty)
                    return Fail(apply, "manifest_invalid_company_id", $"Tenant '{entry.TenantId}' contains Guid.Empty.");
                if (!companyToTenant.TryAdd(companyId, entry.TenantId))
                    return Fail(apply, "manifest_company_assigned_twice", $"Company '{companyId}' is listed under more than one tenant.");
            }
        }

        if (!database.Database.IsRelational())
        {
            return await ExecuteCoreAsync(manifest, companyToTenant, apply, approver, effectiveSha256, cancellationToken);
        }

        await using var transaction = await database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);

        if (database.Database.IsSqlServer() && !await TryAcquireTransactionLockAsync(cancellationToken))
        {
            return Fail(apply, "backfill_lock_busy", "Another tenant backfill operation holds the database lock.");
        }

        var report = await ExecuteCoreAsync(manifest, companyToTenant, apply, approver, effectiveSha256, cancellationToken);
        if (report.Succeeded && apply)
        {
            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            await transaction.RollbackAsync(cancellationToken);
            database.ChangeTracker.Clear();
        }

        return report;
    }

    private async Task<TenantBackfillReport> ExecuteCoreAsync(
        TenantBackfillManifest manifest,
        Dictionary<Guid, Guid> companyToTenant,
        bool apply,
        string? approvedBy,
        string manifestSha256,
        CancellationToken cancellationToken)
    {
        Guid? verifiedApproverUserId = null;
        string? verifiedApproverKind = null;
        string? verifiedApproverIdentity = null;
        if (apply)
        {
            var approverResolution = await ResolveVerifiedApproverAsync(approvedBy!, cancellationToken);
            if (!approverResolution.Verified)
            {
                return Fail(apply, approverResolution.ErrorCode!, approverResolution.ErrorMessage!);
            }

            verifiedApproverUserId = approverResolution.UserId;
            verifiedApproverKind = approverResolution.ApproverKind;
            verifiedApproverIdentity = approverResolution.NormalizedIdentity;
        }

        var companies = await database.Companies.ToListAsync(cancellationToken);
        var companiesById = companies.ToDictionary(c => c.Id);

        foreach (var mappedCompanyId in companyToTenant.Keys)
        {
            if (!companiesById.ContainsKey(mappedCompanyId))
            {
                return Fail(apply, "manifest_unknown_company", $"Manifest references unknown CompanyId '{mappedCompanyId}'.");
            }
        }

        foreach (var company in companies)
        {
            if (!companyToTenant.TryGetValue(company.Id, out var manifestTenantId))
            {
                if (company.TenantId is null)
                {
                    return Fail(apply, "manifest_unmapped_company", $"Company '{company.Id}' has null TenantId and is missing from the manifest.");
                }

                companyToTenant[company.Id] = company.TenantId.Value;
                continue;
            }

            if (company.TenantId is { } existingTenantId && existingTenantId != manifestTenantId)
            {
                return Fail(apply, "company_tenant_mismatch", $"Company '{company.Id}' already belongs to Tenant '{existingTenantId}', not '{manifestTenantId}'.");
            }
        }

        // Corporate ownership links must never cross a Tenant boundary.
        var ownerships = await database.OwnershipRelationships.AsNoTracking()
            .Select(item => new { item.ParentCompanyId, item.SubsidiaryCompanyId })
            .ToListAsync(cancellationToken);
        foreach (var edge in ownerships)
        {
            if (companyToTenant[edge.ParentCompanyId] != companyToTenant[edge.SubsidiaryCompanyId])
            {
                return Fail(apply, "cross_tenant_company_ownership",
                    $"CompanyOwnership between '{edge.ParentCompanyId}' and '{edge.SubsidiaryCompanyId}' crosses tenants.");
            }
        }

        // Corporate groups must never cross a Tenant boundary.
        var groupLinks = await database.CorporateGroups.AsNoTracking()
            .Select(group => new
            {
                group.Id,
                group.OwnerCompanyId,
                MemberCompanyIds = group.Members.Select(member => member.CompanyId).ToList(),
            })
            .ToListAsync(cancellationToken);
        foreach (var group in groupLinks)
        {
            var ownerTenant = companyToTenant[group.OwnerCompanyId];
            if (group.MemberCompanyIds.Any(memberId => companyToTenant[memberId] != ownerTenant))
            {
                return Fail(apply, "cross_tenant_corporate_group",
                    $"CorporateGroup '{group.Id}' spans companies assigned to different tenants.");
            }
        }

        // Users must belong to at most one Tenant across memberships, requests, and DefaultCompanyId (D-118).
        var users = await database.Users.ToListAsync(cancellationToken);
        var memberships = await database.UserCompanyMemberships.ToListAsync(cancellationToken);
        var requests = await database.CompanyMembershipRequests.ToListAsync(cancellationToken);

        var userTenants = new Dictionary<Guid, HashSet<Guid>>();
        void RecordUserTenant(Guid userId, Guid tenantId)
        {
            if (!userTenants.TryGetValue(userId, out var set))
            {
                set = [];
                userTenants[userId] = set;
            }
            set.Add(tenantId);
        }

        foreach (var user in users)
        {
            if (user.TenantId is { } existingUserTenant)
                RecordUserTenant(user.Id, existingUserTenant);
            if (user.DefaultCompanyId is { } defaultCompanyId && companyToTenant.TryGetValue(defaultCompanyId, out var defaultTenant))
                RecordUserTenant(user.Id, defaultTenant);
        }

        foreach (var membership in memberships)
        {
            RecordUserTenant(membership.UserId, companyToTenant[membership.CompanyId]);
        }

        foreach (var request in requests)
        {
            RecordUserTenant(request.UserId, companyToTenant[request.DestinationCompanyId]);
        }

        foreach (var (userId, tenantsForUser) in userTenants)
        {
            if (tenantsForUser.Count > 1)
            {
                return Fail(apply, "cross_tenant_user_detected",
                    $"User '{userId}' spans multiple tenants ({string.Join(", ", tenantsForUser)}); resolve before backfill.");
            }
        }

        // Verify per-tenant username uniqueness before applying.
        var usernamesByTenant = new Dictionary<(Guid TenantId, string NormalizedUsername), Guid>();
        foreach (var user in users)
        {
            var targetTenant = user.TenantId
                ?? (userTenants.TryGetValue(user.Id, out var set) && set.Count == 1 ? set.First() : (Guid?)null);
            if (targetTenant is { } tid && !string.IsNullOrWhiteSpace(user.Username))
            {
                var key = (tid, user.Username.Trim().ToLowerInvariant());
                if (!usernamesByTenant.TryAdd(key, user.Id))
                {
                    return Fail(apply, "duplicate_tenant_username",
                        $"Tenant '{tid}' has duplicate username '{user.Username}'.");
                }
            }
        }

        var existingTenants = await database.Tenants.ToDictionaryAsync(t => t.Id, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var tenantsCreated = 0;

        foreach (var entry in manifest.Tenants)
        {
            var normalizedRef = entry.CustomerReference.Trim();
            var normalizedHost = TrustedTenantResolver.NormalizeHost(entry.CanonicalHost);

            if (existingTenants.TryGetValue(entry.TenantId, out var existingTenant))
            {
                if (!existingTenant.IsActive)
                {
                    return Fail(apply, "existing_tenant_inactive",
                        $"Existing Tenant '{entry.TenantId}' is inactive and cannot receive backfilled ownership.");
                }

                if (!string.Equals(existingTenant.CustomerReference, normalizedRef, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(apply, "existing_tenant_reference_mismatch",
                        $"Existing Tenant '{entry.TenantId}' has CustomerReference '{existingTenant.CustomerReference}', expected '{normalizedRef}'.");
                }

                var existingNormalizedHost = TrustedTenantResolver.NormalizeHost(existingTenant.CanonicalHost);
                if (!string.Equals(existingNormalizedHost, normalizedHost, StringComparison.OrdinalIgnoreCase))
                {
                    return Fail(apply, "existing_tenant_canonical_host_mismatch",
                        $"Existing Tenant '{entry.TenantId}' has CanonicalHost '{existingTenant.CanonicalHost}', expected '{normalizedHost}'.");
                }
            }
            else
            {
                var conflictingRef = existingTenants.Values.FirstOrDefault(t =>
                    string.Equals(t.CustomerReference, normalizedRef, StringComparison.OrdinalIgnoreCase));
                if (conflictingRef is not null)
                {
                    return Fail(apply, "existing_customer_reference_conflict",
                        $"CustomerReference '{normalizedRef}' already belongs to Tenant '{conflictingRef.Id}'.");
                }

                if (normalizedHost is not null)
                {
                    var conflictingHost = existingTenants.Values.FirstOrDefault(t =>
                        string.Equals(
                            TrustedTenantResolver.NormalizeHost(t.CanonicalHost),
                            normalizedHost,
                            StringComparison.OrdinalIgnoreCase));
                    if (conflictingHost is not null)
                    {
                        return Fail(apply, "existing_canonical_host_conflict",
                            $"CanonicalHost '{normalizedHost}' already belongs to Tenant '{conflictingHost.Id}'.");
                    }
                }

                tenantsCreated++;
                if (apply)
                {
                    database.Tenants.Add(new Domain.Tenant(entry.TenantId)
                    {
                        Name = entry.Name.Trim(),
                        CustomerReference = normalizedRef,
                        CanonicalHost = normalizedHost,
                        IsActive = true,
                        CreatedAtUtc = now,
                    });
                }
            }
        }

        bool IsTargetTenantActive(Guid targetTenantId) =>
            !existingTenants.TryGetValue(targetTenantId, out var existing) || existing.IsActive;

        var companiesBackfilled = 0;
        foreach (var company in companies)
        {
            var targetTenant = companyToTenant[company.Id];
            if (company.TenantId != targetTenant)
            {
                if (!IsTargetTenantActive(targetTenant))
                {
                    return Fail(apply, "existing_tenant_inactive",
                        $"Existing Tenant '{targetTenant}' is inactive and cannot receive backfilled ownership.");
                }

                companiesBackfilled++;
                if (apply)
                    company.TenantId = targetTenant;
            }
        }

        var usersBackfilled = 0;
        foreach (var user in users)
        {
            if (user.TenantId is null &&
                userTenants.TryGetValue(user.Id, out var set) &&
                set.Count == 1)
            {
                var inferredTenantId = set.First();
                if (!IsTargetTenantActive(inferredTenantId))
                {
                    return Fail(apply, "existing_tenant_inactive",
                        $"Existing Tenant '{inferredTenantId}' is inactive and cannot receive backfilled ownership.");
                }

                usersBackfilled++;
                if (apply)
                    user.TenantId = inferredTenantId;
            }
        }

        var childRowsBackfilled = 0;
        string? EnsureTargetActiveForBackfill(Guid targetTenantId) =>
            IsTargetTenantActive(targetTenantId)
                ? null
                : $"Existing Tenant '{targetTenantId}' is inactive and cannot receive backfilled ownership.";

        foreach (var membership in memberships)
        {
            var tid = companyToTenant[membership.CompanyId];
            if (membership.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"UserCompanyMembership '{membership.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (membership.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    membership.TenantId = tid;
            }
        }

        foreach (var request in requests)
        {
            var tid = companyToTenant[request.DestinationCompanyId];
            if (request.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyMembershipRequest '{request.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (request.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    request.TenantId = tid;
            }
        }

        var periods = await database.FiscalPeriods.ToListAsync(cancellationToken);
        foreach (var period in periods)
        {
            var tid = companyToTenant[period.CompanyId];
            if (period.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"FiscalPeriod '{period.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (period.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    period.TenantId = tid;
            }
        }

        var roles = await database.CompanyRoles.ToListAsync(cancellationToken);
        foreach (var role in roles)
        {
            var tid = companyToTenant[role.CompanyId];
            if (role.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyRole '{role.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (role.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    role.TenantId = tid;
            }
        }

        var moduleActivations = await database.CompanyModuleActivations.ToListAsync(cancellationToken);
        foreach (var activation in moduleActivations)
        {
            var tid = companyToTenant[activation.CompanyId];
            if (activation.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyModuleActivation '{activation.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (activation.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                {
                    return Fail(apply, "existing_tenant_inactive", inactiveError);
                }

                childRowsBackfilled++;
                if (apply)
                {
                    activation.TenantId = tid;
                }
            }
        }

        var companyAudits = await database.SecurityAuditEvents
            .Where(item => item.CompanyId != null)
            .ToListAsync(cancellationToken);
        foreach (var audit in companyAudits)
        {
            var cid = audit.CompanyId!.Value;
            if (!companyToTenant.TryGetValue(cid, out var tid))
            {
                return Fail(apply, "audit_row_unknown_company",
                    $"SecurityAuditEvent '{audit.Id}' references unknown CompanyId '{cid}'.");
            }

            if (audit.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "audit_row_tenant_mismatch",
                    $"SecurityAuditEvent '{audit.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (audit.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    audit.TenantId = tid;
            }
        }

        var units = await database.CompanyOrganizationalUnits.ToListAsync(cancellationToken);
        foreach (var unit in units)
        {
            var tid = companyToTenant[unit.CompanyId];
            if (unit.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyOrganizationalUnit '{unit.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (unit.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    unit.TenantId = tid;
            }
        }

        var positions = await database.CompanyPositions.ToListAsync(cancellationToken);
        foreach (var position in positions)
        {
            var tid = companyToTenant[position.CompanyId];
            if (position.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyPosition '{position.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (position.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    position.TenantId = tid;
            }
        }

        var employees = await database.CompanyEmployees.ToListAsync(cancellationToken);
        foreach (var employee in employees)
        {
            var tid = companyToTenant[employee.CompanyId];
            if (employee.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyEmployee '{employee.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (employee.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    employee.TenantId = tid;
            }
        }

        var assignments = await database.CompanyEmployeeAssignments.ToListAsync(cancellationToken);
        foreach (var assignment in assignments)
        {
            var tid = companyToTenant[assignment.CompanyId];
            if (assignment.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyEmployeeAssignment '{assignment.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (assignment.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                    assignment.TenantId = tid;
            }
        }

        // Only the columns needed here, never whole rows: this runs on a database that is not fully upgraded yet, and the
        // photo bytes are not needed.
        var photos = await database.CompanyEmployeePhotos.AsNoTracking()
            .Select(x => new { x.Id, x.CompanyId, x.TenantId })
            .ToListAsync(cancellationToken);
        foreach (var photo in photos)
        {
            var tid = companyToTenant[photo.CompanyId];
            if (photo.TenantId is { } existingTid && existingTid != tid)
            {
                return Fail(apply, "child_row_tenant_mismatch",
                    $"CompanyEmployeePhoto '{photo.Id}' already belongs to Tenant '{existingTid}', expected '{tid}'.");
            }

            if (photo.TenantId is null)
            {
                if (EnsureTargetActiveForBackfill(tid) is { } inactiveError)
                    return Fail(apply, "existing_tenant_inactive", inactiveError);

                childRowsBackfilled++;
                if (apply)
                {
                    // A stand-in with the stored key, so that only TenantId is written.
                    var row = new Domain.CompanyEmployeePhoto { CompanyId = photo.CompanyId };
                    var entry = database.Entry(row);
                    entry.Property(x => x.Id).CurrentValue = photo.Id;
                    entry.State = EntityState.Unchanged;
                    row.TenantId = tid;
                }
            }
        }

        if (apply)
        {
            database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
            {
                UserId = verifiedApproverUserId,
                EventType = "TenantManifestBackfillApplied",
                EntityType = "Tenant",
                EntityId = manifestSha256,
                OccurredAtUtc = now,
                DetailsJson = JsonSerializer.Serialize(new
                {
                    approvedBy = verifiedApproverIdentity,
                    approverKind = verifiedApproverKind,
                    approverUserId = verifiedApproverUserId,
                    manifestSha256,
                    tenantsCreated,
                    companiesBackfilled,
                    usersBackfilled,
                    childRowsBackfilled,
                }),
            });

            using var auditBackfillScope = database.BeginAuditTenantBackfillScope();
            await database.SaveChangesAsync(cancellationToken);
        }

        return new TenantBackfillReport(
            Succeeded: true,
            DryRun: !apply,
            ErrorCode: null,
            ErrorMessage: null,
            TenantsCreated: tenantsCreated,
            CompaniesBackfilled: companiesBackfilled,
            UsersBackfilled: usersBackfilled,
            ChildRowsBackfilled: childRowsBackfilled);
    }

    private async Task<(
        bool Verified,
        Guid? UserId,
        string? ApproverKind,
        string? NormalizedIdentity,
        string? ErrorCode,
        string? ErrorMessage)> ResolveVerifiedApproverAsync(
        string approver,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(applicationSettings?.MasterUsername) &&
            !string.IsNullOrWhiteSpace(applicationSettings.MasterPassword) &&
            string.Equals(approver, applicationSettings.MasterUsername.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return (true, null, "InfrastructureMaster", applicationSettings.MasterUsername.Trim(), null, null);
        }

        var normalizedApprover = approver.ToLowerInvariant();
        var isGuid = Guid.TryParse(approver, out var approverGuid) && approverGuid != Guid.Empty;

        var adminQuery = database.Users
            .AsNoTracking()
            .Where(user => user.IsActive)
            .Where(user => user.RoleId != null &&
                database.Roles.Any(role =>
                    role.Id == user.RoleId &&
                    role.IsActive &&
                    role.Name == Constants.Role.Admin))
            .Where(user => !database.ProvisioningRequestClaims.Any(
                claim => claim.AdminUserId == user.Id && claim.MustChangePassword));

        adminQuery = isGuid
            ? adminQuery.Where(user => user.Id == approverGuid)
            : adminQuery.Where(user =>
                (user.Username != null && user.Username.ToLower() == normalizedApprover) ||
                user.EmailAddress.ToLower() == normalizedApprover);

        var candidates = await adminQuery
            .Select(user => new { user.Id, user.Username, user.EmailAddress })
            .Take(2)
            .ToListAsync(cancellationToken);

        if (candidates.Count > 1)
        {
            return (
                false,
                null,
                null,
                null,
                "manifest_approver_ambiguous",
                "ApprovedBy matched more than one active Installation Administrator account; specify the administrator UserId GUID.");
        }

        if (candidates.Count == 1)
        {
            var matched = candidates[0];
            var identity = !string.IsNullOrWhiteSpace(matched.Username)
                ? matched.Username
                : matched.EmailAddress;
            return (true, matched.Id, "InstallationAdministrator", identity, null, null);
        }

        return (
            false,
            null,
            null,
            null,
            "manifest_approver_unverified",
            "ApprovedBy must match an active Installation Administrator user or the configured Infrastructure Master account.");
    }

    private async Task<bool> TryAcquireTransactionLockAsync(CancellationToken cancellationToken)
    {
        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
        await database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", LockResource),
                new SqlParameter("@timeout", LockTimeoutMilliseconds),
            },
            cancellationToken);

        return result.Value is int code && code >= 0;
    }

    private static TenantBackfillReport Fail(bool apply, string code, string message) =>
        new(false, !apply, code, message, 0, 0, 0, 0);
}

/// <summary>
/// CLI entry point for <c>Server.dll --backfill-tenants --manifest &lt;path&gt; [--apply]</c>.
/// Runs in dry-run mode unless <c>--apply</c> is passed explicitly.
/// </summary>
public static class TenantBackfillCommand
{
    public const string Argument = "--backfill-tenants";

    public static bool IsCommand(string[] args) =>
        args.Any(arg => string.Equals(arg, Argument, StringComparison.OrdinalIgnoreCase));

    public static async Task<int> RunAsync(
        string[] args,
        TenantManifestBackfillService service,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        var apply = args.Any(arg => string.Equals(arg, "--apply", StringComparison.OrdinalIgnoreCase));
        string? manifestPath = null;
        string? cliApprovedBy = null;
        string? cliExpectedSha256 = null;
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--manifest", StringComparison.OrdinalIgnoreCase))
            {
                manifestPath = args[i + 1];
            }
            else if (string.Equals(args[i], "--approved-by", StringComparison.OrdinalIgnoreCase))
            {
                cliApprovedBy = args[i + 1];
            }
            else if (string.Equals(args[i], "--expected-sha256", StringComparison.OrdinalIgnoreCase))
            {
                cliExpectedSha256 = args[i + 1];
            }
        }

        if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
        {
            await error.WriteLineAsync("[backfill-tenants] FAILED: specify an existing file with --manifest <path>.");
            return 2;
        }

        if (apply && string.IsNullOrWhiteSpace(cliExpectedSha256))
        {
            await error.WriteLineAsync(
                "[backfill-tenants] FAILED (manifest_digest_required): --apply requires --expected-sha256 <64-hex> on the command line.");
            return 1;
        }

        TenantBackfillManifest manifest;
        string rawFileSha256;
        try
        {
            var rawBytes = await File.ReadAllBytesAsync(manifestPath, cancellationToken);
            rawFileSha256 = System.Convert.ToHexStringLower(SHA256.HashData(rawBytes));
            var json = Encoding.UTF8.GetString(rawBytes);
            manifest = TenantManifestBackfillService.ParseManifest(json);
            if (!string.IsNullOrWhiteSpace(cliApprovedBy))
            {
                if (!string.IsNullOrWhiteSpace(manifest.ApprovedBy) &&
                    !string.Equals(manifest.ApprovedBy.Trim(), cliApprovedBy.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    await error.WriteLineAsync(
                        "[backfill-tenants] FAILED (manifest_approver_conflict): --approved-by disagrees with ApprovedBy in the manifest file.");
                    return 1;
                }

                manifest = manifest with { ApprovedBy = cliApprovedBy };
            }
            if (!string.IsNullOrWhiteSpace(cliExpectedSha256))
            {
                if (!string.IsNullOrWhiteSpace(manifest.ExpectedSha256) &&
                    !string.Equals(manifest.ExpectedSha256.Trim(), cliExpectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    await error.WriteLineAsync(
                        "[backfill-tenants] FAILED (manifest_digest_mismatch): --expected-sha256 disagrees with ExpectedSha256 in the manifest file.");
                    return 1;
                }

                manifest = manifest with { ExpectedSha256 = cliExpectedSha256 };
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await error.WriteLineAsync($"[backfill-tenants] FAILED: invalid manifest JSON ({ex.GetType().Name}).");
            return 2;
        }

        var report = await service.ExecuteAsync(manifest, apply, cancellationToken, rawFileSha256);
        if (!report.Succeeded)
        {
            await error.WriteLineAsync(
                $"[backfill-tenants] FAILED ({report.ErrorCode}): {report.ErrorMessage}");
            return 1;
        }

        await output.WriteLineAsync(
            $"[backfill-tenants] {(report.DryRun ? "DRY-RUN" : "APPLIED")}: " +
            $"tenantsCreated={report.TenantsCreated}, companiesBackfilled={report.CompaniesBackfilled}, " +
            $"usersBackfilled={report.UsersBackfilled}, childRowsBackfilled={report.ChildRowsBackfilled}.");
        return 0;
    }
}
