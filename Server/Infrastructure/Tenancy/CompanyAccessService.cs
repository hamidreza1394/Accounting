using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Tenancy;

/// <summary>
/// A company that the current user may work in, together with the role the user has in
/// that company.
/// </summary>
public sealed record CompanyAccess(
        Guid CompanyId,
        string CompanyName,
        string? NationalId,
        Guid RoleId,
        string RoleCode,
        string RoleName,
        Guid? TenantId = null);

/// <summary>
/// The single server-side decision point for "may this user work in this company?".
/// </summary>
/// <remarks>
/// <para>
/// The company (tenant) of a request is never taken from client input alone. A company
/// identifier that arrives in a route or a body is only a <em>request</em>; it is accepted
/// only when the database contains an active membership of the signed-in user in an
/// active company with an active company role, and the user account itself is active.
/// </para>
/// <para>
/// The memberships are read from the database on every call instead of from cookie claims,
/// so a revoked membership or a deactivated account takes effect on the next request and
/// not only when the authentication cookie expires.
/// </para>
/// <para>
/// Unknown companies and companies of other tenants produce the same result (no access),
/// so a caller cannot probe which company identifiers exist.
/// </para>
/// </remarks>
public sealed class CompanyAccessService
{
        /// <summary>The claim that marks a company user (as opposed to the infrastructure account).</summary>
        public const string AccountKindClaimType = "AccountKind";

        /// <summary>The <see cref="AccountKindClaimType" /> value of a company user.</summary>
        public const string UserAccountKind = "User";

        public CompanyAccessService(Data.DatabaseContext databaseContext)
        {
                DatabaseContext = databaseContext;
        }

        private Data.DatabaseContext DatabaseContext { get; }

        /// <summary>
        /// Returns the identifier of the signed-in company user, or <c>null</c> when the
        /// principal is anonymous, is the infrastructure account, or was issued before the
        /// identifier claim existed (such a session has to sign in again to use the API).
        /// </summary>
        public static Guid? GetUserId(ClaimsPrincipal? principal)
        {
                if (principal?.Identity?.IsAuthenticated != true)
                {
                        return null;
                }

                if (!string.Equals(
                        principal.FindFirst(AccountKindClaimType)?.Value,
                        UserAccountKind,
                        StringComparison.Ordinal))
                {
                        return null;
                }

                var value = principal.FindFirst(ClaimTypes.NameIdentifier)?.Value;

                return Guid.TryParse(value, out var userId) && userId != Guid.Empty
                        ? userId
                        : null;
        }

        /// <summary>
        /// All companies the user may currently work in, ordered by name.
        /// </summary>
        public async Task<IReadOnlyList<CompanyAccess>> GetAccessibleCompaniesAsync(
                Guid userId,
                CancellationToken cancellationToken = default)
        {
                var userScope = await ResolveActiveUserTenantAsync(userId, cancellationToken);
                if (!userScope.IsEligible)
                {
                        return [];
                }

                return await ProjectToAccess(QueryActiveMemberships(userId, userScope.TenantId)
                                .OrderBy(membership => membership.Company.Name)
                                .ThenBy(membership => membership.CompanyId))
                        .ToListAsync(cancellationToken);
        }

        /// <summary>
        /// The access of the user to one company, or <c>null</c> when the user has no active
        /// membership in it (including when the company does not exist).
        /// </summary>
        public async Task<CompanyAccess?> FindAccessibleCompanyAsync(
                Guid userId,
                Guid companyId,
                CancellationToken cancellationToken = default)
        {
                if (companyId == Guid.Empty)
                {
                        return null;
                }

                var userScope = await ResolveActiveUserTenantAsync(userId, cancellationToken);
                if (!userScope.IsEligible)
                {
                        return null;
                }

                return await ProjectToAccess(QueryActiveMemberships(userId, userScope.TenantId)
                                .Where(membership => membership.CompanyId == companyId))
                        .FirstOrDefaultAsync(cancellationToken);
        }

        /// <summary>
        /// Whether the user may perform the operation <paramref name="permissionCode" /> in the
        /// company: an active membership (same rules as <see cref="FindAccessibleCompanyAsync" />)
        /// whose company role has the permission assigned (D-034).
        /// </summary>
        public async Task<bool> HasPermissionAsync(
                Guid userId,
                Guid companyId,
                string permissionCode,
                CancellationToken cancellationToken = default)
        {
                if (companyId == Guid.Empty)
                {
                        return false;
                }

                var granted = await GetCompaniesWithPermissionAsync(
                        userId,
                        [companyId],
                        permissionCode,
                        cancellationToken);

                return granted.Contains(companyId);
        }

