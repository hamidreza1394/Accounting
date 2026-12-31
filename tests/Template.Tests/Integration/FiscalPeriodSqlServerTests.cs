using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain;
using Infrastructure.FiscalPeriods;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Server.Api;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// The database is shared by the whole collection, so other classes can leave a second active tenant in it.
/// The deployment tenant is therefore configured, as for the other sign-in tests of this collection.
/// </summary>
public sealed class FiscalPeriodFactory : FaranouApplicationFactory
{
    protected override IDictionary<string, string?> Settings => TradeHttp.WithDeploymentTenant(base.Settings);
}

/// <summary>
/// The fiscal period locks, the database triggers and creating/closing a year, against real SQL Server only:
/// none of this exists on the in-memory provider.
/// </summary>
[Collection(TradeHttp.CollectionName)]
public sealed class FiscalPeriodSqlServerTests : IClassFixture<FiscalPeriodFactory>
{
    private const string PreviousMigration = "20261225124524_AddUnitsOfMeasure";

    private static readonly string[] All =
    [
        FiscalPeriodAdministrationEndpoints.ViewPermission,
        FiscalPeriodAdministrationEndpoints.CreatePermission,
        FiscalPeriodAdministrationEndpoints.ClosePermission,
    ];

    private readonly FiscalPeriodFactory factory;

    public FiscalPeriodSqlServerTests(FiscalPeriodFactory factory) => this.factory = factory;

    private sealed record Setup(SeededUser User, SeededCompany Company, Guid TenantId, Guid PeriodId);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void RequireSqlServer()
    {
        if (!IntegrationDatabase.UsesSqlServer
            && Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
        {
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        }

        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
    }

    private async Task<Setup> SeedAsync(params string[] permissions)
    {
        var (user, company, period) = await TradeHttp.SeedAsync(
            factory, FiscalPeriodStatus.Open, permissions.Length == 0 ? All : permissions);
        return new Setup(user, company, TradeHttp.DeploymentTenantId, period);
    }

    private async Task<HttpClient> SignInAsync(Setup setup, Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program>? host = null)
    {
        var client = TradeHttp.Create(host ?? factory, out _);
        await Browser.SignInAsync(client, setup.User);
        return client;
    }

    private static string Url(Guid companyId) => $"/api/v1/admin/companies/{companyId}/fiscal-periods";

    private static Task<HttpResponseMessage> CreateAsync(HttpClient client, Guid companyId, string start, string end) =>
        TradeHttp.SendAsync(client, HttpMethod.Post, Url(companyId), new { title = $"سال {start}", startDate = start, endDate = end });

    private static Task<HttpResponseMessage> CloseAsync(HttpClient client, Guid companyId, Guid periodId) =>
        TradeHttp.SendAsync(client, HttpMethod.Post, $"{Url(companyId)}/{periodId}/close");

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static async Task RefusedAsync(HttpResponseMessage response, HttpStatusCode status, string? code = null)
    {
        var text = await response.Content.ReadAsStringAsync(Token);
        Assert.True(response.StatusCode == status, $"{(int)response.StatusCode}: {text}");
        if (code is not null)
        {
            Assert.Contains(code, text, StringComparison.Ordinal);
        }
    }

