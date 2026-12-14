using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Profiles;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faranou.Modules.Trade.Infrastructure.Profiles;

/// <summary>
/// EF Core implementation of <see cref="ITradeBusinessProfileStore" />. No global query filter exists
/// (D-013), so every query states the tenant and the company explicitly. The table is append-only and
/// the port exposes no mutator; the append-only guard refuses a save that would modify or delete a row.
/// </summary>
internal sealed partial class TradeBusinessProfileStore(TradeDbContext database, ILogger<TradeBusinessProfileStore> logger)
    : ITradeBusinessProfileStore
{
    private const string VersionIndex = "UX_TradeBusinessProfileVersions_Tenant_Company_Version";

    public async Task<TradeBusinessProfileSnapshot?> FindActiveAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        var row = await database.TradeBusinessProfileVersions.AsNoTracking()
            .Include(version => version.AllowedIncoterms)
            .Where(version => version.TenantId == tenantId && version.CompanyId == companyId)
            .OrderByDescending(version => version.ProfileVersion)
            .FirstOrDefaultAsync(cancellationToken);
        return row is null ? null : ToSnapshot(row);
    }

    public async Task<TradeBusinessProfileSnapshot?> FindVersionAsync(
        Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken)
    {
        var row = await database.TradeBusinessProfileVersions.AsNoTracking()
            .Include(version => version.AllowedIncoterms)
            .SingleOrDefaultAsync(
                version => version.TenantId == tenantId &&
                           version.CompanyId == companyId &&
                           version.ProfileVersion == profileVersion,
                cancellationToken);
        return row is null ? null : ToSnapshot(row);
    }

    public async Task<IReadOnlyList<TradeBusinessProfileVersionSummary>> ListVersionsAsync(
        Guid tenantId, Guid companyId, CancellationToken cancellationToken)
    {
        var rows = await database.TradeBusinessProfileVersions.AsNoTracking()
            .Where(version => version.TenantId == tenantId && version.CompanyId == companyId)
            .OrderBy(version => version.ProfileVersion)
            .Select(version => new TradeBusinessProfileVersionSummary(
                version.ProfileVersion,
                version.MaxItemsPerCase,
                version.MaxItemsPerProforma,
                version.MaxCurrentProformasPerCase,
                version.MaxCurrentOrderRegistrationsPerCase,
                version.AllowProformaSellerChange,
                version.CreatedByUserId,
                version.CreatedAtUtc))
            .ToListAsync(cancellationToken);
        return rows;
    }

    public Task<bool> VersionExistsAsync(
        Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken) =>
        database.TradeBusinessProfileVersions.AsNoTracking().AnyAsync(
            version => version.TenantId == tenantId &&
                       version.CompanyId == companyId &&
                       version.ProfileVersion == profileVersion,
            cancellationToken);

    public async Task<TradeBusinessProfileSaveOutcome> AddAsync(
        TradeBusinessProfile profile,
        CompanyIncotermPolicy allowedIncoterms,
        Guid createdByUserId,
        DateTime createdAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(allowedIncoterms);
        if (createdByUserId == Guid.Empty)
        {
            throw new ArgumentException("A non-empty user identifier is required.", nameof(createdByUserId));
        }

        if (createdAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Trade audit timestamps must be UTC.", nameof(createdAtUtc));
        }

        // The version rows are immutable once written; refuse anything that would touch an existing row.
        TradeAppendOnlyGuard.EnsureInsertOnly<TradeBusinessProfileVersionRow>(database, "business profile versions");
        TradeAppendOnlyGuard.EnsureInsertOnly<TradeBusinessProfileIncotermRow>(database, "business profile incoterms");

        var row = new TradeBusinessProfileVersionRow
        {
            Id = Guid.NewGuid(),
            TenantId = profile.TenantId,
            CompanyId = profile.CompanyId,
            ProfileVersion = profile.ProfileVersion,
            MaxItemsPerCase = profile.MaxItemsPerCase,
            MaxItemsPerProforma = profile.MaxItemsPerProforma,
            MaxCurrentProformasPerCase = profile.MaxCurrentProformasPerCase,
            MaxCurrentOrderRegistrationsPerCase = profile.MaxCurrentOrderRegistrationsPerCase,
            AllowProformaSellerChange = profile.AllowProformaSellerChange,
            CreatedByUserId = createdByUserId,
            CreatedAtUtc = createdAtUtc,
        };
        foreach (var code in allowedIncoterms.AllowedCodes)
        {
            row.AllowedIncoterms.Add(new TradeBusinessProfileIncotermRow
            {
                Id = Guid.NewGuid(),
                TenantId = profile.TenantId,
                CompanyId = profile.CompanyId,
                ProfileVersionId = row.Id,
                Code = code,
            });
        }

        database.TradeBusinessProfileVersions.Add(row);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return TradeBusinessProfileSaveOutcome.Saved;
        }
        catch (DbUpdateException exception) when (IsUnique(exception, VersionIndex))
        {
            // Two concurrent publishes of the same version number: the loser re-reads the winner.
            database.ChangeTracker.Clear();
            LogOutcome(logger, profile.CompanyId, profile.ProfileVersion, "trade_profile_version_duplicate");
            return TradeBusinessProfileSaveOutcome.DuplicateVersion;
        }
    }

    /// <summary>Maps a stored version back to its domain value; null on unreproducible data (fail closed).</summary>
    private static TradeBusinessProfileSnapshot? ToSnapshot(TradeBusinessProfileVersionRow row)
    {
        if (!TradeBusinessProfile.TryCreate(
                row.TenantId, row.CompanyId, row.ProfileVersion, row.MaxItemsPerCase, row.MaxItemsPerProforma,
                row.MaxCurrentProformasPerCase, row.AllowProformaSellerChange, row.MaxCurrentOrderRegistrationsPerCase,
                out var profile, out _))
        {
            return null;
        }

        if (!CompanyIncotermPolicy.TryCreate(
                row.AllowedIncoterms.Select(incoterm => incoterm.Code), out var policy, out _))
        {
            // A stored code that the current reference catalog no longer knows: refuse to serve the
            // version instead of guessing a list (fail closed; the caller treats it as unavailable).
            return null;
        }

        return new(profile!, policy!, row.CreatedByUserId, row.CreatedAtUtc);
    }

    private static bool IsUnique(DbUpdateException exception, string indexName) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 } sql &&
        sql.Message.Contains(indexName, StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trade business profile version write rejected for company {CompanyId}: version {ProfileVersion}, {Outcome}.")]
    private static partial void LogOutcome(ILogger logger, Guid companyId, int profileVersion, string outcome);
}