        /// <summary>
        /// The subset of <paramref name="companyIds" /> in which the user holds the permission
        /// <paramref name="permissionCode" /> through an active membership. One query, so a
        /// group report can check every company of its scope at once.
        /// </summary>
        public async Task<IReadOnlySet<Guid>> GetCompaniesWithPermissionAsync(
                Guid userId,
                IReadOnlyCollection<Guid> companyIds,
                string permissionCode,
                CancellationToken cancellationToken = default)
        {
                ArgumentNullException.ThrowIfNull(companyIds);
                ArgumentException.ThrowIfNullOrWhiteSpace(permissionCode);

                var requested = companyIds.Where(id => id != Guid.Empty).Distinct().ToList();
                if (userId == Guid.Empty || requested.Count == 0)
                {
                        return new HashSet<Guid>();
                }

                var userScope = await ResolveActiveUserTenantAsync(userId, cancellationToken);
                if (!userScope.IsEligible)
                {
                        return new HashSet<Guid>();
                }

                var permissionIds = DatabaseContext.PermissionDefinitions
                        .AsNoTracking()
                        .Where(permission => permission.Code == permissionCode)
                        .Select(permission => permission.Id);

                var granted = await QueryActiveMemberships(userId, userScope.TenantId)
                        .Where(membership => requested.Contains(membership.CompanyId))
                        .Where(membership => DatabaseContext.CompanyRolePermissions
                                .Any(rolePermission =>
                                        rolePermission.RoleId == membership.RoleId &&
                                        permissionIds.Contains(rolePermission.PermissionId)))
                        .Select(membership => membership.CompanyId)
                        .Distinct()
                        .ToListAsync(cancellationToken);

                return granted.ToHashSet();
        }

        /// <summary>
        /// All permission codes granted through the user's active role in the company.
        /// </summary>
        public Task<IReadOnlyList<string>> GetGrantedPermissionCodesAsync(
                Guid userId,
                Guid companyId,
                CancellationToken cancellationToken = default)
        {
                return GetGrantedPermissionCodesCoreAsync(userId, companyId, null, cancellationToken);
        }

        /// <summary>
        /// The permission codes starting with <paramref name="codePrefix" /> that the user holds in the
        /// company through an active membership. The prefix is a server constant, never client input.
        /// </summary>
        public Task<IReadOnlyList<string>> GetGrantedPermissionCodesAsync(
                Guid userId,
                Guid companyId,
                string codePrefix,
                CancellationToken cancellationToken = default)
        {
                ArgumentException.ThrowIfNullOrWhiteSpace(codePrefix);
                return GetGrantedPermissionCodesCoreAsync(userId, companyId, codePrefix, cancellationToken);
        }

        private async Task<IReadOnlyList<string>> GetGrantedPermissionCodesCoreAsync(
                Guid userId,
                Guid companyId,
                string? codePrefix,
                CancellationToken cancellationToken)
        {
                if (userId == Guid.Empty || companyId == Guid.Empty)
                {
                        return [];
                }

                var userScope = await ResolveActiveUserTenantAsync(userId, cancellationToken);
                if (!userScope.IsEligible)
                {
                        return [];
                }

                var query = QueryActiveMemberships(userId, userScope.TenantId)
                        .Where(membership => membership.CompanyId == companyId)
                        .SelectMany(membership => DatabaseContext.CompanyRolePermissions
                                .Where(rolePermission => rolePermission.RoleId == membership.RoleId)
                                .Select(rolePermission => rolePermission.Permission.Code));

                if (codePrefix is not null)
                {
                        query = query.Where(code => code.StartsWith(codePrefix));
                }

                return await query
                        .Distinct()
                        .OrderBy(code => code)
                        .ToListAsync(cancellationToken);
        }

