using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Model-level shape of the S3-1/S3-2 persistence (D-087, D-090, D-120): two independent ownership
/// columns from the start, ownership-bearing composite keys for the children, unique indexes for the
/// business rules, check constraints that mirror the Accepted domain rules, and no foreign key to Core.
/// Runs without a database; the SQL Server behavior is proven by the integration tests.
/// </summary>
public sealed class TradeS3PersistenceModelTests
{
    private const string FakeConnection =
        "Server=localhost;Database=Trade_S3Model;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True";

    private static TradeDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<TradeDbContext>();
        TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, FakeConnection);
        return new TradeDbContext(options.Options);
    }

    [Fact]
    public void S3Entities_AreMappedToTheirTradeTables_WithIndependentOwnershipColumns()
    {
        using var context = CreateContext();

        AssertTable(context.Model, typeof(TradeBusinessProfileVersionRow), "TradeBusinessProfileVersions");
        AssertTable(context.Model, typeof(TradeBusinessProfileIncotermRow), "TradeBusinessProfileIncoterms");
        AssertTable(context.Model, typeof(ImportCaseRow), "ImportCases");
        AssertTable(context.Model, typeof(ImportCaseItemRow), "ImportCaseItems");
        AssertTable(context.Model, typeof(ImportCaseItemChangeRow), "ImportCaseItemChanges");
    }

    [Fact]
    public void AggregateRoots_CarryRowVersionConcurrencyTokens_AndTheCaseNumberIsUniquePerCompany()
    {
        using var context = CreateContext();

        foreach (var rootType in new[] { typeof(TradeBusinessProfileVersionRow), typeof(ImportCaseRow) })
        {
            var entity = context.Model.FindEntityType(rootType)!;
            var rowVersion = entity.FindProperty(nameof(TradeEntity.RowVersion))!;
            Assert.True(rowVersion.IsConcurrencyToken);
            Assert.Equal(ValueGenerated.OnAddOrUpdate, rowVersion.ValueGenerated);
        }

        var caseEntity = context.Model.FindEntityType(typeof(ImportCaseRow))!;
        var numberIndex = Assert.Single(caseEntity.GetIndexes(), index => index.IsUnique);
        Assert.Equal("UX_ImportCases_Tenant_Company_Number", numberIndex.GetDatabaseName());
        Assert.Equal(
            new[] { "TenantId", "CompanyId", nameof(ImportCaseRow.CaseNumberNormalized) },
            numberIndex.Properties.Select(property => property.Name));
        Assert.Null(numberIndex.GetFilter());
    }

    [Fact]
    public void Children_ConnectThroughOwnershipBearingCompositeForeignKeys_WithRestrictDelete()
    {
        using var context = CreateContext();
        var caseEntity = context.Model.FindEntityType(typeof(ImportCaseRow))!;

        var itemEntity = context.Model.FindEntityType(typeof(ImportCaseItemRow))!;
        var itemFk = Assert.Single(itemEntity.GetForeignKeys());
        Assert.Same(caseEntity, itemFk.PrincipalEntityType);
        Assert.Equal(
            new[] { "TenantId", "CompanyId", nameof(ImportCaseItemRow.CaseId) },
            itemFk.Properties.Select(property => property.Name));
        Assert.Equal(
            new[] { "TenantId", "CompanyId", nameof(TradeEntity.Id) },
            itemFk.PrincipalKey.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.Restrict, itemFk.DeleteBehavior);

        var changeEntity = context.Model.FindEntityType(typeof(ImportCaseItemChangeRow))!;
        var changeFk = Assert.Single(changeEntity.GetForeignKeys());
        Assert.Same(caseEntity, changeFk.PrincipalEntityType);
        Assert.Equal(
            new[] { "TenantId", "CompanyId", nameof(ImportCaseItemChangeRow.CaseId) },
            changeFk.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.Restrict, changeFk.DeleteBehavior);

        var versionEntity = context.Model.FindEntityType(typeof(TradeBusinessProfileVersionRow))!;
        var incotermEntity = context.Model.FindEntityType(typeof(TradeBusinessProfileIncotermRow))!;
        var incotermFk = Assert.Single(incotermEntity.GetForeignKeys());
        Assert.Same(versionEntity, incotermFk.PrincipalEntityType);
        Assert.Equal(
            new[] { "TenantId", "CompanyId", nameof(TradeBusinessProfileIncotermRow.ProfileVersionId) },
            incotermFk.Properties.Select(property => property.Name));
        Assert.Equal(DeleteBehavior.Restrict, incotermFk.DeleteBehavior);
    }

    [Fact]
    public void BusinessRules_ArePinnedByUniqueIndexesAndCheckConstraints()
    {
        using var context = CreateContext();

        // Check constraints live in the design-time model, not the read-optimized one.
        var model = context.GetService<Microsoft.EntityFrameworkCore.Metadata.IDesignTimeModel>().Model;

        var versionEntity = model.FindEntityType(typeof(TradeBusinessProfileVersionRow))!;
        Assert.Equal(
            "UX_TradeBusinessProfileVersions_Tenant_Company_Version",
            Assert.Single(versionEntity.GetIndexes(), index => index.IsUnique).GetDatabaseName());
        Assert.Contains(
            versionEntity.GetCheckConstraints(),
            constraint => constraint.Name == "CK_TradeBusinessProfileVersions_ProfileVersion_Positive");
        Assert.Contains(
            versionEntity.GetCheckConstraints(),
            constraint => constraint.Name == "CK_TradeBusinessProfileVersions_Caps_Positive");

        var incotermEntity = model.FindEntityType(typeof(TradeBusinessProfileIncotermRow))!;
        Assert.Equal(
            "UX_TradeBusinessProfileIncoterms_Tenant_Company_Profile_Code",
            Assert.Single(incotermEntity.GetIndexes(), index => index.IsUnique).GetDatabaseName());
        Assert.Contains(
            incotermEntity.GetCheckConstraints(),
            constraint => constraint.Name == "CK_TradeBusinessProfileIncoterms_Code_Canonical");

        var itemEntity = model.FindEntityType(typeof(ImportCaseItemRow))!;
        Assert.Equal(
            "UX_ImportCaseItems_Tenant_Company_Case_Line",
            Assert.Single(itemEntity.GetIndexes(), index => index.IsUnique).GetDatabaseName());
        Assert.Contains(
            itemEntity.GetCheckConstraints(),
            constraint => constraint.Name == "CK_ImportCaseItems_LineNumber_Positive");

        var changeEntity = model.FindEntityType(typeof(ImportCaseItemChangeRow))!;
        Assert.Equal(
            "UX_ImportCaseItemChanges_Tenant_Company_Case_Sequence",
            Assert.Single(changeEntity.GetIndexes(), index => index.IsUnique).GetDatabaseName());
        Assert.Contains(
            changeEntity.GetCheckConstraints(),
            constraint => constraint.Name == "CK_ImportCaseItemChanges_Sequence_Positive");

        var caseEntity = model.FindEntityType(typeof(ImportCaseRow))!;
        Assert.Contains(caseEntity.GetCheckConstraints(), constraint => constraint.Name == "CK_ImportCases_Lock_TimePresence");
        Assert.Contains(caseEntity.GetCheckConstraints(), constraint => constraint.Name == "CK_ImportCases_Replacement_Coherence");
    }

    [Fact]
    public void Snapshot_IsUpToDate_WithTheModel()
    {
        using var context = CreateContext();

        Assert.False(context.Database.HasPendingModelChanges());
        Assert.Contains(context.Database.GetMigrations(), name => name.EndsWith("_AddTradeBusinessProfileAndImportCases"));
    }

    private static void AssertTable(IModel model, Type clrType, string tableName)
    {
        var entity = model.FindEntityType(clrType)!;
        Assert.Equal("trade", entity.GetSchema());
        Assert.Equal(tableName, entity.GetTableName());
        Assert.False(entity.FindProperty("TenantId")!.IsNullable);
        Assert.False(entity.FindProperty("CompanyId")!.IsNullable);
        Assert.Null(entity.FindProperty("FiscalPeriodId"));

        // D-090: no foreign key to any Core entity type.
        foreach (var foreignKey in entity.GetForeignKeys())
        {
            Assert.StartsWith("Faranou.Modules.Trade", foreignKey.PrincipalEntityType.ClrType.Namespace);
        }
    }
}