    /// <summary>Returns once another session waits for a lock that this open transaction holds.</summary>
    internal static async Task UntilBlockedByAsync(FaranouApplicationFactory factory, Data.DatabaseContext holder)
    {
        var session = await holder.Database.SqlQueryRaw<short>("SELECT @@SPID AS [Value]").SingleAsync(Token);
        var watch = Stopwatch.StartNew();
        while (await factory.WithDatabaseAsync(database => database.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM sys.dm_exec_requests WHERE blocking_session_id = {session}")
            .SingleAsync(Token)) == 0)
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(12), "nothing waited for the lock");
            await Task.Delay(100, Token);
        }
    }

    private Task<FiscalPeriodStatus> StatusAsync(Guid periodId) => factory.WithDatabaseAsync(database =>
        database.FiscalPeriods.AsNoTracking().Where(x => x.Id == periodId).Select(x => x.Status).SingleAsync());

    private static InventoryCodingSettings Settings(Setup setup, Guid periodId) => new()
    {
        TenantId = setup.TenantId,
        CompanyId = setup.Company.Id,
        FiscalPeriodId = periodId,
        CreatedAtUtc = DateTime.UtcNow,
        CreatedByUserId = setup.User.Id,
        UpdatedAtUtc = DateTime.UtcNow,
        UpdatedByUserId = setup.User.Id,
    };

    private Task<Guid> AddSettingsAsync(Setup setup, Guid periodId) => factory.WithDatabaseAsync(async database =>
    {
        var settings = Settings(setup, periodId);
        database.InventoryCodingSettings.Add(settings);
        await database.SaveChangesAsync();
        return settings.Id;
    });

    /// <summary>The settings rows of one period of the setup company, with their layers.</summary>
    private Task<List<InventoryCodingSettings>> SettingsOfAsync(Setup setup, Guid periodId) =>
        factory.WithDatabaseAsync(database => database.InventoryCodingSettings.AsNoTracking()
            .Include(x => x.Layers)
            .Where(x => x.CompanyId == setup.Company.Id && x.FiscalPeriodId == periodId)
            .ToListAsync());

    /// <summary>Flips the status the way the application must: under the exclusive locks.</summary>
    private static async Task SetStatusAsync(
        Data.DatabaseContext database, Guid companyId, Guid periodId, FiscalPeriodStatus status)
    {
        await FiscalPeriodLock.LockCompanyAsync(database, companyId, Token);
        await FiscalPeriodLock.LockPeriodsAsync(database, [periodId], Token);
        await database.FiscalPeriods.Where(x => x.Id == periodId)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, status), Token);
    }

    /// <summary>Runs one guarded UPDATE of a year inside the exclusive locks it needs, and commits it.</summary>
    private Task WithLockAsync(Setup setup, string sql, params object[] arguments) => factory.WithDatabaseAsync(async database =>
    {
        await using var transaction = await database.Database.BeginTransactionAsync(Token);
        await FiscalPeriodLock.LockCompanyAsync(database, setup.Company.Id, Token);
        await FiscalPeriodLock.LockPeriodsAsync(database, [setup.PeriodId], Token);
        await database.Database.ExecuteSqlRawAsync(sql, arguments, Token);
        await transaction.CommitAsync(Token);
    });

    /// <summary>
    /// Runs one guarded UPDATE of a year the way a writer outside this system behaves: in a transaction of its own
    /// and without the locks. The transaction is required, because APPLOCK_MODE('Transaction') outside one raises
    /// 3918, which the guard reports as 51413 as well: a lock-free change fails closed either way.
    /// </summary>
    private Task WithoutLockAsync(string sql, params object[] arguments) => factory.WithDatabaseAsync(async database =>
    {
        await using var transaction = await database.Database.BeginTransactionAsync(Token);
        await database.Database.ExecuteSqlRawAsync(sql, arguments, Token);
        await transaction.CommitAsync(Token);
    });

    private static async Task<int> SqlErrorAsync(Func<Task> action)
    {
        var exception = await Assert.ThrowsAnyAsync<Exception>(action);
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sql)
            {
                return sql.Number;
            }
        }

        throw new Xunit.Sdk.XunitException($"No SqlException: {exception}");
    }

    [Fact]
    public async Task ClosingWaitsForAWriterThatIsAlreadyInside_ThenCloses()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        using var scope = factory.Services.CreateScope();
        var writer = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
        // Read committed and no row written: the writer holds nothing but the two application locks.
        await using var transaction = await writer.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, Token);
        await FiscalPeriodLock.EnterWriteAsync(writer, setup.Company.Id, setup.PeriodId, Token);

        var close = CloseAsync(client, setup.Company.Id, setup.PeriodId);
        await UntilBlockedByAsync(factory, writer);
        Assert.False(close.IsCompleted, "close did not wait for the writer");

        await transaction.CommitAsync(Token);
        await ReadAsync(await close);
        Assert.Equal(FiscalPeriodStatus.Closed, await StatusAsync(setup.PeriodId));
    }

    [Fact]
    public async Task AWriterThatStartsDuringAClose_WaitsAndIsThenRefused()
    {
        RequireSqlServer();
        var setup = await SeedAsync();

        using var closerScope = factory.Services.CreateScope();
        var closer = closerScope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
        await using var closing = await closer.Database.BeginTransactionAsync(Token);
        await FiscalPeriodLock.LockCompanyAsync(closer, setup.Company.Id, Token);
        await FiscalPeriodLock.LockPeriodsAsync(closer, [setup.PeriodId], Token);

        using var writerScope = factory.Services.CreateScope();
        var writer = writerScope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
        await using var writing = await writer.Database.BeginTransactionAsync(IsolationLevel.Serializable, Token);
        var enter = FiscalPeriodLock.EnterWriteAsync(writer, setup.Company.Id, setup.PeriodId, Token);
        await UntilBlockedByAsync(factory, closer);
        Assert.False(enter.IsCompleted, "the writer did not wait for the close");

        await closer.FiscalPeriods.Where(x => x.Id == setup.PeriodId)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, FiscalPeriodStatus.Closed), Token);
        await closing.CommitAsync(Token);
        await Assert.ThrowsAsync<FiscalPeriodNotOpenException>(() => enter);
    }

    [Fact]
    public async Task ADirectStatusUpdateWithoutTheLock_IsRefusedAtOnce()
    {
        RequireSqlServer();
        var setup = await SeedAsync();

        var error = await SqlErrorAsync(() => factory.WithDatabaseAsync(database => database.FiscalPeriods
            .Where(x => x.Id == setup.PeriodId)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Status, FiscalPeriodStatus.Closed), Token)));

        Assert.Equal(FiscalPeriodLock.StatusWithoutLockError, error);
        Assert.Equal(FiscalPeriodStatus.Open, await StatusAsync(setup.PeriodId));
    }

    [Fact]
    public async Task ADirectWriteWhileAPeriodIsBeingClosed_IsRefusedWithoutWaiting()
    {
        RequireSqlServer();
        var setup = await SeedAsync();

        using var scope = factory.Services.CreateScope();
        var closer = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
        await using var closing = await closer.Database.BeginTransactionAsync(Token);
        await FiscalPeriodLock.LockCompanyAsync(closer, setup.Company.Id, Token);
        await FiscalPeriodLock.LockPeriodsAsync(closer, [setup.PeriodId], Token);

        var watch = Stopwatch.StartNew();
        Assert.Equal(FiscalPeriodLock.BusyError, await SqlErrorAsync(() => AddSettingsAsync(setup, setup.PeriodId)));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"the trigger waited {watch.Elapsed}");
    }

    [Fact]
    public async Task TheDatabaseRefusesEveryChangeOfAClosedPeriodsData()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        var settingsId = await AddSettingsAsync(setup, setup.PeriodId);
        await factory.WithDatabaseAsync(async database =>
        {
            await using var transaction = await database.Database.BeginTransactionAsync(Token);
            await SetStatusAsync(database, setup.Company.Id, setup.PeriodId, FiscalPeriodStatus.Closed);
            await transaction.CommitAsync(Token);
        });

        Assert.Equal(FiscalPeriodLock.NotOpenError, await SqlErrorAsync(() => factory.WithDatabaseAsync(database =>
            database.InventoryCodingSettings.Where(x => x.Id == settingsId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow), Token))));
        Assert.Equal(FiscalPeriodLock.NotOpenError, await SqlErrorAsync(() => factory.WithDatabaseAsync(database =>
            database.InventoryCodingSettings.Where(x => x.Id == settingsId).ExecuteDeleteAsync(Token))));
        Assert.Equal(FiscalPeriodLock.NotOpenError, await SqlErrorAsync(() => factory.WithDatabaseAsync(async database =>
        {
            database.Set<InventoryCodingLayer>().Add(new InventoryCodingLayer
            {
                TenantId = setup.TenantId,
                CompanyId = setup.Company.Id,
                SettingsId = settingsId,
                Title = "لایه",
            });
            await database.SaveChangesAsync();
        })));
    }

    [Fact]
    public async Task ARowCannotBeMovedToAnotherPeriod()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        var other = await factory.WithDatabaseAsync(database => TestData.AddFiscalPeriodAsync(
            database, setup.Company, "next", new DateOnly(2030, 1, 1), new DateOnly(2030, 12, 31)));
        var settingsId = await AddSettingsAsync(setup, setup.PeriodId);

        Assert.Equal(FiscalPeriodLock.MovedPeriodError, await SqlErrorAsync(() => factory.WithDatabaseAsync(database =>
            database.InventoryCodingSettings.Where(x => x.Id == settingsId)
                .ExecuteUpdateAsync(set => set.SetProperty(x => x.FiscalPeriodId, other), Token))));
    }

    [Fact]
    public async Task ManyWritersAndClosesAtOnce_NeverDeadlock()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        var periods = new List<Guid> { setup.PeriodId };
        for (var year = 2030; year < 2036; year++)
        {
            periods.Add(await factory.WithDatabaseAsync(database => TestData.AddFiscalPeriodAsync(
                database, setup.Company, $"{year}", new DateOnly(year, 1, 1), new DateOnly(year, 12, 31))));
        }

        var settings = new Dictionary<Guid, Guid>();
        foreach (var period in periods)
        {
            settings[period] = await AddSettingsAsync(setup, period);
        }

        var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var written = 0;
        var refused = 0;

        async Task WriteAsync(int worker)
        {
            for (var round = 0; round < 40; round++)
            {
                var period = periods[(worker + round) % periods.Count];
                try
                {
                    await factory.WithDatabaseAsync(async database =>
                    {
                        await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, Token);
                        await FiscalPeriodLock.EnterWriteAsync(database, setup.Company.Id, period, Token);
                        await database.InventoryCodingSettings.Where(x => x.Id == settings[period])
                            .ExecuteUpdateAsync(set => set.SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow), Token);
                        await transaction.CommitAsync(Token);
                    });
                    Interlocked.Increment(ref written);
                }
                catch (FiscalPeriodNotOpenException)
                {
                    Interlocked.Increment(ref refused);
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }
        }

        async Task CloseEachAsync()
        {
            foreach (var period in periods)
            {
                await Task.Delay(50, Token);
                try
                {
                    await factory.WithDatabaseAsync(async database =>
                    {
                        await using var transaction = await database.Database.BeginTransactionAsync(Token);
                        await FiscalPeriodLock.LockCompanyAsync(database, setup.Company.Id, Token);
                        await FiscalPeriodLock.LockPeriodsAsync(database, periods, Token);
                        await database.InventoryCodingSettings.Where(x => x.Id == settings[period])
                            .ExecuteUpdateAsync(set => set.SetProperty(x => x.UpdatedAtUtc, DateTime.UtcNow), Token);
                        await database.FiscalPeriods.Where(x => x.Id == period).ExecuteUpdateAsync(
                            set => set.SetProperty(x => x.Status, FiscalPeriodStatus.Closed), Token);
                        await transaction.CommitAsync(Token);
                    });
                }
                catch (Exception exception)
                {
                    errors.Add(exception);
                }
            }
        }

        await Task.WhenAll([.. Enumerable.Range(0, 8).Select(WriteAsync), CloseEachAsync()]);

        // A deadlock (1205) or a lock timeout would both show up here.
        Assert.Empty(errors);
        Assert.Equal(8 * 40, written + refused);
        foreach (var period in periods)
        {
            Assert.Equal(FiscalPeriodStatus.Closed, await StatusAsync(period));
        }
    }

    [Fact]
    public async Task ANewYearGetsItsOwnCopy_AndTheOldYearStaysAsItWas()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        var settingsId = await AddSettingsAsync(setup, setup.PeriodId);
        await factory.WithDatabaseAsync(async database =>
        {
            database.Set<InventoryCodingLayer>().Add(new InventoryCodingLayer
            {
                TenantId = setup.TenantId,
                CompanyId = setup.Company.Id,
                SettingsId = settingsId,
                Title = "گروه",
            });
            await database.SaveChangesAsync();
        });
        using var client = await SignInAsync(setup);

        var created = await ReadAsync(await CreateAsync(client, setup.Company.Id, "2027-03-21", "2028-03-20"));
        var newId = created.GetProperty("id").GetGuid();
        await ReadAsync(await CloseAsync(client, setup.Company.Id, setup.PeriodId));

        var layers = await factory.WithDatabaseAsync(database => database.InventoryCodingSettings.AsNoTracking()
            .Where(x => x.CompanyId == setup.Company.Id)
            .SelectMany(x => x.Layers, (x, layer) => new { x.FiscalPeriodId, layer.Id, layer.StableKey, layer.Title })
            .ToListAsync());
        var old = Assert.Single(layers, x => x.FiscalPeriodId == setup.PeriodId);
        var copy = Assert.Single(layers, x => x.FiscalPeriodId == newId);
        Assert.NotEqual(old.Id, copy.Id);
        Assert.Equal(old.StableKey, copy.StableKey);

        await factory.WithDatabaseAsync(database => database.Set<InventoryCodingLayer>().Where(x => x.Id == copy.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Title, "تغییر سال جدید"), Token));
        Assert.Equal("گروه", await factory.WithDatabaseAsync(database =>
            database.Set<InventoryCodingLayer>().AsNoTracking().Where(x => x.Id == old.Id).Select(x => x.Title).SingleAsync()));
        var audits = await factory.WithDatabaseAsync(database => database.SecurityAuditEvents.AsNoTracking()
            .Where(x => x.CompanyId == setup.Company.Id && x.EntityType == nameof(FiscalPeriod))
            .Select(x => x.EventType).ToListAsync());
        Assert.Equal(["FiscalPeriodClosed", "FiscalPeriodCreated"], audits.Order());
    }

    [Fact]
    public async Task OverlapsClosedPeriodsMissingPermissionAndOtherCompaniesAreRefused()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        var stranger = await SeedAsync();
        var viewer = await SeedAsync(FiscalPeriodAdministrationEndpoints.ViewPermission);
        using var client = await SignInAsync(setup);
        using var viewerClient = await SignInAsync(viewer);

        await RefusedAsync(await CreateAsync(client, setup.Company.Id, "2000-01-01", "2000-12-31"),
            HttpStatusCode.Conflict, "fiscal_period_overlap");
        await RefusedAsync(await CreateAsync(client, setup.Company.Id, "2041-01-01", "2040-01-01"),
            HttpStatusCode.BadRequest, "fiscal_period_invalid");
        await RefusedAsync(await CreateAsync(viewerClient, viewer.Company.Id, "2027-03-21", "2028-03-20"),
            HttpStatusCode.Forbidden, "permission_denied");
        await RefusedAsync(await CloseAsync(viewerClient, viewer.Company.Id, viewer.PeriodId),
            HttpStatusCode.Forbidden, "permission_denied");
        await RefusedAsync(await CloseAsync(client, stranger.Company.Id, stranger.PeriodId), HttpStatusCode.NotFound);
        await RefusedAsync(await CloseAsync(client, setup.Company.Id, stranger.PeriodId), HttpStatusCode.NotFound);
        await ReadAsync(await CloseAsync(client, setup.Company.Id, setup.PeriodId));
        await RefusedAsync(await CloseAsync(client, setup.Company.Id, setup.PeriodId),
            HttpStatusCode.Conflict, "fiscal_period_not_open");
        Assert.Equal(FiscalPeriodStatus.Open, await StatusAsync(stranger.PeriodId));
        Assert.Equal(FiscalPeriodStatus.Open, await StatusAsync(viewer.PeriodId));
    }

    [Fact]
    public async Task EveryGuardedTableRefusesADeleteInAClosedPeriod()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        var settingsId = await AddSettingsAsync(setup, setup.PeriodId);
        var rows = await factory.WithDatabaseAsync(async database =>
        {
            var tenant = setup.TenantId;
            var company = setup.Company.Id;
            var attribute = new InventoryAttributeDefinition { TenantId = tenant, CompanyId = company, SettingsId = settingsId, Title = "ویژگی" };
            var value = new InventoryAttributeValue { TenantId = tenant, CompanyId = company, Definition = attribute, Title = "مقدار", Code = "1" };
            var level = new InventoryAttributeTreeLevel { TenantId = tenant, CompanyId = company, Definition = attribute, Title = "سطح" };
            var (unit, version) = Unit(setup, setup.PeriodId, 1, removed: false);
            var note = new UnitOfMeasureNote { TenantId = tenant, CompanyId = company, UnitOfMeasureVersionId = version.Id, Title = "یادداشت", Text = "متن" };
            var message = new UnitOfMeasureMessage { TenantId = tenant, CompanyId = company, UnitOfMeasureVersionId = version.Id, Text = "پیام" };
            var attachment = new UnitOfMeasureAttachment { TenantId = tenant, CompanyId = company, UnitOfMeasureVersionId = version.Id, FileName = "a.txt" };
            var upload = new UnitOfMeasureUpload { TenantId = tenant, CompanyId = company, UnitOfMeasureVersionId = version.Id };
            database.AddRange(attribute, value, level, unit);
            await database.SaveChangesAsync();
            database.AddRange(version);
            await database.SaveChangesAsync();
            note.UnitOfMeasureVersionId = message.UnitOfMeasureVersionId = version.Id;
            attachment.UnitOfMeasureVersionId = upload.UnitOfMeasureVersionId = version.Id;
            var group = new InventoryGoodsGroup { TenantId = tenant, CompanyId = company, FiscalPeriodId = setup.PeriodId, StableKey = Guid.NewGuid(), Code = "01", CodeKey = "01", Title = "گروه", NormalizedTitle = "گروه" };
            var item = new InventoryGoodsItem { TenantId = tenant, CompanyId = company, FiscalPeriodId = setup.PeriodId, StableKey = Guid.NewGuid(), GroupKey = group.StableKey, Serial = "1", SerialKey = "1", Title = "کالا", NormalizedTitle = "کالا" };
            database.AddRange(note, message, attachment, upload, group, item);
            await database.SaveChangesAsync();
            // Children first, so no cascade or reference hides which trigger answered.
            return new (string Table, Guid Id)[]
            {
                ("InventoryAttributeValues", value.Id),
                ("InventoryAttributeTreeLevels", level.Id),
                ("InventoryItemAttributes", attribute.Id),
                ("UnitOfMeasureNotes", note.Id),
                ("UnitOfMeasureMessages", message.Id),
                ("UnitOfMeasureAttachments", attachment.Id),
                ("UnitOfMeasureUploads", upload.Id),
                ("UnitOfMeasureVersions", version.Id),
                ("InventoryGoodsGroups", group.Id),
                ("InventoryGoodsItems", item.Id),
                ("InventoryCodingSettings", settingsId),
            };
        });
        await factory.WithDatabaseAsync(async database =>
        {
            await using var transaction = await database.Database.BeginTransactionAsync(Token);
            await SetStatusAsync(database, setup.Company.Id, setup.PeriodId, FiscalPeriodStatus.Closed);
            await transaction.CommitAsync(Token);
        });

        foreach (var (table, id) in rows)
        {
            var error = await SqlErrorAsync(() => factory.WithDatabaseAsync(database =>
                database.Database.ExecuteSqlRawAsync($"DELETE FROM [{table}] WHERE [Id] = {{0}}", [id], Token)));
            Assert.True(error == FiscalPeriodLock.NotOpenError, $"{table}: {error}");
        }
    }

    [Fact]
    public async Task ANewYearKeepsARemovedUnitRemoved_AndLeavesNotesBehind()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        var (kept, keptVersion) = Unit(setup, setup.PeriodId, 1, removed: false);
        var (gone, goneVersion) = Unit(setup, setup.PeriodId, 2, removed: true);
        await factory.WithDatabaseAsync(async database =>
        {
            database.AddRange(kept, gone);
            await database.SaveChangesAsync();
            database.AddRange(keptVersion, goneVersion);
            await database.SaveChangesAsync();
            database.Add(new UnitOfMeasureNote
            {
                TenantId = setup.TenantId,
                CompanyId = setup.Company.Id,
                UnitOfMeasureVersionId = keptVersion.Id,
                Title = "یادداشت",
                Text = "متن",
            });
            await database.SaveChangesAsync();
        });
        using var client = await SignInAsync(setup);

        var newId = (await ReadAsync(await CreateAsync(client, setup.Company.Id, "2027-03-21", "2028-03-20")))
            .GetProperty("id").GetGuid();

        var versions = await factory.WithDatabaseAsync(database => database.UnitOfMeasureVersions.AsNoTracking()
            .Where(x => x.FiscalPeriodId == newId).ToListAsync());
        Assert.False(Assert.Single(versions, x => x.UnitOfMeasureId == kept.Id).IsRemoved);
        Assert.True(Assert.Single(versions, x => x.UnitOfMeasureId == gone.Id).IsRemoved);
        var ids = versions.Select(x => x.Id).ToList();
        Assert.False(await factory.WithDatabaseAsync(database =>
            database.UnitOfMeasureNotes.AnyAsync(x => ids.Contains(x.UnitOfMeasureVersionId))));
    }

    [Fact]
    public async Task AYearThatIsTooLong_OrARequestWithoutTheAntiforgeryToken_ChangesNothing()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        await RefusedAsync(await CreateAsync(client, setup.Company.Id, "2040-01-01", "2140-12-31"),
            HttpStatusCode.BadRequest, "fiscal_period_too_long");
        await RefusedAsync(await client.PostAsJsonAsync($"{Url(setup.Company.Id)}/{setup.PeriodId}/close", new { }, Token),
            HttpStatusCode.BadRequest, "antiforgery_invalid");

        Assert.Equal(FiscalPeriodStatus.Open, await StatusAsync(setup.PeriodId));
        Assert.Equal(1, await factory.WithDatabaseAsync(database =>
            database.FiscalPeriods.CountAsync(x => x.CompanyId == setup.Company.Id)));
    }

    private static (UnitOfMeasure Unit, UnitOfMeasureVersion Version) Unit(Setup setup, Guid periodId, int code, bool removed)
    {
        var unit = new UnitOfMeasure { TenantId = setup.TenantId, CompanyId = setup.Company.Id, CreatedAtUtc = DateTime.UtcNow };
        var version = new UnitOfMeasureVersion
        {
            TenantId = setup.TenantId,
            CompanyId = setup.Company.Id,
            FiscalPeriodId = periodId,
            UnitOfMeasureId = unit.Id,
            Code = code,
            Name = $"واحد {code}",
            NormalizedName = $"واحد {code}",
            ShortName = $"و{code}",
            IsRemoved = removed,
            CreatedAtUtc = DateTime.UtcNow,
            UpdatedAtUtc = DateTime.UtcNow,
        };
        return (unit, version);
    }

    private sealed class FailOnAudit : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) =>
            eventData.Context!.ChangeTracker.Entries<SecurityAuditEvent>().Any(x => x.Entity.EntityType == nameof(FiscalPeriod))
                ? throw new InvalidOperationException("injected failure")
                : ValueTask.FromResult(result);
    }

    [Fact]
    public async Task ALaterYearCannotCloseWhileAnEarlierOneIsOpen()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var later = (await ReadAsync(await CreateAsync(client, setup.Company.Id, "2027-03-21", "2028-03-20")))
            .GetProperty("id").GetGuid();

        await RefusedAsync(await CloseAsync(client, setup.Company.Id, later),
            HttpStatusCode.Conflict, "fiscal_period_earlier_open");

        Assert.Equal(FiscalPeriodStatus.Open, await StatusAsync(later));
        await ReadAsync(await CloseAsync(client, setup.Company.Id, setup.PeriodId));
        await ReadAsync(await CloseAsync(client, setup.Company.Id, later));
    }

    [Fact]
    public async Task TheIdOfAYearCannotBeRewritten()
    {
        RequireSqlServer();
        var setup = await SeedAsync();

        Assert.Equal(FiscalPeriodLock.MovedPeriodError, await SqlErrorAsync(() => factory.WithDatabaseAsync(database =>
            database.Database.ExecuteSqlRawAsync(
                "UPDATE [FiscalPeriods] SET [Id] = NEWID(), [Status] = 2 WHERE [Id] = {0}", [setup.PeriodId], Token))));
        Assert.Equal(FiscalPeriodStatus.Open, await StatusAsync(setup.PeriodId));
    }

    [Fact]
    public async Task AFailureAtTheLastStep_LeavesNoYearAndNoCopyBehind()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        await AddSettingsAsync(setup, setup.PeriodId);
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
            services.AddDbContext<Data.DatabaseContext>(options => options.AddInterceptors(new FailOnAudit()))));
        using var client = await SignInAsync(setup, host);

        var create = await CreateAsync(client, setup.Company.Id, "2027-03-21", "2028-03-20");
        var close = await CloseAsync(client, setup.Company.Id, setup.PeriodId);

        Assert.Equal(HttpStatusCode.InternalServerError, create.StatusCode);
        Assert.Equal(HttpStatusCode.InternalServerError, close.StatusCode);
        Assert.Equal(1, await factory.WithDatabaseAsync(database =>
            database.FiscalPeriods.CountAsync(x => x.CompanyId == setup.Company.Id)));
        Assert.Equal(1, await factory.WithDatabaseAsync(database =>
            database.InventoryCodingSettings.CountAsync(x => x.CompanyId == setup.Company.Id)));
        Assert.Equal(FiscalPeriodStatus.Open, await StatusAsync(setup.PeriodId));
    }

    [Fact]
    public async Task ANewYearStartsTheDayAfterTheLastOne_LeapDayIncluded()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        // The seeded year ends on 2027-03-20. There is no edit and no delete of a year, so a skipped day could never
        // be covered later: the calendar may only continue where it stopped.
        await RefusedAsync(await CreateAsync(client, setup.Company.Id, "2027-03-22", "2028-02-28"),
            HttpStatusCode.Conflict, "fiscal_period_gap");
        await RefusedAsync(await CreateAsync(client, setup.Company.Id, "2028-03-01", "2029-02-28"),
            HttpStatusCode.Conflict, "fiscal_period_gap");

        await ReadAsync(await CreateAsync(client, setup.Company.Id, "2027-03-21", "2028-02-28"));
        // 2028 is a leap year: the day after 2028-02-28 is 2028-02-29, and a year may end on it.
        await ReadAsync(await CreateAsync(client, setup.Company.Id, "2028-02-29", "2028-12-31"));
        await RefusedAsync(await CreateAsync(client, setup.Company.Id, "2029-01-02", "2029-12-31"),
            HttpStatusCode.Conflict, "fiscal_period_gap");
        await ReadAsync(await CreateAsync(client, setup.Company.Id, "2029-01-01", "2029-12-31"));

        var periods = (await ReadAsync(await client.GetAsync(Url(setup.Company.Id), Token)))
            .GetProperty("periods").EnumerateArray()
            .Select(x => $"{x.GetProperty("startDate").GetString()}..{x.GetProperty("endDate").GetString()}")
            .Order(StringComparer.Ordinal)
            .ToList();
        Assert.Equal(
            [
                "2026-03-21..2027-03-20",
                "2027-03-21..2028-02-28",
                "2028-02-29..2028-12-31",
                "2029-01-01..2029-12-31",
            ],
            periods);
    }

    [Fact]
    public async Task TheOwnershipOfAYearCannotChangeWithoutItsLock_ButTheD092ManifestFillsAnEmptyTenant()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        // A second company of the same tenant, so the foreign key of the CompanyId change is satisfiable and only
        // the guard can refuse it. A second *tenant* is deliberately not created here: this class signs in through
        // the base host, which may only sign in while the database holds one tenant (D-118), and a second tenant
        // would fail every later sign-in of the collection.
        var stranger = await TradeHttp.AddTenantCompanyAsync(factory, TestData.Unique("other-"), setup.TenantId);
        Task<(Guid? Tenant, Guid Company)> StateAsync() => factory.WithDatabaseAsync(async database =>
        {
            var period = await database.FiscalPeriods.AsNoTracking()
                .Where(x => x.Id == setup.PeriodId).Select(x => new { x.TenantId, x.CompanyId }).SingleAsync();
            return (period.TenantId, period.CompanyId);
        });

        // D-092 fills a company before its years, so the tenant the trigger compares with is the tenant of the
        // company itself. The model stamps the year from the same column.
        var owner = await factory.WithDatabaseAsync(database => database.Database
            .SqlQueryRaw<Guid?>("SELECT [TenantId] AS [Value] FROM [Companies] WHERE [Id] = {0}", setup.Company.Id)
            .SingleAsync(Token));
        Assert.NotNull(owner);

        // A year from before the backfill (D-092) has no tenant at all. Taking the tenant away is an ownership
        // change as well, so it needs the lock.
        await WithLockAsync(setup, "UPDATE [FiscalPeriods] SET [TenantId] = NULL WHERE [Id] = {0}", setup.PeriodId);
        var empty = await StateAsync();
        Assert.Null(empty.Tenant);
        Assert.Equal(setup.Company.Id, empty.Company);

        // D-092: the operator manifest fills a year that has no tenant yet with the tenant of its own company.
        // It runs in its own transaction and without these locks, exactly like its SaveChanges does.
        await WithoutLockAsync("UPDATE [FiscalPeriods] SET [TenantId] = {0} WHERE [Id] = {1}", owner, setup.PeriodId);
        var filled = await StateAsync();
        Assert.Equal(owner, filled.Tenant);
        Assert.Equal(setup.Company.Id, filled.Company);

        // Anything else is an ownership change: it needs the exclusive lock, like a status or a date change.
        Assert.Equal(FiscalPeriodLock.StatusWithoutLockError, await SqlErrorAsync(() =>
            WithoutLockAsync("UPDATE [FiscalPeriods] SET [TenantId] = NULL WHERE [Id] = {0}", setup.PeriodId)));
        Assert.Equal(FiscalPeriodLock.StatusWithoutLockError, await SqlErrorAsync(() =>
            WithoutLockAsync("UPDATE [FiscalPeriods] SET [CompanyId] = {0} WHERE [Id] = {1}", stranger.Id, setup.PeriodId)));
        var unchanged = await StateAsync();
        Assert.Equal(owner, unchanged.Tenant);
        Assert.Equal(setup.Company.Id, unchanged.Company);

        // With the lock held the same change goes through: the guard orders the change, it does not forbid it.
        await WithLockAsync(setup, "UPDATE [FiscalPeriods] SET [TenantId] = NULL WHERE [Id] = {0}", setup.PeriodId);
        Assert.Null((await StateAsync()).Tenant);
    }

    [Fact]
    public async Task AYearClosedWithoutItsOwnSettings_KeepsTheCopyItInherited()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        // The first year has no settings of its own yet, so the new year starts without a copy of them.
        var newId = (await ReadAsync(await CreateAsync(client, setup.Company.Id, "2027-03-21", "2028-03-20")))
            .GetProperty("id").GetGuid();
        Assert.Empty(await SettingsOfAsync(setup, newId));

        // Settings saved for the first year while it is still open are what the second year shows by inheritance.
        var sourceId = await AddSettingsAsync(setup, setup.PeriodId);
        await factory.WithDatabaseAsync(async database =>
        {
            database.Set<InventoryCodingLayer>().Add(new InventoryCodingLayer
            {
                TenantId = setup.TenantId,
                CompanyId = setup.Company.Id,
                SettingsId = sourceId,
                Title = "گروه",
            });
            await database.SaveChangesAsync();
        });

        await ReadAsync(await CloseAsync(client, setup.Company.Id, setup.PeriodId));
        await ReadAsync(await CloseAsync(client, setup.Company.Id, newId));

        // Closing wrote what the second year showed as its own data, so the closed year no longer depends on anything.
        var copy = Assert.Single(await SettingsOfAsync(setup, newId));
        Assert.Equal("گروه", Assert.Single(copy.Layers).Title);

        // The first year keeps exactly what it had, and the two rows are independent.
        var source = Assert.Single(await SettingsOfAsync(setup, setup.PeriodId));
        Assert.Equal("گروه", Assert.Single(source.Layers).Title);
        Assert.NotEqual(Assert.Single(source.Layers).Id, Assert.Single(copy.Layers).Id);
    }

    [Fact]
    public async Task TheFirstYearWithoutAnySettingsClosesWithoutInventingOne()
    {
        RequireSqlServer();
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);

        await ReadAsync(await CloseAsync(client, setup.Company.Id, setup.PeriodId));

        Assert.Equal(FiscalPeriodStatus.Closed, await StatusAsync(setup.PeriodId));
        // Nothing was shown by inheritance, so nothing is frozen; the page still answers with the defaults.
        Assert.Empty(await SettingsOfAsync(setup, setup.PeriodId));
    }

    [Fact]
    public async Task TheMigrationAddsTheTriggersAndRemovesThemAgain()
    {
        RequireSqlServer();
        var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString);
        // The suffix is never cut: the database deleted at the end must not be the shared one.
        var name = builder.InitialCatalog;
        builder.InitialCatalog = $"{name[..Math.Min(name.Length, 60)]}_mig{Guid.NewGuid():N}";
        Assert.NotEqual(name, builder.InitialCatalog, StringComparer.OrdinalIgnoreCase);
        var options = new DbContextOptionsBuilder<Data.DatabaseContext>().UseSqlServer(builder.ConnectionString).Options;
        await using var context = new Data.DatabaseContext(options);
        try
        {
            var migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();
            async Task<int> TriggersAsync() => await context.Database
                .SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.triggers WHERE [name] LIKE 'TR[_]%'")
                .SingleAsync(Token);

            await migrator.MigrateAsync(cancellationToken: Token);
            Assert.Equal(19, await TriggersAsync());
            await migrator.MigrateAsync(PreviousMigration, Token);
            Assert.Equal(0, await TriggersAsync());
            await migrator.MigrateAsync(cancellationToken: Token);
            Assert.Equal(19, await TriggersAsync());
        }
        finally
        {
            await context.Database.EnsureDeletedAsync(Token);
        }
    }
}
