using System.Globalization;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Profiles;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// S3-1/S3-2 persistence on real SQL Server (owner mission 2026-12-04, PR-1): publish and read business
/// profile versions (immutability of published versions included), store an ImportCase with its item
/// history, keep removed line numbers, keep the agreed product snapshots when the master product changes,
/// freeze the goods after an order registration, resolve concurrent writers through the root row version,
/// keep the append-only history insert-only, and refuse every cross-company and cross-tenant path.
/// <para>
/// "Invalid company/tenant" at this layer means the resolved pair of the server-side context: a query or
/// write with the pair of another company or tenant never sees or touches data (the user permission and
/// module-entitlement checks live above the stores and arrive with the API slice).
/// </para>
/// </summary>
public sealed class TradeS3PersistenceSqlServerTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly Guid CompanyId = Guid.NewGuid();
    private static readonly Guid ActorId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 4, 9, 0, 0, DateTimeKind.Utc);

    private static bool SqlServerAvailable()
    {
        if (IntegrationDatabase.UsesSqlServer)
            return true;
        if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
            throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
        return false;
    }

    private static string ConnectionFor(string databaseName) =>
        new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = databaseName,
        }.ConnectionString;

    private static async Task WithDatabaseAsync(Func<IServiceProvider, CancellationToken, Task> body)
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        var cancellationToken = TestContext.Current.CancellationToken;
        var name = "FaranouTests_TradeS3_" + Guid.NewGuid().ToString("N")[..12];
        var services = new ServiceCollection();
        services.AddTradePersistence(ConnectionFor(name));
        await using var provider = services.BuildServiceProvider();
        try
        {
            await using (var scope = provider.CreateAsyncScope())
            {
                await scope.ServiceProvider.GetRequiredService<TradeDbContext>().Database.MigrateAsync(cancellationToken);
            }

            await body(provider, cancellationToken);
        }
        finally
        {
            await using var cleanup = provider.CreateAsyncScope();
            await cleanup.ServiceProvider.GetRequiredService<TradeDbContext>().Database.EnsureDeletedAsync(cancellationToken);
        }
    }

    private static TradeBusinessProfile Profile(Guid tenant, Guid company, int version, int maxItems = 5) =>
        TradeBusinessProfile.TryCreate(
            tenant, company, version, maxItems, maxItems, 1, allowProformaSellerChange: true, 1,
            out var profile, out _) ? profile! : throw new InvalidOperationException();

    private static CompanyIncotermPolicy Incoterms(params string[] codes) =>
        CompanyIncotermPolicy.TryCreate(codes, out var policy, out _) ? policy! : throw new InvalidOperationException();

    private static ImportCaseProduct Product(string code, Guid? productId = null, Guid? company = null) =>
        ImportCaseProduct.TryCreate(
            productId ?? Guid.NewGuid(), company ?? CompanyId, code, "کالای " + code, "10059010",
            out var product, out _) ? product! : throw new InvalidOperationException();

    private static ImportCase NewCase(string number, params ImportCaseProduct[] products)
    {
        Assert.True(ImportCase.TryCreate(
            Guid.NewGuid(), TenantId, CompanyId, number, 3, 5, products, ActorId, Now,
            out var importCase, out var issue), $"issue: {issue}");
        return importCase!;
    }

    private static async Task<int> ExecuteAsync(
        TradeDbContext database, string sql, Action<SqlParameterCollection> bind, CancellationToken cancellationToken)
    {
        await using var command = (SqlCommand)database.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        bind((SqlParameterCollection)command.Parameters);
        if (database.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
        {
            await database.Database.OpenConnectionAsync(cancellationToken);
        }

        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<T> ScalarAsync<T>(TradeDbContext database, string sql, CancellationToken cancellationToken)
    {
        await using var command = database.Database.GetDbConnection().CreateCommand();
        command.CommandText = sql;
        if (database.Database.GetDbConnection().State != System.Data.ConnectionState.Open)
        {
            await database.Database.OpenConnectionAsync(cancellationToken);
        }

        var result = await command.ExecuteScalarAsync(cancellationToken);
        return (T)Convert.ChangeType(result, typeof(T), CultureInfo.InvariantCulture);
    }

    // ------------------------------------------------------------------ S3-1 profile

    [Fact]
    public async Task PublishProfile_StoresVersionWithIncoterms_AndANewVersionLeavesTheOldOneUntouched()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();

            Assert.Null(await store.FindActiveAsync(TenantId, CompanyId, cancellationToken));
            Assert.False(await store.VersionExistsAsync(TenantId, CompanyId, 1, cancellationToken));

            // An unauthorized publish (another tenant pretending the company) never lands.
            Assert.Equal(
                TradeBusinessProfileSaveOutcome.Saved,
                await store.AddAsync(Profile(TenantId, CompanyId, 1, maxItems: 5), Incoterms("FOB", "CIF"), ActorId, Now, cancellationToken));
            Assert.Equal(
                TradeBusinessProfileSaveOutcome.Saved,
                await store.AddAsync(Profile(TenantId, CompanyId, 2, maxItems: 8), CompanyIncotermPolicy.CatalogDefault, ActorId, Now.AddMinutes(5), cancellationToken));

            var active = await store.FindActiveAsync(TenantId, CompanyId, cancellationToken);
            Assert.NotNull(active);
            Assert.Equal(2, active!.Profile.ProfileVersion);
            Assert.Equal(8, active.Profile.MaxItemsPerCase);
            Assert.Equal(ActorId, active.CreatedByUserId);
            Assert.Equal(
                new[] { "CFR", "CIF", "CIP", "CPT", "DAP", "DDP", "DPU", "EXW", "FAS", "FCA", "FOB" },
                active.AllowedIncoterms.AllowedCodes.Order().ToArray());

            // The published version 1 is unchanged: the case-created snapshot keeps reading it.
            var version1 = await store.FindVersionAsync(TenantId, CompanyId, 1, cancellationToken);
            Assert.NotNull(version1);
            Assert.Equal(1, version1!.Profile.ProfileVersion);
            Assert.Equal(5, version1.Profile.MaxItemsPerCase);
            Assert.Equal(new[] { "CIF", "FOB" }, version1.AllowedIncoterms.AllowedCodes.Order().ToArray());
            Assert.True(await store.VersionExistsAsync(TenantId, CompanyId, 1, cancellationToken));

            var history = await store.ListVersionsAsync(TenantId, CompanyId, cancellationToken);
            Assert.Equal([1, 2], history.Select(item => item.ProfileVersion).ToArray());

            // The store has no mutator: a version can never be changed after publishing. The only
            // failure a concurrent publish can meet is the unique index on the version number.
            Assert.Equal(
                TradeBusinessProfileSaveOutcome.DuplicateVersion,
                await store.AddAsync(Profile(TenantId, CompanyId, 2, maxItems: 9), CompanyIncotermPolicy.CatalogDefault, ActorId, Now.AddMinutes(6), cancellationToken));
        });
    }

    [Fact]
    public async Task TwoConcurrentPublishesOfTheSameVersion_RaceThroughTheUniqueIndex()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            var scopeA = provider.CreateAsyncScope();
            var scopeB = provider.CreateAsyncScope();
            await using (scopeA)
            await using (scopeB)
            {
                var storeA = scopeA.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();
                var storeB = scopeB.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();

                // Two publishers that never met race for version 1 of the same company: exactly one
                // lands through the unique index (Tenant, Company, Version); the loser answers
                // DuplicateVersion and none of its row survives.
                var publishA = storeA.AddAsync(
                    Profile(TenantId, CompanyId, 1, maxItems: 5), Incoterms("FOB"), ActorId, Now, cancellationToken);
                var publishB = storeB.AddAsync(
                    Profile(TenantId, CompanyId, 1, maxItems: 9), Incoterms("CIF"), ActorId, Now.AddSeconds(1), cancellationToken);
                var outcomes = await Task.WhenAll(publishA, publishB);

                Assert.Contains(TradeBusinessProfileSaveOutcome.Saved, outcomes);
                Assert.Contains(TradeBusinessProfileSaveOutcome.DuplicateVersion, outcomes);
                var winnerIndex = outcomes.ToList().IndexOf(TradeBusinessProfileSaveOutcome.Saved);
                var expectedWinnerMaxItems = winnerIndex == 0 ? 5 : 9;

                await using var scope = provider.CreateAsyncScope();
                var database = scope.ServiceProvider.GetRequiredService<TradeDbContext>();
                var versions = await database.TradeBusinessProfileVersions.AsNoTracking()
                    .ToListAsync(cancellationToken);
                var incoterms = await database.TradeBusinessProfileIncoterms.AsNoTracking()
                    .ToListAsync(cancellationToken);

                var winnerRow = Assert.Single(versions);
                Assert.Equal(1, winnerRow.ProfileVersion);
                Assert.Equal(expectedWinnerMaxItems, winnerRow.MaxItemsPerCase);
                var winnerIncoterm = Assert.Single(incoterms);
                Assert.Equal(winnerRow.Id, winnerIncoterm.ProfileVersionId);
                Assert.Equal(
                    winnerIndex == 0 ? "FOB" : "CIF",
                    winnerIncoterm.Code);
            }
        });
    }

    [Fact]
    public async Task ProfileData_IsScopedToItsCompanyAndTenant()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();
            await store.AddAsync(Profile(TenantId, CompanyId, 1), Incoterms("FOB"), ActorId, Now, cancellationToken);

            var siblingCompany = Guid.NewGuid();
            var otherTenantCompany = Guid.NewGuid();
            Assert.Null(await store.FindActiveAsync(TenantId, siblingCompany, cancellationToken));
            Assert.Null(await store.FindActiveAsync(Guid.NewGuid(), CompanyId, cancellationToken));
            Assert.Null(await store.FindActiveAsync(Guid.NewGuid(), otherTenantCompany, cancellationToken));
            Assert.Empty(await store.ListVersionsAsync(TenantId, siblingCompany, cancellationToken));
            Assert.False(await store.VersionExistsAsync(TenantId, siblingCompany, 1, cancellationToken));

            // Another company of the same tenant publishes its own version 1 without a clash.
            Assert.Equal(
                TradeBusinessProfileSaveOutcome.Saved,
                await store.AddAsync(Profile(TenantId, siblingCompany, 1, maxItems: 3), Incoterms("DAP"), ActorId, Now, cancellationToken));
            var sibling = await store.FindActiveAsync(TenantId, siblingCompany, cancellationToken);
            Assert.NotNull(sibling);
            Assert.Equal(3, sibling!.Profile.MaxItemsPerCase);
            Assert.Equal(new[] { "DAP" }, sibling.AllowedIncoterms.AllowedCodes.ToArray());
        });
    }

    [Fact]
    public async Task DatabaseCheckConstraints_FailClosed_OnZeroCapsOrNonCanonicalIncoterms()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();
            var database = scope.ServiceProvider.GetRequiredService<TradeDbContext>();

            // A real published version first: the incoterm checks below must fail on their CHECK
            // constraint, not on the foreign key of a nonexistent parent (fail closed, not by luck).
            Assert.Equal(
                TradeBusinessProfileSaveOutcome.Saved,
                await store.AddAsync(Profile(TenantId, CompanyId, 1), Incoterms("FOB", "CIF"), ActorId, Now, cancellationToken));
            var profileVersionId = await database.TradeBusinessProfileVersions
                .Where(version => version.TenantId == TenantId && version.CompanyId == CompanyId)
                .Select(version => version.Id)
                .SingleAsync(cancellationToken);

            // A cap of 0 is not decidable yet (D-124): the domain refuses it and the check constraint
            // refuses it even behind the domain. The unused version number keeps the unique index out
            // of the way, so only the CHECK can fire.
            await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(database,
                "INSERT INTO [trade].[TradeBusinessProfileVersions] " +
                "(Id, TenantId, CompanyId, ProfileVersion, MaxItemsPerCase, MaxItemsPerProforma, MaxCurrentProformasPerCase, MaxCurrentOrderRegistrationsPerCase, AllowProformaSellerChange, CreatedByUserId, CreatedAtUtc) " +
                "VALUES (NEWID(), @t, @c, 2, 0, 1, 1, 1, 1, @u, SYSUTCDATETIME())",
                parameters =>
                {
                    parameters.AddWithValue("@t", TenantId);
                    parameters.AddWithValue("@c", CompanyId);
                    parameters.AddWithValue("@u", ActorId);
                }, cancellationToken));

            // The allowed-incoterm rows accept canonical catalog codes only: a canonical code of the
            // published version is accepted (the foreign key and the unique index are satisfied), and
            // a lowercase code is refused by the named CHECK constraint.
            Assert.Equal(1, await ExecuteAsync(database,
                "INSERT INTO [trade].[TradeBusinessProfileIncoterms] (Id, TenantId, CompanyId, ProfileVersionId, Code) " +
                "VALUES (NEWID(), @t, @c, @v, 'EXW')",
                parameters =>
                {
                    parameters.AddWithValue("@t", TenantId);
                    parameters.AddWithValue("@c", CompanyId);
                    parameters.AddWithValue("@v", profileVersionId);
                }, cancellationToken));
            var rejected = await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(database,
                "INSERT INTO [trade].[TradeBusinessProfileIncoterms] (Id, TenantId, CompanyId, ProfileVersionId, Code) " +
                "VALUES (NEWID(), @t, @c, @v, 'abc')",
                parameters =>
                {
                    parameters.AddWithValue("@t", TenantId);
                    parameters.AddWithValue("@c", CompanyId);
                    parameters.AddWithValue("@v", profileVersionId);
                }, cancellationToken));
            Assert.Contains("CK_TradeBusinessProfileIncoterms_Code_Canonical", rejected.Message);
        });
    }

    // ------------------------------------------------------------------ S3-2 import case

    [Fact]
    public async Task CreateCase_PersistsNumberItemsAndHistory_AndRoundTripsItemChanges()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();

            var first = Product("P-102");
            var second = Product("P-103");
            var created = NewCase("FM-1008", first, second);
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            var loaded = await store.FindAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(loaded);
            Assert.Equal("FM-1008", loaded!.CaseNumber.ToString());
            Assert.Equal("FM-1008", loaded.CaseNumber.Normalized);
            Assert.Equal(3, loaded.ProfileVersion);
            Assert.Equal([1, 2], loaded.Items.Select(item => item.LineNumber).ToArray());
            Assert.Equal(2, loaded.ItemHistory.Count);
            Assert.All(loaded.ItemHistory, change => Assert.Equal(ImportCaseItemChangeKind.Added, change.Kind));
            Assert.False(loaded.AreItemsLocked);

            // SQL Server datetime2 carries no DateTimeKind: the context convention restores UTC for
            // every *Utc column, so the domain's UTC contract survives a database round trip.
            Assert.Equal(DateTimeKind.Utc, loaded.CreatedAtUtc.Kind);
            Assert.All(loaded.ItemHistory, change => Assert.Equal(DateTimeKind.Utc, change.OccurredAtUtc.Kind));

            // Uniqueness is per company and works on the normalized form, including Persian digits
            // (the store compares the TradeDocumentNumber.Normalized form, as the API layer will).
            Assert.True(await store.CaseNumberExistsAsync(TenantId, CompanyId, "FM-1008", null, cancellationToken));
            Assert.True(await store.CaseNumberExistsAsync(TenantId, CompanyId, "fm-1008", null, cancellationToken));
            var persian = TradeDocumentNumber.TryCreate("FM-۱۰۰۸", out var persianNumber, out var persianError) ? persianNumber : throw new InvalidOperationException($"issue: {persianError}");
            Assert.Equal("FM-1008", persian.Normalized);
            Assert.True(await store.CaseNumberExistsAsync(TenantId, CompanyId, persian.Normalized, null, cancellationToken));
            var duplicate = NewCase("FM-1008", Product("P-200"));
            Assert.Equal(ImportCaseSaveOutcome.DuplicateCaseNumber, await store.AddAsync(duplicate, cancellationToken));

            // Item changes: add, replace (keeps the line), remove (keeps the number, never reused).
            await using var updateScope = provider.CreateAsyncScope();
            var updateStore = updateScope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            var state = await updateStore.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(state);
            var working = state!.ImportCase;
            var third = Product("P-104");
            Assert.Equal(ImportCaseIssue.None, working.AddItem(third, "افزودن کالای سوم", ActorId, Now.AddMinutes(1)));
            Assert.Equal(ImportCaseIssue.None, working.ReplaceItem(2, Product("P-103-B"), "تصحیح کد کالا", ActorId, Now.AddMinutes(2)));
            Assert.Equal(ImportCaseIssue.None, working.RemoveItem(1, "انصراف از این کالا", ActorId, Now.AddMinutes(3)));
            Assert.Equal(
                ImportCaseSaveOutcome.Saved,
                await updateStore.SaveChangesAsync(TenantId, CompanyId, working, ActorId, Now.AddMinutes(3), state.RowVersion, cancellationToken));

            var changed = await store.FindAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(changed);
            Assert.Equal([2, 3], changed!.Items.Select(item => item.LineNumber).ToArray());
            Assert.Equal("P-103-B", changed.Items.Single(item => item.LineNumber == 2).Product.Code);
            Assert.Equal(5, changed.ItemHistory.Count);
            Assert.Equal([1, 2, 3, 4, 5], changed.ItemHistory.Select(change => change.Sequence).ToArray());
            Assert.Equal(ImportCaseItemChangeKind.Replaced, changed.ItemHistory[3].Kind);
            Assert.Equal("تصحیح کد کالا", changed.ItemHistory[3].Reason);
            Assert.Equal(ImportCaseItemChangeKind.Removed, changed.ItemHistory[4].Kind);
            Assert.Equal(first.ProductId, changed.ItemHistory[4].PreviousProduct!.ProductId);

            // The removed line keeps its row, so the number stays used and is never handed out again.
            var database = updateScope.ServiceProvider.GetRequiredService<TradeDbContext>();
            Assert.Equal(1, await ScalarAsync<long>(database,
                $"SELECT COUNT(*) FROM [trade].[ImportCaseItems] WHERE CaseId = '{created.Id}' AND IsDeleted = 1",
                cancellationToken));
            Assert.Equal(ImportCaseIssue.None, changed.AddItem(Product("P-105"), "کالای تازه", ActorId, Now.AddMinutes(4)));
            Assert.Equal([2, 3, 4], changed.Items.Select(item => item.LineNumber).ToArray());
        });
    }

    [Fact]
    public async Task CaseLines_KeepTheAgreedSnapshot_WhenTheMasterProductChanges()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            var productId = Guid.NewGuid();
            await using (var seedScope = provider.CreateAsyncScope())
            {
                var database = seedScope.ServiceProvider.GetRequiredService<TradeDbContext>();
                await ExecuteAsync(database,
                    "INSERT INTO [trade].[Products] (Id, Code, Name, BaseUnitCode, IsActive, TenantId, CompanyId, CreatedAtUtc, CreatedByUserId, IsDeleted) " +
                    "VALUES (@id, 'P-102', N'ذرت دامی', 'TON', 1, @tenant, @company, SYSUTCDATETIME(), @user, 0)",
                    parameters =>
                    {
                        parameters.AddWithValue("@id", productId);
                        parameters.AddWithValue("@tenant", TenantId);
                        parameters.AddWithValue("@company", CompanyId);
                        parameters.AddWithValue("@user", ActorId);
                    }, cancellationToken);
            }

            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            // The line snapshot is what the application agreed at write time — here the seeded
            // master row's data, not a helper value.
            var snapshot = ImportCaseProduct.TryCreate(
                productId, CompanyId, "P-102", "ذرت دامی", "10059010", out var agreed, out _) ? agreed! : throw new InvalidOperationException();
            var created = NewCase("FM-1009", snapshot!);
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            // The master product is renamed after the case recorded its line.
            var masterDatabase = scope.ServiceProvider.GetRequiredService<TradeDbContext>();
            await ExecuteAsync(masterDatabase,
                "UPDATE [trade].[Products] SET Name = N'ذرت دامی اصلاح‌شده' WHERE Id = @id",
                parameters => parameters.AddWithValue("@id", productId), cancellationToken);

            var loaded = await store.FindAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(loaded);
            Assert.Equal("ذرت دامی", loaded!.Items.Single().Product.Name);
            Assert.Equal(0, await ScalarAsync<long>(masterDatabase,
                $"SELECT COUNT(*) FROM [trade].[ImportCaseItems] WHERE CaseId = '{created.Id}' AND ProductName <> N'ذرت دامی'",
                cancellationToken));
        });
    }

    [Fact]
    public async Task OrderRegistrationLock_IsPersisted_AndFreezesTheGoods()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            var created = NewCase("FM-1010", Product("P-102"), Product("P-103"));
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            var state = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(state);
            var registrationId = Guid.NewGuid();
            Assert.Equal(
                ImportCaseIssue.None,
                state!.ImportCase.LockItemsForOrderRegistration(registrationId, Now.AddMinutes(10)));
            Assert.Equal(
                ImportCaseSaveOutcome.Saved,
                await store.SaveChangesAsync(TenantId, CompanyId, state.ImportCase, ActorId, Now.AddMinutes(10), state.RowVersion, cancellationToken));

            var locked = await store.FindAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(locked);
            Assert.True(locked!.AreItemsLocked);
            Assert.Equal(registrationId, locked.ItemsLockedByOrderRegistrationId);
            Assert.Equal(Now.AddMinutes(10), locked.ItemsLockedAtUtc);

            // The domain refuses any further item change of the frozen goods.
            Assert.Equal(
                ImportCaseIssue.ItemsLocked,
                locked.AddItem(Product("P-104"), "تلاش پس از ثبت سفارش", ActorId, Now.AddMinutes(11)));

            // A forged locked aggregate whose lines differ from the stored rows fails closed.
            var forged = ImportCase.TryRehydrate(
                created.Id, TenantId, CompanyId, "FM-1010", 3, 5, null, null, null,
                registrationId, Now.AddMinutes(10),
                [(1, Product("P-999"))],
                [
                    new ImportCaseItemChangeSeed(1, ImportCaseItemChangeKind.Added, 1, null, Product("P-999"), null, ActorId, Now),
                ],
                created.CreatedByUserId, created.CreatedAtUtc, out var forgedCase, out _);
            Assert.True(forged);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveChangesAsync(TenantId, CompanyId, forgedCase!, ActorId, Now.AddMinutes(12), state.RowVersion, cancellationToken));
        });
    }

    [Fact]
    public async Task LockBeforeFirstSave_PersistsTheLock_AndFreezesTheReloadedGoods()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            var created = NewCase("FM-1015", Product("P-102"));
            var registrationId = Guid.NewGuid();
            Assert.Equal(ImportCaseIssue.None, created.LockItemsForOrderRegistration(registrationId, Now));

            // The domain allows the lock before the first save; the stored row must carry the lock
            // instead of silently storing the fresh case as unlocked.
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            var loaded = await store.FindAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(loaded);
            Assert.True(loaded!.AreItemsLocked);
            Assert.Equal(registrationId, loaded.ItemsLockedByOrderRegistrationId);
            Assert.Equal(Now, loaded.ItemsLockedAtUtc);
            Assert.Equal(
                ImportCaseIssue.ItemsLocked,
                loaded.AddItem(Product("P-103"), "پس از قفل", ActorId, Now.AddMinutes(1)));
        });
    }

    [Fact]
    public async Task EditsBeforeTheFirstLock_ArePersistedWithTheLock()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            var created = NewCase("FM-1016", Product("P-102"), Product("P-103"));
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            var state = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(state);

            // A valid edit while the case is still unlocked, then the first lock freezing the edited
            // goods: the stored row was unlocked, so the pre-lock edit must be persisted with the lock.
            Assert.Equal(ImportCaseIssue.None, state!.ImportCase.RemoveItem(1, "انصراف پیش از ثبت سفارش", ActorId, Now.AddMinutes(1)));
            Assert.Equal(ImportCaseIssue.None, state.ImportCase.LockItemsForOrderRegistration(Guid.NewGuid(), Now.AddMinutes(2)));
            Assert.Equal(
                ImportCaseSaveOutcome.Saved,
                await store.SaveChangesAsync(TenantId, CompanyId, state.ImportCase, ActorId, Now.AddMinutes(2), state.RowVersion, cancellationToken));

            var loaded = await store.FindAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(loaded);
            Assert.True(loaded!.AreItemsLocked);
            Assert.Equal([2], loaded.Items.Select(item => item.LineNumber).ToArray());
            Assert.Equal(3, loaded.ItemHistory.Count);
        });
    }

    [Fact]
    public async Task ChildOnlySave_WithUnchangedAuditFields_StillAdvancesTheRootRowVersion()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            var created = NewCase("FM-1017", Product("P-102"));
            byte[] rowVersionAfterNormalSave;
            DateTime storedUpdatedAtUtc;
            Guid storedUpdatedByUserId;
            await using (var scope = provider.CreateAsyncScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
                Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

                // One normal save first: it stores the root audit fields (actor, timestamp) that the
                // child-only save below replays verbatim, so without the forced audit assignment the
                // root row would not change at all and the RowVersion would not advance.
                var state = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
                Assert.NotNull(state);
                Assert.Equal(ImportCaseIssue.None, state!.ImportCase.AddItem(Product("P-104"), "افزودن کالا", ActorId, Now.AddMinutes(1)));
                Assert.Equal(
                    ImportCaseSaveOutcome.Saved,
                    await store.SaveChangesAsync(TenantId, CompanyId, state.ImportCase, ActorId, Now.AddMinutes(1), state.RowVersion, cancellationToken));

                var row = scope.ServiceProvider.GetRequiredService<TradeDbContext>().ImportCases.Local.Single();
                storedUpdatedAtUtc = row.UpdatedAtUtc!.Value;
                storedUpdatedByUserId = row.UpdatedByUserId!.Value;
                rowVersionAfterNormalSave = row.RowVersion.ToArray();
            }

            // A save that changes only the children: the replayed actor and timestamp equal the
            // stored values and the lock state is unchanged, so every root column would stay the
            // same unless the forced audit assignment keeps the UPDATE (and the RowVersion
            // arbitration) alive on every save of this aggregate.
            await using (var scope = provider.CreateAsyncScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
                var state = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
                Assert.NotNull(state);
                Assert.Equal(ImportCaseIssue.None, state!.ImportCase.AddItem(Product("P-105"), "افزودن دوم", ActorId, Now.AddMinutes(2)));
                Assert.Equal(
                    ImportCaseSaveOutcome.Saved,
                    await store.SaveChangesAsync(TenantId, CompanyId, state.ImportCase, storedUpdatedByUserId, storedUpdatedAtUtc, state.RowVersion, cancellationToken));
            }

            await using (var scope = provider.CreateAsyncScope())
            {
                var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
                var reloaded = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
                Assert.NotNull(reloaded);
                Assert.NotEqual(rowVersionAfterNormalSave, reloaded!.RowVersion.ToArray());
                Assert.Equal([1, 2, 3], reloaded.ImportCase.Items.Select(item => item.LineNumber).ToArray());
            }
        });
    }

    [Fact]
    public async Task TwoSavesInTheSameContext_KeepLinesAndHistoryConsistent()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            // The regression for the relationship-fixup duplication: DbSet.Add fixes a child into
            // the tracked parent's collection, so adding the child to the navigation afterwards
            // duplicated it and the next read of the same context failed rehydration. The save
            // path updates the navigation first, so repeated saves on one context stay consistent.
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            var created = NewCase("FM-1019", Product("P-102"));
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            var state = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(state);
            Assert.Equal(ImportCaseIssue.None, state!.ImportCase.AddItem(Product("P-103"), "افزودن اول", ActorId, Now.AddMinutes(1)));
            Assert.Equal(
                ImportCaseSaveOutcome.Saved,
                await store.SaveChangesAsync(TenantId, CompanyId, state.ImportCase, ActorId, Now.AddMinutes(1), state.RowVersion, cancellationToken));

            var second = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(second);
            Assert.Equal([1, 2], second!.ImportCase.Items.Select(item => item.LineNumber).ToArray());
            Assert.Equal(2, second.ImportCase.ItemHistory.Count);
            Assert.Equal(ImportCaseIssue.None, second.ImportCase.AddItem(Product("P-104"), "افزودن دوم", ActorId, Now.AddMinutes(2)));
            Assert.Equal(
                ImportCaseSaveOutcome.Saved,
                await store.SaveChangesAsync(TenantId, CompanyId, second.ImportCase, ActorId, Now.AddMinutes(2), second.RowVersion, cancellationToken));

            var third = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(third);
            Assert.Equal([1, 2, 3], third!.ImportCase.Items.Select(item => item.LineNumber).ToArray());
            Assert.Equal(3, third.ImportCase.ItemHistory.Count);
        });
    }

    [Fact]
    public async Task AppendOnlyGuard_CoversEverySavePath_IncludingUnrelatedSaves()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var profileStore = scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();
            var caseStore = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            Assert.Equal(
                TradeBusinessProfileSaveOutcome.Saved,
                await profileStore.AddAsync(Profile(TenantId, CompanyId, 1), Incoterms("FOB"), ActorId, Now, cancellationToken));

            // A tracked published version is tampered in the shared context; the next save belongs to
            // a DIFFERENT store (a case insert) and must still refuse the rewrite (fail closed).
            var database = scope.ServiceProvider.GetRequiredService<TradeDbContext>();
            var tracked = database.TradeBusinessProfileVersions.Local.Single();
            database.Entry(tracked).Property(version => version.MaxItemsPerCase).CurrentValue = 99;
            var created = NewCase("FM-1018", Product("P-102"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                caseStore.AddAsync(created, cancellationToken));
        });
    }

    [Fact]
    public async Task ConcurrentWriters_ResolveThroughTheRootRowVersion()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            var scopeA = provider.CreateAsyncScope();
            var scopeB = provider.CreateAsyncScope();
            await using (scopeA)
            await using (scopeB)
            {
                var storeA = scopeA.ServiceProvider.GetRequiredService<IImportCaseStore>();
                var storeB = scopeB.ServiceProvider.GetRequiredService<IImportCaseStore>();
                var created = NewCase("FM-1011", Product("P-102"));
                await storeA.AddAsync(created, cancellationToken);

                // Both read the same case. B wins the race (locks the goods for its order
                // registration); A's item change against the stale read is a concurrency conflict.
                var stateA = await storeA.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
                var stateB = await storeB.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
                Assert.NotNull(stateA);
                Assert.NotNull(stateB);

                Assert.Equal(
                    ImportCaseIssue.None,
                    stateB!.ImportCase.LockItemsForOrderRegistration(Guid.NewGuid(), Now.AddMinutes(10)));
                Assert.Equal(
                    ImportCaseSaveOutcome.Saved,
                    await storeB.SaveChangesAsync(TenantId, CompanyId, stateB.ImportCase, ActorId, Now.AddMinutes(10), stateB.RowVersion, cancellationToken));

                Assert.Equal(
                    ImportCaseIssue.None,
                    stateA!.ImportCase.AddItem(Product("P-104"), "تغییر هم‌زمان کالا", ActorId, Now.AddMinutes(11)));
                Assert.Equal(
                    ImportCaseSaveOutcome.ConcurrencyConflict,
                    await storeA.SaveChangesAsync(TenantId, CompanyId, stateA.ImportCase, ActorId, Now.AddMinutes(11), stateA.RowVersion, cancellationToken));
                Assert.Empty(scopeA.ServiceProvider.GetRequiredService<TradeDbContext>().ChangeTracker.Entries());
            }
        });
    }

    [Fact]
    public async Task ItemHistory_IsInsertOnly_AndTheGuardRefusesATamperedRow()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            var created = NewCase("FM-1012", Product("P-102"));
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            var database = scope.ServiceProvider.GetRequiredService<TradeDbContext>();
            var tampered = database.ImportCaseItemChanges.Local.Single();
            database.Entry(tampered).Property(item => item.Reason).CurrentValue = "تغییر تاریخچه";

            var state = await store.FindForUpdateAsync(TenantId, CompanyId, created.Id, cancellationToken);
            Assert.NotNull(state);
            state!.ImportCase.AddItem(Product("P-103"), "افزودن کالا", ActorId, Now.AddMinutes(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                store.SaveChangesAsync(TenantId, CompanyId, state.ImportCase, ActorId, Now.AddMinutes(1), state.RowVersion, cancellationToken));
        });
    }

    [Fact]
    public async Task CaseData_IsScopedToItsCompanyAndTenant()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
            var created = NewCase("FM-1013", Product("P-102"));
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            var siblingCompany = Guid.NewGuid();
            var otherTenant = Guid.NewGuid();
            Assert.Null(await store.FindAsync(TenantId, siblingCompany, created.Id, cancellationToken));
            Assert.Null(await store.FindAsync(otherTenant, CompanyId, created.Id, cancellationToken));
            Assert.Null(await store.FindAsync(otherTenant, Guid.NewGuid(), created.Id, cancellationToken));
            Assert.Null(await store.FindForUpdateAsync(TenantId, siblingCompany, created.Id, cancellationToken));
            Assert.False(await store.CaseNumberExistsAsync(TenantId, siblingCompany, "FM-1013", null, cancellationToken));
            Assert.False(await store.CaseNumberExistsAsync(otherTenant, CompanyId, "FM-1013", null, cancellationToken));

            var page = await store.ListAsync(TenantId, siblingCompany, new ImportCaseListFilter(null, 0, 20), cancellationToken);
            Assert.Equal(0, page.TotalCount);
            page = await store.ListAsync(TenantId, CompanyId, new ImportCaseListFilter("FM-1013", 0, 20), cancellationToken);
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(created.Id, page.Items.Single().Id);

            // The same number is free for another company of the same tenant: uniqueness is per company.
            var siblingAccepted = ImportCase.TryCreate(
                Guid.NewGuid(), TenantId, siblingCompany, "FM-1013", 3, 5, [Product("P-102", company: siblingCompany)], ActorId, Now,
                out var siblingCase, out var siblingIssue);
            Assert.True(siblingAccepted, $"issue: {siblingIssue}");
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(siblingCase!, cancellationToken));
        });
    }

    [Fact]
    public async Task ForeignProductOwnership_IsRefusedByTheDomain_AndByTheCompositeForeignKey()
    {
        await WithDatabaseAsync(async (provider, cancellationToken) =>
        {
            await using var scope = provider.CreateAsyncScope();
            var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();

            // A line whose product belongs to another company can never become a case line.
            var foreignAccepted = ImportCase.TryCreate(
                Guid.NewGuid(), TenantId, CompanyId, "FM-1014", 3, 5, [Product("P-102", company: Guid.NewGuid())], ActorId, Now,
                out _, out var issue);
            Assert.False(foreignAccepted);
            Assert.Equal(ImportCaseIssue.ProductFromAnotherCompany, issue);

            var created = NewCase("FM-1014", Product("P-102"));
            Assert.Equal(ImportCaseSaveOutcome.Saved, await store.AddAsync(created, cancellationToken));

            // The ownership-bearing composite foreign key refuses a child row of another company even
            // behind the domain (the item of another company cannot point into this case).
            var database = scope.ServiceProvider.GetRequiredService<TradeDbContext>();
            await Assert.ThrowsAsync<SqlException>(() => ExecuteAsync(database,
                "INSERT INTO [trade].[ImportCaseItems] (Id, TenantId, CompanyId, CaseId, LineNumber, ProductId, ProductCode, ProductName, IsDeleted) " +
                "VALUES (NEWID(), @tenant, @otherCompany, @caseId, 9, NEWID(), 'X', N'X', 0)",
                parameters =>
                {
                    parameters.AddWithValue("@tenant", TenantId);
                    parameters.AddWithValue("@otherCompany", Guid.NewGuid());
                    parameters.AddWithValue("@caseId", created.Id);
                }, cancellationToken));
        });
    }

    [Fact]
    public async Task Migration_RollsBackAndReapplies_WithoutLosingTheHistoryTable()
    {
        Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

        var cancellationToken = TestContext.Current.CancellationToken;
        var name = "FaranouTests_TradeS3Migration_" + Guid.NewGuid().ToString("N")[..12];
        var options = new DbContextOptionsBuilder<TradeDbContext>();
        TradeDbContextOptionsConfiguration.ConfigureSqlServer(options, ConnectionFor(name));
        try
        {
            await using (var database = new TradeDbContext(options.Options))
            {
                await database.Database.MigrateAsync(cancellationToken);
            }

            // Seed through the store: the row entities are writable only inside the Trade module.
            var seeded = new ServiceCollection();
            seeded.AddTradePersistence(ConnectionFor(name));
            await using (var seedProvider = seeded.BuildServiceProvider())
            {
                await using var scope = seedProvider.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();
                Assert.Equal(
                    TradeBusinessProfileSaveOutcome.Saved,
                    await store.AddAsync(Profile(TenantId, CompanyId, 1), CompanyIncotermPolicy.CatalogDefault, ActorId, Now, cancellationToken));
            }

            // Documented rollback path of the new migration: Down drops the S3 tables and their data
            // (the rollback contract is "schema only"; data recovery is the backup's job, G5).
            await using (var database = new TradeDbContext(options.Options))
            {
                await database.Database.MigrateAsync("20261113072823_InitialTradeMasterData", cancellationToken);
                Assert.DoesNotContain(
                    await database.Database.GetAppliedMigrationsAsync(cancellationToken),
                    applied => applied.EndsWith("_AddTradeBusinessProfileAndImportCases"));
            }

            await using (var database = new TradeDbContext(options.Options))
            {
                await database.Database.MigrateAsync(cancellationToken);
                Assert.Contains(
                    await database.Database.GetAppliedMigrationsAsync(cancellationToken),
                    applied => applied.EndsWith("_AddTradeBusinessProfileAndImportCases"));

                // The re-applied schema accepts a fresh publish again (the earlier row was dropped with
                // the table, exactly as the documented Down of this migration says).
                var services = new ServiceCollection();
                services.AddTradePersistence(ConnectionFor(name));
                await using var provider = services.BuildServiceProvider();
                await using var scope = provider.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<ITradeBusinessProfileStore>();
                Assert.Equal(
                    TradeBusinessProfileSaveOutcome.Saved,
                    await store.AddAsync(Profile(TenantId, CompanyId, 1), CompanyIncotermPolicy.CatalogDefault, ActorId, Now, cancellationToken));
                Assert.NotNull(await store.FindActiveAsync(TenantId, CompanyId, cancellationToken));
            }
        }
        finally
        {
            await using var cleanup = new TradeDbContext(options.Options);
            await cleanup.Database.EnsureDeletedAsync(cancellationToken);
        }
    }
}
