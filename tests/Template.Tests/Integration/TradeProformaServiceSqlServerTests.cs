using System.Data.Common;
using System.Text.Json;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Application.Parties;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Parties;
using Faranou.Modules.Trade.Domain.Products;
using Faranou.Modules.Trade.Domain.Profiles;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The Proforma use cases end to end on real SQL Server: list filter, write preconditions, read consistency.</summary>
public sealed partial class TradeProformaServiceSqlServerTests
{
    private static readonly TradeCompanyAccessContext Context = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private static readonly DateTime Now = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly Future = new(2027, 1, 10);
    private static readonly DateOnly Past = new(2026, 11, 1);

    private sealed class Clock : TimeProvider
    {
        public DateTime Value { get; set; } = Now;

        public override DateTimeOffset GetUtcNow() => Value;
    }

    private sealed class Enabled : ITradeModuleEntitlement
    {
        public Task<bool> IsEnabledForCompanyAsync(Guid tenantId, CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    /// <summary>Runs one concurrent write between the statements of a read.</summary>
    private sealed class BetweenStatements : DbCommandInterceptor
    {
        public Func<Task>? Write { get; set; }

        /// <summary>Runs after a request has read and checked its data, just before it takes the case lock.</summary>
        public Func<Task>? BeforeLock { get; set; }

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (BeforeLock is { } before && command.CommandText.Contains("sp_getapplock", StringComparison.Ordinal))
            {
                BeforeLock = null;
                await before();
            }

            return result;
        }

        /// <summary>Makes the first read of a Proforma after its root was updated fail.</summary>
        public bool FailTheReadBack { get; set; }

        private bool rootUpdated;

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (FailTheReadBack)
            {
                if (command.CommandText.Contains("UPDATE [trade].[Proformas]", StringComparison.Ordinal))
                {
                    rootUpdated = true;
                }
                else if (rootUpdated && command.CommandText.Contains("FROM [trade].[Proformas]", StringComparison.Ordinal))
                {
                    FailTheReadBack = false;
                    throw new TimeoutException("read back refused");
                }
            }

            if (Write is { } write && command.CommandText.Contains("[ProformaRevisions]", StringComparison.Ordinal))
            {
                Write = null;
                await write();
            }

            return result;
        }
    }

    private sealed record World(ServiceProvider Provider, Guid CaseId, Guid SellerId, Guid ProductId)
    {
        public Clock Clock { get; } = new();

        public async Task<T> Run<T>(Func<ProformaService, Task<T>> call)
        {
            await using var scope = Provider.CreateAsyncScope();
            var s = scope.ServiceProvider;
            return await call(new ProformaService(
                s.GetRequiredService<IProformaStore>(), s.GetRequiredService<IImportCaseStore>(),
                s.GetRequiredService<ITradeBusinessProfileStore>(), s.GetRequiredService<IPartyStore>(),
                s.GetRequiredService<IProductStore>(), Clock, new Enabled()));
        }

        public CreateProformaRequest Create(string number, DateOnly validUntil, decimal price = 500m) => new(
            CaseId, number, SellerId, validUntil, "USD", null,
            [new ProformaLineInput(ProductId, 10m, "TON", price)], 10m * price, [new ProformaPaymentStageInput("TT", 100m, null)]);

        public UpdateProformaDraftRequest Draft(DateOnly validUntil, decimal price, string rowVersion) => new(
            validUntil, "USD", null, [new ProformaLineInput(ProductId, 10m, "TON", price)], 10m * price,
            [new ProformaPaymentStageInput("TT", 100m, null)], rowVersion);

        public CreateProformaRevisionRequest Revision(decimal price, string rowVersion) => new(
            Future, "USD", null, [new ProformaLineInput(ProductId, 10m, "TON", price)], 10m * price,
            [new ProformaPaymentStageInput("TT", 100m, null)], "تغییر قیمت", rowVersion);

        public async Task<ProformaDetail> Add(string number, DateOnly validUntil)
        {
            var result = await Run(s => s.CreateAsync(Context, Create(number, validUntil), TestContext.Current.CancellationToken));
            Assert.Equal(ProformaOutcome.Success, result.Outcome);
            return result.Value!;
        }
    }