        /// <summary>
        /// Every permission the user holds in the company through an active membership, with the
        /// active role names that grant it (the per-permission source attribution of the effective
        /// permissions view). The predicates are exactly <see cref="QueryActiveMemberships" />, so
        /// the code set equals <see cref="GetGrantedPermissionCodesAsync" /> by construction.
        /// </summary>
        public async Task<IReadOnlyList<GrantedPermissionSources>> GetGrantedPermissionsWithSourcesAsync(
                Guid userId,
                Guid companyId,
                CancellationToken cancellationToken = default)
        {
                if (userId == Guid.Empty || companyId == Guid.Empty)
                {
                        return [];
                }

                var userScope = await ResolveActiveUserTenantAsync(userId, cancellationToken);
                if (!userScope.IsEligible)
                {
                        return [];
                }

                var grants = await QueryActiveMemberships(userId, userScope.TenantId)
                        .Where(membership => membership.CompanyId == companyId)
                        .SelectMany(membership => DatabaseContext.CompanyRolePermissions
                                .Where(rolePermission => rolePermission.RoleId == membership.RoleId)
                                .Select(rolePermission => new { rolePermission.Permission.Code, RoleName = membership.Role.Name }))
                        .ToListAsync(cancellationToken);

                return [.. grants
                        .GroupBy(grant => grant.Code, StringComparer.Ordinal)
                        .Select(group => new GrantedPermissionSources(
                                group.Key,
                                [.. group.Select(grant => grant.RoleName).Distinct(StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal)]))
                        .OrderBy(item => item.Code, StringComparer.Ordinal)];
        }

        private async Task<(bool IsEligible, Guid? TenantId)> ResolveActiveUserTenantAsync(
                Guid userId,
                CancellationToken cancellationToken)
        {
                if (userId == Guid.Empty)
                {
                        return (false, null);
                }

                var account = await DatabaseContext.Users
                        .AsNoTracking()
                        .Where(user => user.Id == userId && user.IsActive)
                        .Select(user => new { user.TenantId })
                        .SingleOrDefaultAsync(cancellationToken);

                if (account is null)
                {
                        return (false, null);
                }

                if (account.TenantId is { } tenantId)
                {
                        var tenantActive = await DatabaseContext.Tenants
                                .AsNoTracking()
                                .AnyAsync(tenant => tenant.Id == tenantId && tenant.IsActive, cancellationToken);
                        if (!tenantActive)
                        {
                                return (false, null);
                        }
                }

                return (true, account.TenantId);
        }

        private IQueryable<Domain.UserCompanyMembership> QueryActiveMemberships(
                Guid userId,
                Guid? verifiedUserTenantId)
        {
                var query = DatabaseContext.UserCompanyMemberships
                        .AsNoTracking()
                        .Where(membership => membership.UserId == userId)
                        .Where(membership => membership.IsActive)
                        .Where(membership => membership.Company.IsActive)
                        .Where(membership => membership.Role != null && membership.Role.IsActive)
                        // The composite foreign key (RoleId, CompanyId) already guarantees that the role
                        // belongs to the same company; the predicate keeps the rule explicit here too.
                        .Where(membership => membership.Role!.CompanyId == membership.CompanyId);

                return verifiedUserTenantId is { } tenantId
                        ? query
                                .Where(membership => membership.Company.TenantId == tenantId)
                                .Where(_ => DatabaseContext.Users.Any(
                                        user => user.Id == userId && user.IsActive && user.TenantId == tenantId))
                                .Where(_ => DatabaseContext.Tenants.Any(
                                        tenant => tenant.Id == tenantId && tenant.IsActive))
                        : query
                                .Where(membership => membership.Company.TenantId == null)
                                .Where(_ => DatabaseContext.Users.Any(
                                        user => user.Id == userId && user.IsActive && user.TenantId == null));
        }

        // The projection is the last operator of every query: filtering and ordering happen on
        // the entity, which EF Core always translates to SQL.
        private static IQueryable<CompanyAccess> ProjectToAccess(
                IQueryable<Domain.UserCompanyMembership> memberships)
        {
                // QueryActiveMemberships only keeps memberships with an active role, so the
                // navigation is never null here; a roleless membership (D-078) grants no
                // company access at all and never reaches this projection.
                return memberships
                        .Select(membership => new CompanyAccess(
                                membership.CompanyId,
                                membership.Company.Name,
                                membership.Company.NationalId,
                                membership.Role!.Id,
                                membership.Role.Code,
                                membership.Role.Name,
                                membership.Company.TenantId));
        }
}

/// <summary>One granted permission code and the active role names that grant it in one company.</summary>
public sealed record GrantedPermissionSources(string Code, IReadOnlyList<string> SourceRoleNames);
