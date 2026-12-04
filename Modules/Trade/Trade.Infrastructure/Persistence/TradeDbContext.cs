using Faranou.Modules.Trade.Domain.Parties;
using Faranou.Modules.Trade.Domain.Products;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Modules.Trade.Infrastructure.Persistence;

/// <summary>Trade-owned EF persistence boundary in the shared physical database.</summary>
/// <remarks>
/// Fiscal periods are owned by the Core accounting context; Trade stores only their identifiers
/// on its own records. No global query filter is used (D-013). Application queries must include
/// an explicit, server-validated TenantId predicate and enforce authorization before data access.
/// The S3 entities (<c>TradeBusinessProfileVersions</c>, <c>ImportCases</c> and their children)
/// carry independent TenantId and CompanyId columns written only from the server-validated company
/// context (D-087); they take no foreign key to Core (D-090).
/// </remarks>
public sealed class TradeDbContext(DbContextOptions<TradeDbContext> options) : DbContext(options)
{
    public DbSet<Party> Parties => Set<Party>();

    public DbSet<PartyRoleAssignment> PartyRoleAssignments => Set<PartyRoleAssignment>();

    public DbSet<PartyBankAccount> PartyBankAccounts => Set<PartyBankAccount>();

    public DbSet<Product> Products => Set<Product>();

    public DbSet<ProductIdentifier> ProductIdentifiers => Set<ProductIdentifier>();

    public DbSet<TradeBusinessProfileVersionRow> TradeBusinessProfileVersions => Set<TradeBusinessProfileVersionRow>();

    public DbSet<TradeBusinessProfileIncotermRow> TradeBusinessProfileIncoterms => Set<TradeBusinessProfileIncotermRow>();

    public DbSet<ImportCaseRow> ImportCases => Set<ImportCaseRow>();

    public DbSet<ImportCaseItemRow> ImportCaseItems => Set<ImportCaseItemRow>();

    public DbSet<ImportCaseItemChangeRow> ImportCaseItemChanges => Set<ImportCaseItemChangeRow>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.HasDefaultSchema("trade");
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TradeDbContext).Assembly);

        // Same convention as the Core context (DatabaseContext.OnModelCreating): SQL Server datetime2
        // does not persist DateTimeKind, so UTC-suffixed DateTime properties are materialized as UTC.
        // Every Trade audit timestamp is UTC by domain contract; the context has no legacy local-time
        // column, so nothing is left unmarked.
        foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entityType => entityType.GetProperties()))
        {
            if (!property.Name.EndsWith("Utc", StringComparison.Ordinal))
            {
                continue;
            }

            if (property.ClrType == typeof(DateTime))
            {
                property.SetValueConverter(new TradeDateTimeConventions.UtcDateTimeConverter());
            }
            else if (property.ClrType == typeof(DateTime?))
            {
                property.SetValueConverter(new TradeDateTimeConventions.NullableUtcDateTimeConverter());
            }
        }
    }
}