    private static async Task WithWorldAsync(Func<World, Task> body, BetweenStatements? interceptor = null, bool mars = false)
    {
        // Fails instead of skipping when FARANOU_REQUIRE_SQLSERVER=1 and no server is configured.
        Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var ct = TestContext.Current.CancellationToken;
        var connection = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = "FaranouTests_Proforma_" + Guid.NewGuid().ToString("N")[..12],
            MultipleActiveResultSets = mars,
        }.ConnectionString;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTradePersistence(connection);
        if (interceptor is not null)
            services.ConfigureDbContext<TradeDbContext>(options => options.AddInterceptors(interceptor));
        await using var provider = services.BuildServiceProvider();
        try
        {
            Guid caseId, sellerId, productId;
            await using (var scope = provider.CreateAsyncScope())
            {
                var s = scope.ServiceProvider;
                await s.GetRequiredService<TradeDbContext>().Database.MigrateAsync(ct);
                Assert.True(TradeBusinessProfile.TryCreate(
                    Context.TenantId, Context.CompanyId, 1, 5, 50, 1, allowProformaSellerChange: true, 1, out var profile, out _));
                Assert.True(CompanyIncotermPolicy.TryCreate(["FOB"], out var incoterms, out _));
                await s.GetRequiredService<ITradeBusinessProfileStore>().AddAsync(profile!, incoterms!, Context.UserId, Now, ct);
                // Master data goes through the real use cases with the period-bound context of the same owner;
                // tenant and company are different identifiers.
                Assert.NotEqual(Context.TenantId, Context.CompanyId);
                var periodContext = new TradeAccessContext(
                    Context.UserId, Context.TenantId, Context.CompanyId, Guid.NewGuid(), true);
                var clock = new Clock();
                var seller = await new PartyService(s.GetRequiredService<IPartyStore>(), clock, new Enabled())
                    .CreateAsync(periodContext, new CreatePartyRequest("S-1", "فروشنده", null, null, null, ["Seller"]), ct);
                Assert.Equal(PartyOutcome.Success, seller.Outcome);
                var product = await new ProductService(s.GetRequiredService<IProductStore>(), clock, new Enabled())
                    .CreateAsync(periodContext, new CreateProductRequest("P-1", "ذرت", null, "10059010", "TON"), ct);
                Assert.Equal(ProductOutcome.Success, product.Outcome);
                var importCase = await new ImportCaseService(
                        s.GetRequiredService<IImportCaseStore>(), s.GetRequiredService<ITradeBusinessProfileStore>(),
                        s.GetRequiredService<IProductStore>(), clock, new Enabled())
                    .CreateAsync(Context, new CreateImportCaseRequest("1405-1", [product.Value!.Id], null, null, null), ct);
                Assert.Equal(ImportCaseOutcome.Success, importCase.Outcome);
                (caseId, sellerId, productId) = (importCase.Value!.Id, seller.Value!.Id, product.Value.Id);
            }

            await body(new World(provider, caseId, sellerId, productId));
        }
        finally
        {
            await using var cleanup = provider.CreateAsyncScope();
            await cleanup.ServiceProvider.GetRequiredService<TradeDbContext>().Database.EnsureDeletedAsync(ct);
        }
    }

    [Theory]
    [InlineData("Current", "PI-CURRENT")]
    [InlineData("Expired", "PI-OLD")]
    public Task ValidityFilter_AppliesBeforeCountingAndPaging(string validity, string expected) => WithWorldAsync(async world =>
    {
        await world.Add("PI-OLD", Past);
        await world.Add("PI-CURRENT", Future);

        var page = await world.Run(s => s.ListAsync(Context, new(null, null, validity, 1, 1), TestContext.Current.CancellationToken));

        Assert.Equal(1, page.Value!.TotalCount);
        Assert.Equal(expected, Assert.Single(page.Value.Items).ProformaNumberDisplay);
    });

    [Theory]
    [InlineData("update")]
    [InlineData("finalize")]
    [InlineData("revision")]
    [InlineData("validity")]
    public Task AStaleRowVersion_IsRefused(string operation) => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await world.Add("PI-1", Future);
        var stale = first.RowVersion;
        var changed = await world.Run(s => s.UpdateDraftAsync(Context, first.Id, world.Draft(Future, 600m, stale), ct));
        Assert.Equal(ProformaOutcome.Success, changed.Outcome);
        if (operation is "revision" or "validity")
        {
            var finalized = await world.Run(s => s.FinalizeAsync(Context, first.Id, new(changed.Value!.RowVersion), ct));
            Assert.Equal(ProformaOutcome.Success, finalized.Outcome);
        }

        var result = await world.Run(s => operation switch
        {
            "update" => s.UpdateDraftAsync(Context, first.Id, world.Draft(Future, 700m, stale), ct),
            "finalize" => s.FinalizeAsync(Context, first.Id, new(stale), ct),
            "revision" => s.CreateRevisionAsync(Context, first.Id, world.Revision(700m, stale), ct),
            _ => s.ChangeValidityAsync(Context, first.Id, new(Future.AddDays(5), "تمدید", stale), ct),
        });

        Assert.Equal(ProformaOutcome.ConcurrencyConflict, result.Outcome);
    });

    // MARS turns off EF savepoints, so a refused save must not leave anything for the case transaction to commit.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AWriterThatLosesAfterTheTokenCheck_ChangesNothing(bool mars)
    {
        var interceptor = new BetweenStatements();
        return WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var first = await world.Add("PI-1", Future);
            ProformaDetail? winner = null;
            interceptor.BeforeLock = async () => winner = (await world.Run(s =>
                s.UpdateDraftAsync(Context, first.Id, world.Draft(Future, 600m, first.RowVersion), ct))).Value;

            var loser = await world.Run(s => s.UpdateDraftAsync(
                Context, first.Id, world.Draft(Future.AddDays(3), 700m, first.RowVersion) with { ValidityChangeReason = "تمدید" }, ct));

            Assert.Equal(ProformaOutcome.ConcurrencyConflict, loser.Outcome);
            var read = await world.Run(s => s.GetAsync(Context, first.Id, ct));
            Assert.NotNull(winner);
            Assert.Equal(ProformaOutcome.Success, read.Outcome);
            var stored = read.Value!;
            Assert.Equal(winner!.RowVersion, stored.RowVersion);
            Assert.Equal(Future, stored.ValidUntil);
            Assert.Empty(stored.ValidityChanges);
            Assert.Equal(6000m, (await world.Run(s => s.GetRevisionAsync(Context, first.Id, 1, ct))).Value!.Revision.FinalAmount);
        }, interceptor, mars);
    }

    [Fact]
    public Task TheBusinessDate_IsReadAfterTheCaseLock()
    {
        var interceptor = new BetweenStatements();
        return WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var old = await world.Add("PI-OLD", Past);
            var finalized = (await world.Run(s => s.FinalizeAsync(Context, old.Id, new(old.RowVersion), ct))).Value!;
            await world.Add("PI-LAST-DAY", DateOnly.FromDateTime(Now));
            // The wait for the lock crosses midnight: the other Proforma has expired by the time the cap is counted.
            interceptor.BeforeLock = () =>
            {
                world.Clock.Value = Now.AddDays(1);
                return Task.CompletedTask;
            };

            var result = await world.Run(s => s.ChangeValidityAsync(Context, old.Id, new(Future, "تمدید", finalized.RowVersion), ct));

            Assert.Equal(ProformaOutcome.Success, result.Outcome);
        }, interceptor);
    }

    [Fact]
    public Task ALaterProfileVersion_DoesNotChangeTheRulesOfAnExistingCase() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        await using (var scope = world.Provider.CreateAsyncScope())
        {
            Assert.True(TradeBusinessProfile.TryCreate(
                Context.TenantId, Context.CompanyId, 2, 1, 1, 1, allowProformaSellerChange: true, 1, out var profile, out _));
            Assert.True(CompanyIncotermPolicy.TryCreate(["CIF"], out var incoterms, out _));
            await scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>()
                .AddAsync(profile!, incoterms!, Context.UserId, Now, ct);
        }

        var result = await world.Run(s => s.CreateAsync(Context, world.Create("PI-1", Future) with { IncotermCode = "FOB" }, ct));

        Assert.Equal(ProformaOutcome.Success, result.Outcome);
    });

    [Theory]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("1000000000.000001", false)]
    [InlineData("1.0000001", false)]
    [InlineData("0.000001", true)]
    [InlineData("1000000000", true)]
    public Task TheQuantityLimits_MatchTheOnesTheFormApplies(string quantity, bool accepted) => WithWorldAsync(async world =>
    {
        var value = decimal.Parse(quantity, System.Globalization.CultureInfo.InvariantCulture);
        var request = world.Create("PI-1", Future) with
        {
            Lines = [new ProformaLineInput(world.ProductId, value, "TON", 1m)],
            FinalAmount = 100m,
        };

        var result = await world.Run(s => s.CreateAsync(Context, request, TestContext.Current.CancellationToken));

        Assert.Equal(accepted ? ProformaOutcome.Success : ProformaOutcome.ValidationFailed, result.Outcome);
    });

    [Fact]
    public Task TheSmallestDecimalAsAStageValue_IsAValidationError() => WithWorldAsync(async world =>
    {
        var request = world.Create("PI-1", Future) with { Stages = [new ProformaPaymentStageInput("TT", decimal.MinValue, null)] };

        var result = await world.Run(s => s.CreateAsync(Context, request, TestContext.Current.CancellationToken));

        Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("stages", result.Errors!.Keys);
    });

    private static async Task Deactivate(World world)
    {
        await using var scope = world.Provider.CreateAsyncScope();
        var products = scope.ServiceProvider.GetRequiredService<TradeDbContext>();
        var rows = await products.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE trade.Products SET IsActive = 0 WHERE Id = {world.ProductId}", TestContext.Current.CancellationToken);
        Assert.Equal(1, rows);
    }

    [Fact]
    public Task ADeactivatedProduct_CannotBePickedForANewProforma() => WithWorldAsync(async world =>
    {
        await Deactivate(world);

        var result = await world.Run(s => s.CreateAsync(Context, world.Create("PI-1", Future), TestContext.Current.CancellationToken));

        Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("lines[0].productId", result.Errors!.Keys);
    });

    [Fact]
    public Task AProductDeactivatedLater_StaysOnTheDraftAndOnTheNextRevision() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);
        await Deactivate(world);

        var edited = await world.Run(s => s.UpdateDraftAsync(Context, created.Id, world.Draft(Future, 600m, created.RowVersion), ct));
        Assert.Equal(ProformaOutcome.Success, edited.Outcome);
        var finalized = await world.Run(s => s.FinalizeAsync(Context, created.Id, new(edited.Value!.RowVersion), ct));
        var revised = await world.Run(s => s.CreateRevisionAsync(Context, created.Id, world.Revision(700m, finalized.Value!.RowVersion), ct));

        Assert.Equal(ProformaOutcome.Success, revised.Outcome);
    });

    [Fact]
    public Task AStoredRevision_KeepsTheProductIdentifierOfEveryLine() => WithWorldAsync(async world =>
    {
        var created = await world.Add("PI-1", Future);

        var revision = await world.Run(s => s.GetRevisionAsync(Context, created.Id, 1, TestContext.Current.CancellationToken));

        var json = JsonSerializer.Serialize(revision.Value, JsonSerializerOptions.Web);
        Assert.Contains($"\"productId\":\"{world.ProductId}\"", json, StringComparison.Ordinal);
    });

    [Fact]
    public Task Amounts_TravelAsExactDecimalStrings() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var request = JsonSerializer.Deserialize<CreateProformaRequest>($$"""
            {"importCaseId":"{{world.CaseId}}","proformaNumber":"PI-1","sellerPartyId":"{{world.SellerId}}",
             "validUntil":"2027-01-10","currencyCode":"USD","finalAmount":"123456789012345.67",
             "lines":[{"productId":"{{world.ProductId}}","quantity":"1","unitCode":"TON","unitPrice":"123456789012345.67"}],
             "stages":[{"methodCode":"TT","percent":"100"}]}
            """, JsonSerializerOptions.Web)!;
        var created = await world.Run(s => s.CreateAsync(Context, request, ct));
        Assert.Equal(ProformaOutcome.Success, created.Outcome);

        var revision = await world.Run(s => s.GetRevisionAsync(Context, created.Value!.Id, 1, ct));

        var json = JsonSerializer.Serialize(revision.Value, JsonSerializerOptions.Web);
        Assert.Contains("\"finalAmount\":\"123456789012345.67\"", json, StringComparison.Ordinal);
        Assert.Contains("\"unitPrice\":\"123456789012345.67\"", json, StringComparison.Ordinal);
    });

    [Theory]
    [InlineData("500.00000000001", "lines[0].unitPrice")]
    [InlineData("1000000000000000000", "lines[0].unitPrice")]
    public Task AnAmountTheColumnCannotHoldExactly_IsRefused(string price, string field) => WithWorldAsync(async world =>
    {
        var value = decimal.Parse(price, System.Globalization.CultureInfo.InvariantCulture);

        var result = await world.Run(s => s.CreateAsync(Context, world.Create("PI-1", Future, value), TestContext.Current.CancellationToken));

        Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
        Assert.Contains(field, result.Errors!.Keys);
    });

    [Fact]
    public Task ADraftEdit_WithTheCurrentRowVersion_IsSavedWithItsNewAmount() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);

        var updated = await world.Run(s => s.UpdateDraftAsync(Context, created.Id, world.Draft(Future, 600m, created.RowVersion), ct));

        Assert.Equal(ProformaOutcome.Success, updated.Outcome);
        var revision = (await world.Run(s => s.GetRevisionAsync(Context, created.Id, 1, ct))).Value!.Revision;
        Assert.Equal(6000m, revision.FinalAmount);
        Assert.Equal(600m, Assert.Single(revision.Lines).UnitPrice);
        Assert.Equal(6000m, Assert.Single(revision.Stages).Amount);
    });

    [Fact]
    public async Task ARead_NeverMixesTwoMomentsOfTheDatabase()
    {
        var interceptor = new BetweenStatements();
        await WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var before = await world.Add("PI-1", Future);
            ProformaDetail? after = null;
            interceptor.Write = async () =>
            {
                var write = await world.Run(s => s.UpdateDraftAsync(Context, before.Id, world.Draft(Future.AddDays(7), 600m, before.RowVersion) with { ValidityChangeReason = "تمدید" }, ct));
                after = write.Value;
            };

            var read = (await world.Run(s => s.GetAsync(Context, before.Id, ct))).Value!;

            Assert.NotNull(after);
            var expected = read.RowVersion == before.RowVersion ? before : after;
            Assert.Equal(expected.RowVersion, read.RowVersion);
            Assert.Equal(expected.ValidUntil, read.ValidUntil);
        }, interceptor);
    }

    // The profile of this world allows one current Proforma per case.
    [Fact]
    public Task AnAlreadyExpiredProforma_DoesNotUseTheCaseCap() => WithWorldAsync(async world =>
    {
        await world.Add("PI-CURRENT", Future);
        await world.Add("PI-OLD", Past);
    });

    [Fact]
    public Task ConcurrentCreates_NeverExceedTheCaseCap() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;

        var results = await Task.WhenAll(Enumerable.Range(1, 8).Select(i => Task.Run(
            () => world.Run(s => s.CreateAsync(Context, world.Create($"PI-{i}", Future), ct)), ct)));

        Assert.Equal(1, results.Count(result => result.Outcome == ProformaOutcome.Success));
        var page = await world.Run(s => s.ListAsync(Context, new(null, null, "Current", 1, 20), ct));
        Assert.Equal(1, page.Value!.TotalCount);
    });

    [Fact]
    public Task EveryDraftValidityChange_IsKeptWithItsReasonAndActor() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);

        var first = await world.Run(s => s.UpdateDraftAsync(Context, created.Id,
            world.Draft(Future.AddDays(5), 500m, created.RowVersion) with { ValidityChangeReason = "تمدید" }, ct));
        Assert.Equal(ProformaOutcome.Success, first.Outcome);
        var priceOnly = await world.Run(s => s.UpdateDraftAsync(Context, created.Id,
            world.Draft(Future.AddDays(5), 600m, first.Value!.RowVersion), ct));
        Assert.Equal(ProformaOutcome.Success, priceOnly.Outcome);
        var second = await world.Run(s => s.UpdateDraftAsync(Context, created.Id,
            world.Draft(Future.AddDays(2), 600m, priceOnly.Value!.RowVersion) with { ValidityChangeReason = "کاهش" }, ct));
        Assert.Equal(ProformaOutcome.Success, second.Outcome);

        var detail = (await world.Run(s => s.GetAsync(Context, created.Id, ct))).Value!;
        Assert.Equal(created.CurrentRevisionNumber, detail.CurrentRevisionNumber);
        Assert.Equal(
            [(Future, Future.AddDays(5), "تمدید", Context.UserId, Now), (Future.AddDays(5), Future.AddDays(2), "کاهش", Context.UserId, Now)],
            detail.ValidityChanges.OrderBy(c => c.NewValidUntil == Future.AddDays(2)).Select(
                c => (c.PreviousValidUntil, c.NewValidUntil, c.Reason, c.ChangedByUserId, c.ChangedAtUtc)));
        Assert.All(detail.ValidityChanges, c => Assert.Equal(detail.Revisions[0].Id, c.RevisionId));
    });

    [Fact]
    public Task ADraftDateChangeWithoutAReason_IsAValidationError() => WithWorldAsync(async world =>
    {
        var created = await world.Add("PI-1", Future);

        var result = await world.Run(s => s.UpdateDraftAsync(Context, created.Id,
            world.Draft(Future.AddDays(5), 500m, created.RowVersion), TestContext.Current.CancellationToken));

        Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("validityChangeReason", result.Errors!.Keys);
    });

    [Fact]
    public Task AHistoryRowThatCannotBeStored_RollsTheDateBack() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);
        await using (var scope = world.Provider.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database.ExecuteSqlRawAsync(
                "CREATE TRIGGER trade.TR_RefuseHistory ON trade.ProformaValidityChanges AFTER INSERT AS THROW 51001, 'refused', 1;", ct);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => world.Run(s => s.UpdateDraftAsync(Context, created.Id,
            world.Draft(Future.AddDays(5), 700m, created.RowVersion) with { ValidityChangeReason = "تمدید" }, ct)));

        var detail = (await world.Run(s => s.GetAsync(Context, created.Id, ct))).Value!;
        Assert.Equal(Future, detail.ValidUntil);
        Assert.Equal(created.RowVersion, detail.RowVersion);
        Assert.Empty(detail.ValidityChanges);
    });

    [Fact]
    public Task TheValidityHistoryMigration_AppliesOverStoredProformas() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);
        await using (var scope = world.Provider.CreateAsyncScope())
        {
            var migrator = scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261207120000_AddProformaRevisions", ct);
            await AddCoreCompanyOwnerAsync(scope.ServiceProvider, ct);
            await migrator.MigrateAsync(cancellationToken: ct);
        }

        var detail = (await world.Run(s => s.GetAsync(Context, created.Id, ct))).Value!;
        Assert.Equal(Future, detail.ValidUntil);
        Assert.Empty(detail.ValidityChanges);
    });

    // D-123 acceptance 9: a revival of an expired Proforma and a new one compete for the single current place.
    [Fact]
    public Task AConcurrentRevivalAndCreate_NeverExceedTheCaseCap() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var old = await world.Add("PI-OLD", Past);
        var finalized = (await world.Run(s => s.FinalizeAsync(Context, old.Id, new(old.RowVersion), ct))).Value!;

        var results = await Task.WhenAll(
            Task.Run(() => world.Run(s => s.ChangeValidityAsync(Context, old.Id, new(Future, "تمدید", finalized.RowVersion), ct)), ct),
            Task.Run(() => world.Run(s => s.CreateAsync(Context, world.Create("PI-NEW", Future), ct)), ct));

        Assert.Equal(1, results.Count(result => result.Outcome == ProformaOutcome.Success));
        var page = await world.Run(s => s.ListAsync(Context, new(null, null, "Current", 1, 20), ct));
        Assert.Equal(1, page.Value!.TotalCount);
    });

    [Fact]
    public Task APartyWithoutTheSellerRole_CannotBeTheSeller() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var importer = new Party(Context.TenantId, Context.CompanyId, "B-1", "خریدار", Context.UserId, Now);
        importer.AddRole(PartyRole.Importer, Context.UserId, Now);
        await using (var scope = world.Provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IPartyStore>().AddAsync(importer, ct);

        var result = await world.Run(s => s.CreateAsync(Context, world.Create("PI-1", Future) with { SellerPartyId = importer.Id }, ct));

        Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("sellerPartyId", result.Errors!.Keys);
    });

    [Theory]
    [InlineData(true, "lines[0].productId")]
    [InlineData(false, "stages")]
    public Task ANullElementInABody_IsAValidationError(bool nullLine, string field) => WithWorldAsync(async world =>
    {
        var request = world.Create("PI-1", Future);
        request = nullLine ? request with { Lines = [null!] } : request with { Stages = [null!] };

        var result = await world.Run(s => s.CreateAsync(Context, request, TestContext.Current.CancellationToken));

        Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
        Assert.Contains(field, result.Errors!.Keys);
    });

    /// <summary>Upgrading stored data needs the Core ownership mapping (this database holds only Trade).</summary>
    private static Task AddCoreCompanyOwnerAsync(IServiceProvider services, CancellationToken ct) =>
        services.GetRequiredService<TradeDbContext>().Database.ExecuteSqlAsync($"""
            CREATE TABLE dbo.Companies (Id uniqueidentifier NOT NULL PRIMARY KEY, TenantId uniqueidentifier NULL);
            INSERT dbo.Companies (Id, TenantId) VALUES ({Context.CompanyId}, {Context.TenantId});
            """, ct);

    private static async Task<ProformaDetail> Finalized(World world, string number, DateOnly validUntil)
    {
        var created = await world.Add(number, validUntil);
        var result = await world.Run(s => s.FinalizeAsync(Context, created.Id, new(created.RowVersion), TestContext.Current.CancellationToken));
        Assert.Equal(ProformaOutcome.Success, result.Outcome);
        return result.Value!;
    }

    private static Task<ProformaResult<ProformaDetail>> Write(
        World world, string operation, ProformaDetail current, decimal price, DateOnly validUntil, CancellationToken ct) =>
        world.Run(s => operation switch
        {
            "create" => s.CreateAsync(Context, world.Create("PI-NEW", validUntil, price), ct),
            "update" => s.UpdateDraftAsync(Context, current.Id,
                world.Draft(validUntil, price, current.RowVersion) with { ValidityChangeReason = "تمدید" }, ct),
            "finalize" => s.FinalizeAsync(Context, current.Id, new(current.RowVersion), ct),
            "revision" => s.CreateRevisionAsync(Context, current.Id,
                world.Revision(price, current.RowVersion) with { ValidUntil = validUntil }, ct),
            _ => s.ChangeValidityAsync(Context, current.Id, new(validUntil, "تمدید", current.RowVersion), ct),
        });

    [Theory]
    [InlineData("revision", false)]
    [InlineData("revision", true)]
    [InlineData("validity", false)]
    [InlineData("validity", true)]
    [InlineData("finalize", false)]
    [InlineData("finalize", true)]
    [InlineData("update", false)]
    [InlineData("update", true)]
    public Task ALoserOfAConcurrentWrite_GetsAConflictAndChangesNothing(string operation, bool mars)
    {
        var interceptor = new BetweenStatements();
        return WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var onDraft = operation is "finalize" or "update";
            var current = onDraft ? await world.Add("PI-1", Future) : await Finalized(world, "PI-1", Future);
            ProformaDetail? winner = null;
            interceptor.BeforeLock = async () => winner = (onDraft
                ? await Write(world, "update", current, 600m, Future, ct)
                : await Write(world, "revision", current, 600m, Future, ct)).Value;

            var loser = await Write(world, operation, current, 700m, Future.AddDays(3), ct);

            Assert.NotNull(winner);
            Assert.Equal(ProformaOutcome.ConcurrencyConflict, loser.Outcome);
            var stored = (await world.Run(s => s.GetAsync(Context, current.Id, ct))).Value!;
            Assert.Equal(winner!.RowVersion, stored.RowVersion);
            Assert.Equal(winner.Revisions.Count, stored.Revisions.Count);
            Assert.Equal(winner.Status, stored.Status);
            Assert.Equal(Future, stored.ValidUntil);
        }, interceptor, mars);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ParallelNewRevisions_HaveOneWinnerAndOnlyConflicts(bool mars) => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var current = await Finalized(world, "PI-1", Future);

        var results = await Task.WhenAll(Enumerable.Range(1, 6).Select(i => Task.Run(
            () => Write(world, "revision", current, 600m + i, Future, ct), ct)));

        Assert.Equal(1, results.Count(result => result.Outcome == ProformaOutcome.Success));
        Assert.Equal(5, results.Count(result => result.Outcome == ProformaOutcome.ConcurrencyConflict));
        Assert.Equal(2, (await world.Run(s => s.GetAsync(Context, current.Id, ct))).Value!.Revisions.Count);
    }, mars: mars);

    [Fact]
    public Task AFinalizeWhoseReadBackFails_IsNotCommitted()
    {
        var interceptor = new BetweenStatements();
        return WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var created = await world.Add("PI-1", Future);
            interceptor.FailTheReadBack = true;

            await Assert.ThrowsAnyAsync<Exception>(() => Write(world, "finalize", created, 500m, Future, ct));

            var stored = (await world.Run(s => s.GetAsync(Context, created.Id, ct))).Value!;
            Assert.Equal("Draft", stored.Status);
            Assert.Equal(created.RowVersion, stored.RowVersion);
        }, interceptor);
    }

    private static async Task<SqlConnection> HoldCaseLock(World world)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = world.Provider.CreateAsyncScope();
        var connection = new SqlConnection(scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database.GetConnectionString()
            ?? throw new InvalidOperationException("No connection string."));
        // The pooled connection string may have lost its password; the test settings still carry it.
        connection.ConnectionString = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = connection.Database,
            Pooling = false,
        }.ConnectionString;
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "EXEC sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Session';";
        command.Parameters.AddWithValue("@resource", $"trade-proforma-cap:{Context.TenantId:N}:{Context.CompanyId:N}:{world.CaseId:N}");
        await command.ExecuteNonQueryAsync(ct);
        return connection;
    }

    [Fact]
    public Task ACaseLockTimeout_IsCapUnavailableAndWritesNothing() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Past);
        await using (await HoldCaseLock(world))
        {
            var results = await Task.WhenAll(
                Task.Run(() => Write(world, "create", created, 500m, Future, ct), ct),
                Task.Run(() => Write(world, "finalize", created, 500m, Past, ct), ct));

            Assert.All(results, result => Assert.Equal(ProformaOutcome.CapUnavailable, result.Outcome));
        }

        var page = (await world.Run(s => s.ListAsync(Context, new(null, null, null, 1, 20), ct))).Value!;
        Assert.Equal("Draft", Assert.Single(page.Items).Status);
    });

    [Fact]
    public Task ACancelledWaitForTheCaseLock_IsNotAnOutcome() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);
        await using var holder = await HoldCaseLock(world);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cancel.CancelAfter(TimeSpan.FromSeconds(2));

        await Assert.ThrowsAnyAsync<Exception>(() => Write(world, "finalize", created, 500m, Future, cancel.Token));
        Assert.True(cancel.IsCancellationRequested);
    });

    // Tehran is UTC+03:30: its midnight is 20:30 UTC.
    private static readonly DateTime BeforeTehranMidnight = new(2026, 12, 4, 20, 29, 0, DateTimeKind.Utc);
    private static readonly DateTime AfterTehranMidnight = new(2026, 12, 4, 20, 31, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("revision")]
    [InlineData("validity")]
    public Task AWaitAcrossTehranMidnight_CountsWithTheNewBusinessDate(string path)
    {
        var interceptor = new BetweenStatements();
        return WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            world.Clock.Value = BeforeTehranMidnight;
            var old = path is "revision" or "validity" ? await Finalized(world, "PI-OLD", Past) : await world.Add("PI-OLD", Past);
            // Current on 4 December, expired once Tehran reaches 5 December (still 4 December in UTC).
            await world.Add("PI-LAST-DAY", new DateOnly(2026, 12, 4));
            Assert.Equal(ProformaOutcome.CapReached, (await Write(world, path, old, 600m, Future, ct)).Outcome);
            interceptor.BeforeLock = () =>
            {
                world.Clock.Value = AfterTehranMidnight;
                return Task.CompletedTask;
            };

            var result = await Write(world, path, old, 600m, Future, ct);

            Assert.Equal(ProformaOutcome.Success, result.Outcome);
        }, interceptor);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("finalize")]
    public Task TheAuditTime_IsTakenAfterTheCaseLock(string path)
    {
        var interceptor = new BetweenStatements();
        return WithWorldAsync(async world =>
        {
            var ct = TestContext.Current.CancellationToken;
            var old = await world.Add("PI-OLD", Past);
            var later = Now.AddMinutes(10);
            interceptor.BeforeLock = () =>
            {
                world.Clock.Value = later;
                return Task.CompletedTask;
            };

            var result = (await Write(world, path, old, 500m, path == "create" ? Future : Past, ct)).Value!;

            Assert.Equal(later, path == "create" ? result.CreatedAtUtc : result.Revisions[0].FinalizedAtUtc);
        }, interceptor);
    }

    [Theory]
    [InlineData("3")]
    [InlineData("-1")]
    [InlineData("Current,Expired")]
    public Task AnUndefinedValidityFilter_IsAValidationError(string validity) => WithWorldAsync(async world =>
    {
        var result = await world.Run(s => s.ListAsync(Context, new(null, null, validity, 1, 20), TestContext.Current.CancellationToken));

        Assert.Equal(ProformaOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("validity", result.Errors!.Keys);
    });

    private static async Task ChangeBaseUnit(World world, string unit)
    {
        await using var scope = world.Provider.CreateAsyncScope();
        var rows = await scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE trade.Products SET BaseUnitCode = {unit} WHERE Id = {world.ProductId}", TestContext.Current.CancellationToken);
        Assert.Equal(1, rows);
    }

    [Fact]
    public Task ADeactivatedProductWithANewBaseUnit_KeepsTheStoredUnitOfTheDraft() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);
        await ChangeBaseUnit(world, "KG");
        await Deactivate(world);

        var edited = await world.Run(s => s.UpdateDraftAsync(Context, created.Id, world.Draft(Future, 600m, created.RowVersion), ct));

        Assert.Equal(ProformaOutcome.Success, edited.Outcome);
        var line = Assert.Single((await world.Run(s => s.GetRevisionAsync(Context, created.Id, 1, ct))).Value!.Revision.Lines);
        Assert.Equal(("TON", "TON", 10m), (line.TradeUnitCode, line.BaseUnitCode, line.BaseQuantity));
    });

    [Fact]
    public Task ANewlyPickedProduct_IsCheckedAgainstItsLiveBaseUnit() => WithWorldAsync(async world =>
    {
        await ChangeBaseUnit(world, "KG");

        var result = await world.Run(s => s.CreateAsync(Context, world.Create("PI-1", Future), TestContext.Current.CancellationToken));

        Assert.Contains("lines[0].unitCode", result.Errors!.Keys);
    });

    [Fact]
    public Task TheIncoterm_IsStoredWithItsCatalogCode() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = (await world.Run(s => s.CreateAsync(Context, world.Create("PI-1", Future) with { IncotermCode = "fob" }, ct))).Value!;
        var finalized = (await world.Run(s => s.FinalizeAsync(Context, created.Id, new(created.RowVersion), ct))).Value!;

        var same = await world.Run(s => s.CreateRevisionAsync(Context, created.Id,
            world.Revision(500m, finalized.RowVersion) with { IncotermCode = "Fob" }, ct));

        Assert.Equal("FOB", (await world.Run(s => s.GetRevisionAsync(Context, created.Id, 1, ct))).Value!.Revision.IncotermCode);
        Assert.Equal(ProformaOutcome.ValidationFailed, same.Outcome);
        Assert.Contains("changeReason", same.Errors!.Keys);
    });

    private static async Task<ProformaDetail> MoveDate(World world, ProformaDetail current, int days)
    {
        var result = await Write(world, "update", current, 500m, Future.AddDays(days), TestContext.Current.CancellationToken);
        Assert.Equal(ProformaOutcome.Success, result.Outcome);
        return result.Value!;
    }

    [Fact]
    public Task ValidityChangesWithTheSameTimestamp_KeepTheirWriteOrder() => WithWorldAsync(async world =>
    {
        var current = await world.Add("PI-1", Future);
        for (var day = 1; day <= 6; day++)
        {
            current = await MoveDate(world, current, day);
        }

        var detail = (await world.Run(s => s.GetAsync(Context, current.Id, TestContext.Current.CancellationToken))).Value!;

        Assert.Equal(Enumerable.Range(1, 6).Select(Future.AddDays), detail.ValidityChanges.Select(c => c.NewValidUntil));
    });

    [Fact]
    public Task TheValiditySequenceMigration_NumbersStoredHistoryInTimeOrder() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var current = await world.Add("PI-1", Future);
        for (var day = 1; day <= 3; day++)
        {
            world.Clock.Value = Now.AddMinutes(day);
            current = await MoveDate(world, current, day);
        }

        await using (var scope = world.Provider.CreateAsyncScope())
        {
            var migrator = scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261208113811_AddProformaValidityChanges", ct);
            await AddCoreCompanyOwnerAsync(scope.ServiceProvider, ct);
            await migrator.MigrateAsync(cancellationToken: ct);
        }

        await using (var scope = world.Provider.CreateAsyncScope())
        {
            var sequences = await scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database
                .SqlQueryRaw<int>("SELECT Sequence AS Value FROM trade.ProformaValidityChanges ORDER BY ChangedAtUtc")
                .ToListAsync(ct);
            Assert.Equal([1, 2, 3], sequences);
        }

        world.Clock.Value = Now;
        await MoveDate(world, current, 4);
        var detail = (await world.Run(s => s.GetAsync(Context, current.Id, ct))).Value!;
        Assert.Equal(Enumerable.Range(1, 4).Select(Future.AddDays), detail.ValidityChanges.Select(c => c.NewValidUntil));
    });

    [Fact]
    public Task AStoredRevisionWithoutLines_IsNotServed() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);
        await using (var scope = world.Provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database
                .ExecuteSqlRawAsync("DELETE FROM trade.ProformaRevisionLines", ct);

        var result = await world.Run(s => s.GetRevisionAsync(Context, created.Id, 1, ct));

        Assert.Equal(ProformaOutcome.NotFound, result.Outcome);
    });

    [Fact]
    public Task AStoredStageAmountThatDisagreesWithThePlan_IsNotServed() => WithWorldAsync(async world =>
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await world.Add("PI-1", Future);
        await using (var scope = world.Provider.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database
                .ExecuteSqlRawAsync("UPDATE trade.ProformaRevisionPaymentStages SET Amount = Amount - 1", ct);

        var result = await world.Run(s => s.GetRevisionAsync(Context, created.Id, 1, ct));

        Assert.NotEqual(ProformaOutcome.Success, result.Outcome);
    });
}
