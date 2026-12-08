using System.Data.Common;
using System.Text;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Application.Parties;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Tenant/company isolation of the Proforma use cases and of inconsistent ownership rows, on real SQL Server.
/// <c>Context</c> of the world is the only valid owner; every other pair below must see and change nothing.
/// </summary>
public sealed partial class TradeProformaServiceSqlServerTests
{
    private static readonly Guid OtherTenantId = Guid.NewGuid();
    private static readonly Guid SisterCompanyId = Guid.NewGuid();
    private static readonly Guid OtherCompanyId = Guid.NewGuid();

    private static TradeCompanyAccessContext Foreign(string kind) => kind switch
    {
        "sister-company" => new(Context.UserId, Context.TenantId, SisterCompanyId),
        "other-tenant" => new(Context.UserId, OtherTenantId, OtherCompanyId),
        "wrong-tenant-for-company" => new(Context.UserId, OtherTenantId, Context.CompanyId),
        "wrong-company-for-tenant" => new(Context.UserId, Context.TenantId, OtherCompanyId),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static async Task<T> InScope<T>(World world, Func<IServiceProvider, Task<T>> call)
    {
        await using var scope = world.Provider.CreateAsyncScope();
        return await call(scope.ServiceProvider);
    }

    private static PartyService Parties(IServiceProvider s) =>
        new(s.GetRequiredService<IPartyStore>(), new Clock(), new Enabled());

    private static ProductService Products(IServiceProvider s) =>
        new(s.GetRequiredService<IProductStore>(), new Clock(), new Enabled());

    private static ImportCaseService Cases(IServiceProvider s) => new(
        s.GetRequiredService<IImportCaseStore>(), s.GetRequiredService<ITradeBusinessProfileStore>(),
        s.GetRequiredService<IProductStore>(), new Clock(), new Enabled());

    private static TradeBusinessProfileService Profiles(IServiceProvider s) =>
        new(s.GetRequiredService<ITradeBusinessProfileStore>(), new Clock(), new Enabled());

    private static TradeAccessContext Period(TradeCompanyAccessContext owner) =>
        new(owner.UserId, owner.TenantId, owner.CompanyId, Guid.NewGuid(), true);

    private static async Task<SqlConnection> OpenRaw(World world)
    {
        var database = await InScope(world, s => Task.FromResult(
            s.GetRequiredService<TradeDbContext>().Database.GetDbConnection().Database));
        var connection = new SqlConnection(new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = database,
        }.ConnectionString);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        return connection;
    }

    private static async Task<List<string>> Strings(SqlConnection connection, string sql, params SqlParameter[] parameters)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Parameters.AddRange(parameters);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var values = new List<string>();
        while (await reader.ReadAsync(ct))
        {
            var row = new StringBuilder();
            for (var i = 0; i < reader.FieldCount; i++)
            {
                var value = reader.GetValue(i);
                row.Append(reader.GetName(i)).Append('=')
                    .Append(value is byte[] bytes ? Convert.ToHexString(bytes) : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture))
                    .Append(value is DBNull ? "<null>|" : "|");
            }

            values.Add(row.ToString());
        }

        return values;
    }

    /// <summary>Every column of every row of every table of the trade schema, row versions included.</summary>
    private static async Task<string> Snapshot(World world)
    {
        await using var connection = await OpenRaw(world);
        var tables = await Strings(connection,
            "SELECT QUOTENAME(name) AS t FROM sys.tables WHERE schema_id = SCHEMA_ID('trade') ORDER BY name");
        Assert.True(tables.Count >= 10);
        var dump = new StringBuilder();
        foreach (var table in tables.Select(entry => entry[2..^1]))
        {
            dump.AppendLine(table);
            foreach (var row in (await Strings(connection, $"SELECT * FROM trade.{table}")).Order(StringComparer.Ordinal))
            {
                dump.AppendLine(row);
            }
        }

        return dump.ToString();
    }

    [Theory]
    [InlineData("sister-company")]
    [InlineData("other-tenant")]
    [InlineData("wrong-tenant-for-company")]
    [InlineData("wrong-company-for-tenant")]
    public Task AForeignContext_CanNeitherReadNorChangeAProforma(string kind) => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var draft = await world.Add("PI-DRAFT", Past);
        var finalized = await Finalized(world, "PI-FINAL", Future);
        var foreign = Foreign(kind);
        var before = await Snapshot(world);

        foreach (var filter in new Guid?[] { null, world.CaseId })
        {
            var list = await world.Run(s => s.ListAsync(foreign, new(filter, null, null, 1, 20), ct));
            Assert.Equal(ProformaOutcome.Success, list.Outcome);
            Assert.Empty(list.Value!.Items);
            Assert.Equal(0, list.Value.TotalCount);
        }

        foreach (var proforma in new[] { draft, finalized })
        {
            Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s => s.GetAsync(foreign, proforma.Id, ct))).Outcome);
            Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s => s.ListRevisionsAsync(foreign, proforma.Id, ct))).Outcome);
            Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s => s.GetRevisionAsync(foreign, proforma.Id, 1, ct))).Outcome);
        }

        // The row versions are the current ones, so only the ownership scope can refuse these.
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.UpdateDraftAsync(foreign, draft.Id, world.Draft(Past, 600m, draft.RowVersion), ct))).Outcome);
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.FinalizeAsync(foreign, draft.Id, new(draft.RowVersion), ct))).Outcome);
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.CreateRevisionAsync(foreign, finalized.Id, world.Revision(700m, finalized.RowVersion), ct))).Outcome);
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.ChangeValidityAsync(foreign, finalized.Id, new(Future.AddDays(5), "تمدید", finalized.RowVersion), ct))).Outcome);

        Assert.Equal(before, await Snapshot(world));

        // Control: the very same requests are accepted from the owner.
        var updated = await world.Run(s => s.UpdateDraftAsync(Context, draft.Id, world.Draft(Past, 600m, draft.RowVersion), ct));
        Assert.Equal(ProformaOutcome.Success, updated.Outcome);
        Assert.Equal(ProformaOutcome.Success, (await world.Run(s =>
            s.FinalizeAsync(Context, draft.Id, new(updated.Value!.RowVersion), ct))).Outcome);
        var extended = await world.Run(s =>
            s.ChangeValidityAsync(Context, finalized.Id, new(Future.AddDays(5), "تمدید", finalized.RowVersion), ct));
        Assert.Equal(ProformaOutcome.Success, extended.Outcome);
        var refinalized = await world.Run(s => s.FinalizeAsync(Context, finalized.Id, new(extended.Value!.RowVersion), ct));
        Assert.Equal(ProformaOutcome.Success, refinalized.Outcome);
        Assert.Equal(ProformaOutcome.Success, (await world.Run(s =>
            s.CreateRevisionAsync(Context, finalized.Id, world.Revision(700m, refinalized.Value!.RowVersion), ct))).Outcome);

        // Two Revisions exist now: the owner compares them, the foreign context does not even learn they are there.
        Assert.Equal(ProformaOutcome.Success, (await world.Run(s => s.CompareRevisionsAsync(Context, finalized.Id, 1, 2, ct))).Outcome);
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s => s.CompareRevisionsAsync(foreign, finalized.Id, 1, 2, ct))).Outcome);
    });

    private sealed record Masters(TradeCompanyAccessContext Owner, Guid SellerId, Guid ProductId, Guid CaseId);

    /// <summary>A complete, usable set of master data of another owner, built through the real use cases.</summary>
    private static async Task<Masters> SeedMasters(World world, TradeCompanyAccessContext owner)
    {
        var ct = TestContext.Current.CancellationToken;
        var profile = await InScope(world, s => Profiles(s).PublishAsync(owner, new(5, 50, 1, true, 1, ["FOB"]), ct));
        Assert.Equal(TradeBusinessProfileOutcome.Success, profile.Outcome);
        var seller = await InScope(world, s => Parties(s).CreateAsync(
            Period(owner), new CreatePartyRequest("S-X", "فروشندهٔ دیگر", null, null, null, ["Seller"]), ct));
        Assert.Equal(PartyOutcome.Success, seller.Outcome);
        var product = await InScope(world, s => Products(s).CreateAsync(
            Period(owner), new CreateProductRequest("P-X", "جو", null, "10039000", "TON"), ct));
        Assert.Equal(ProductOutcome.Success, product.Outcome);
        var importCase = await InScope(world, s => Cases(s).CreateAsync(
            owner, new CreateImportCaseRequest("X-1", [product.Value!.Id], null, null, null), ct));
        Assert.Equal(ImportCaseOutcome.Success, importCase.Outcome);
        return new(owner, seller.Value!.Id, product.Value!.Id, importCase.Value!.Id);
    }

    [Theory]
    [InlineData("sister-company", "seller", "sellerPartyId")]
    [InlineData("sister-company", "product", "lines[0].productId")]
    [InlineData("sister-company", "case", "importCaseId")]
    [InlineData("other-tenant", "seller", "sellerPartyId")]
    [InlineData("other-tenant", "product", "lines[0].productId")]
    [InlineData("other-tenant", "case", "importCaseId")]
    public Task ACreateWithAReferenceOfAnotherOwner_IsRefusedAndWritesNothing(string kind, string reference, string field) =>
        WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var other = await SeedMasters(world, Foreign(kind));
            var own = world.Create("PI-1", Future);
            var request = reference switch
            {
                "seller" => own with { SellerPartyId = other.SellerId },
                "product" => own with { Lines = [new ProformaLineInput(other.ProductId, 10m, "TON", 500m)] },
                _ => own with { ImportCaseId = other.CaseId },
            };
            var before = await Snapshot(world);

            var result = await world.Run(s => s.CreateAsync(Context, request, ct));

            Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
            Assert.Equal([field], result.Errors!.Keys);
            Assert.Equal(before, await Snapshot(world));
            // Control: the references are valid for their own owner, and the request is valid with our own.
            var theirs = own with
            {
                ImportCaseId = other.CaseId,
                SellerPartyId = other.SellerId,
                Lines = [new ProformaLineInput(other.ProductId, 10m, "TON", 500m)],
            };
            Assert.Equal(ProformaOutcome.Success, (await world.Run(s => s.CreateAsync(other.Owner, theirs, ct))).Outcome);
            Assert.Equal(ProformaOutcome.Success, (await world.Run(s => s.CreateAsync(Context, own, ct))).Outcome);
        });

    // Seller and case are not part of the update and new-Revision requests; only the line product is user input there.
    [Theory]
    [InlineData("sister-company", "update")]
    [InlineData("sister-company", "revision")]
    [InlineData("other-tenant", "update")]
    [InlineData("other-tenant", "revision")]
    public Task AChangeWithAProductOfAnotherOwner_IsRefusedAndWritesNothing(string kind, string operation) =>
        WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var other = await SeedMasters(world, Foreign(kind));
            var current = operation == "update" ? await world.Add("PI-1", Future) : await Finalized(world, "PI-1", Future);
            // An own line first: the foreign one must refuse the whole change, not just be dropped.
            IReadOnlyList<ProformaLineInput> lines =
                [new(world.ProductId, 10m, "TON", 500m), new(other.ProductId, 10m, "TON", 500m)];
            var before = await Snapshot(world);

            var result = await world.Run(s => operation == "update"
                ? s.UpdateDraftAsync(Context, current.Id,
                    world.Draft(Future, 500m, current.RowVersion) with { Lines = lines, FinalAmount = 10000m }, ct)
                : s.CreateRevisionAsync(Context, current.Id,
                    world.Revision(500m, current.RowVersion) with { Lines = lines, FinalAmount = 10000m }, ct));

            Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
            Assert.Equal(["lines[1].productId"], result.Errors!.Keys);
            Assert.Equal(before, await Snapshot(world));
        });

    /// <summary>
    /// Copies stored rows under another ownership pair with parameterized SQL. Column and table names come from the
    /// catalog and from constants of this test; every value is a parameter.
    /// </summary>
    private static async Task Copy(
        SqlConnection connection, string table, string keyColumn, Guid key, Dictionary<string, object> overrides)
    {
        var columns = (await Strings(connection,
                "SELECT name FROM sys.columns WHERE object_id = OBJECT_ID(@table) AND is_computed = 0 " +
                "AND TYPE_NAME(system_type_id) <> 'timestamp' ORDER BY column_id",
                new SqlParameter("@table", "trade." + table)))
            .Select(entry => entry["name=".Length..^1]).ToList();
        Assert.All(overrides.Keys, name => Assert.Contains(name, columns));
        await using var command = connection.CreateCommand();
        var values = columns.Select((column, i) =>
        {
            if (!overrides.TryGetValue(column, out var value))
            {
                return $"[{column}]";
            }
            command.Parameters.AddWithValue($"@v{i}", value);
            return $"@v{i}";
        }).ToList();
        command.CommandText =
            $"INSERT INTO trade.[{table}] ([{string.Join("], [", columns)}]) " +
            $"SELECT {string.Join(", ", values)} FROM trade.[{table}] WHERE [{keyColumn}] = @key";
        command.Parameters.AddWithValue("@key", key);
        Assert.True(await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken) <= 1, "one source row per copy");
    }

    private static async Task<List<Guid>> Ids(SqlConnection connection, string table, string column, Guid value) =>
        (await Strings(connection, $"SELECT Id FROM trade.[{table}] WHERE [{column}] = @value", new SqlParameter("@value", value)))
            .Select(entry => Guid.Parse(entry["Id=".Length..^1])).ToList();

    private sealed record Planted(Guid PartyId, Guid ProductId, Guid CaseId, Guid DraftId);

    private const int PlantedProfileVersion = 9;

    private static async Task<Planted> Plant(World world, ProformaDetail source, TradeCompanyAccessContext bad)
    {
        await using var connection = await OpenRaw(world);
        var planted = new Planted(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Dictionary<string, object> Owned(Guid id, params (string Column, object Value)[] more)
        {
            var values = new Dictionary<string, object>
            {
                ["Id"] = id,
                ["TenantId"] = bad.TenantId,
                ["CompanyId"] = bad.CompanyId,
            };
            foreach (var (column, value) in more)
            {
                values[column] = value;
            }
            return values;
        }

        async Task Children(string table, string parentColumn, Guid sourceParent, params (string Column, object Value)[] more)
        {
            foreach (var id in await Ids(connection, table, parentColumn, sourceParent))
            {
                await Copy(connection, table, "Id", id, Owned(Guid.NewGuid(), more));
            }
        }

        await Copy(connection, "Parties", "Id", world.SellerId, Owned(planted.PartyId, ("Code", "S-PLANTED")));
        await Children("PartyRoleAssignments", "PartyId", world.SellerId, ("PartyId", planted.PartyId));
        await Copy(connection, "Products", "Id", world.ProductId, Owned(planted.ProductId, ("Code", "P-PLANTED")));

        var profileId = Assert.Single(await Ids(connection, "TradeBusinessProfileVersions", "CompanyId", Context.CompanyId));
        var plantedProfileId = Guid.NewGuid();
        await Copy(connection, "TradeBusinessProfileVersions", "Id", profileId,
            Owned(plantedProfileId, ("ProfileVersion", PlantedProfileVersion)));
        await Children("TradeBusinessProfileIncoterms", "ProfileVersionId", profileId, ("ProfileVersionId", plantedProfileId));

        await Copy(connection, "ImportCases", "Id", world.CaseId,
            Owned(planted.CaseId, ("CaseNumberDisplay", "PLANTED-1"), ("CaseNumberNormalized", "PLANTED-1"),
                ("ProfileVersion", PlantedProfileVersion)));
        await Children("ImportCaseItems", "CaseId", world.CaseId, ("CaseId", planted.CaseId), ("ProductId", planted.ProductId));

        await Copy(connection, "Proformas", "Id", source.Id,
            Owned(planted.DraftId, ("ImportCaseId", planted.CaseId), ("SellerPartyId", planted.PartyId),
                ("ProformaNumberDisplay", "PI-PLANTED"), ("ProformaNumberNormalized", "PI-PLANTED")));
        var revisionId = Assert.Single(await Ids(connection, "ProformaRevisions", "ProformaId", source.Id));
        var plantedRevisionId = Guid.NewGuid();
        await Copy(connection, "ProformaRevisions", "Id", revisionId,
            Owned(plantedRevisionId, ("ProformaId", planted.DraftId)));
        await Children("ProformaRevisionLines", "RevisionId", revisionId,
            ("ProformaId", planted.DraftId), ("RevisionId", plantedRevisionId), ("ProductId", planted.ProductId));
        await Children("ProformaRevisionPaymentStages", "RevisionId", revisionId,
            ("ProformaId", planted.DraftId), ("RevisionId", plantedRevisionId));
        return planted;
    }

    [Theory]
    [InlineData("wrong-tenant-for-company")]
    [InlineData("wrong-company-for-tenant")]
    public Task ARootRowWithAnInconsistentOwnerPair_IsInvisibleAndUnchangeable(string kind) => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var source = await world.Add("PI-1", Future);
        var bad = Foreign(kind);
        var planted = await Plant(world, source, bad);

        // Control: the planted rows are well formed, so their invisibility below is the scope and not bad data.
        var party = await InScope(world, s => Parties(s).GetAsync(Period(bad), planted.PartyId, ct));
        Assert.Equal(PartyOutcome.Success, party.Outcome);
        var product = await InScope(world, s => Products(s).GetAsync(Period(bad), planted.ProductId, ct));
        Assert.Equal(ProductOutcome.Success, product.Outcome);
        Assert.Equal(ImportCaseOutcome.Success, (await InScope(world, s => Cases(s).GetAsync(bad, planted.CaseId, ct))).Outcome);
        var proforma = await world.Run(s => s.GetAsync(bad, planted.DraftId, ct));
        Assert.Equal(ProformaOutcome.Success, proforma.Outcome);
        Assert.Equal(TradeBusinessProfileOutcome.Success,
            (await InScope(world, s => Profiles(s).GetVersionAsync(bad, PlantedProfileVersion, ct))).Outcome);
        var rowVersion = proforma.Value!.RowVersion;
        var before = await Snapshot(world);

        // Party and Product.
        var owner = Period(Context);
        Assert.Equal(PartyOutcome.NotFound, (await InScope(world, s => Parties(s).GetAsync(owner, planted.PartyId, ct))).Outcome);
        var partyList = await InScope(world, s => Parties(s).ListAsync(owner, new(null, null, null, 1, 50), ct));
        Assert.Equal([world.SellerId], partyList.Value!.Items.Select(item => item.Id));
        Assert.Equal(PartyOutcome.NotFound, (await InScope(world, s => Parties(s).UpdateAsync(owner, planted.PartyId,
            new("S-CHANGED", "تغییر", null, null, null, ["Seller"], party.Value!.RowVersion), ct))).Outcome);
        Assert.Equal(ProductOutcome.NotFound, (await InScope(world, s => Products(s).GetAsync(owner, planted.ProductId, ct))).Outcome);
        var productList = await InScope(world, s => Products(s).ListAsync(owner, new(null, null, null, 1, 50), ct));
        Assert.Equal([world.ProductId], productList.Value!.Items.Select(item => item.Id));
        Assert.Equal(ProductOutcome.NotFound, (await InScope(world, s => Products(s).UpdateAsync(owner, planted.ProductId,
            new("P-CHANGED", "تغییر", null, "10059010", "TON", product.Value!.RowVersion), ct))).Outcome);

        // Import case.
        Assert.Equal(ImportCaseOutcome.NotFound, (await InScope(world, s => Cases(s).GetAsync(Context, planted.CaseId, ct))).Outcome);
        var caseList = await InScope(world, s => Cases(s).ListAsync(Context, new(null, 1, 50), ct));
        Assert.Equal([world.CaseId], caseList.Value!.Items.Select(item => item.Id));
        Assert.Equal(ImportCaseOutcome.NotFound, (await InScope(world, s =>
            Cases(s).AddItemAsync(Context, planted.CaseId, new(world.ProductId, "دلیل"), ct))).Outcome);
        Assert.Equal(ImportCaseOutcome.NotFound, (await InScope(world, s =>
            Cases(s).ReplaceItemAsync(Context, planted.CaseId, 1, new(world.ProductId, "دلیل"), ct))).Outcome);
        Assert.Equal(ImportCaseOutcome.NotFound, (await InScope(world, s =>
            Cases(s).RemoveItemAsync(Context, planted.CaseId, 1, new("دلیل"), ct))).Outcome);

        // Proforma.
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s => s.GetAsync(Context, planted.DraftId, ct))).Outcome);
        var proformaList = await world.Run(s => s.ListAsync(Context, new(null, null, null, 1, 50), ct));
        Assert.Equal([source.Id], proformaList.Value!.Items.Select(item => item.Id));
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.UpdateDraftAsync(Context, planted.DraftId, world.Draft(Future, 600m, rowVersion), ct))).Outcome);
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.FinalizeAsync(Context, planted.DraftId, new(rowVersion), ct))).Outcome);
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.CreateRevisionAsync(Context, planted.DraftId, world.Revision(700m, rowVersion), ct))).Outcome);
        Assert.Equal(ProformaOutcome.NotFound, (await world.Run(s =>
            s.ChangeValidityAsync(Context, planted.DraftId, new(Future.AddDays(5), "تمدید", rowVersion), ct))).Outcome);

        // None of them can be referenced by a new record of the valid owner either.
        foreach (var request in new[]
        {
            world.Create("PI-2", Past) with { SellerPartyId = planted.PartyId },
            world.Create("PI-2", Past) with { ImportCaseId = planted.CaseId },
            world.Create("PI-2", Past) with { Lines = [new ProformaLineInput(planted.ProductId, 10m, "TON", 500m)] },
        })
        {
            Assert.Equal(ProformaOutcome.ValidationFailed, (await world.Run(s => s.CreateAsync(Context, request, ct))).Outcome);
        }

        Assert.Equal(ImportCaseOutcome.ValidationFailed, (await InScope(world, s => Cases(s).CreateAsync(
            Context, new CreateImportCaseRequest("1405-2", [planted.ProductId], null, null, null), ct))).Outcome);

        // Business profile: the higher planted version is neither active nor listed nor readable.
        Assert.Equal(1, (await InScope(world, s => Profiles(s).GetActiveAsync(Context, ct))).Value!.ProfileVersion);
        Assert.Equal([1], (await InScope(world, s => Profiles(s).ListVersionsAsync(Context, ct)))
            .Value!.Versions.Select(version => version.ProfileVersion));
        Assert.Equal(TradeBusinessProfileOutcome.NotFound,
            (await InScope(world, s => Profiles(s).GetVersionAsync(Context, PlantedProfileVersion, ct))).Outcome);

        Assert.Equal(before, await Snapshot(world));

        // Publishing continues from the owner's own version and leaves the planted one as it was.
        var published = await InScope(world, s => Profiles(s).PublishAsync(Context, new(7, 7, 7, true, 7, ["CIF"]), ct));
        Assert.Equal(2, published.Value!.ProfileVersion);
        var untouched = (await InScope(world, s => Profiles(s).GetVersionAsync(bad, PlantedProfileVersion, ct))).Value!;
        Assert.Equal((5, 50, 1), (untouched.MaxItemsPerCase, untouched.MaxItemsPerProforma, untouched.MaxCurrentProformasPerCase));
    });
}
