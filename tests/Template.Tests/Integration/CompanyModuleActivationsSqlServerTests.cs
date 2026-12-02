using Domain;
using Infrastructure.Security;
using Infrastructure.Settings;
using Infrastructure.Tenancy;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Live SQL Server verification for <c>20261202040000_AddCompanyModuleActivations</c>:
/// <c>Up</c>/<c>Down</c>/<c>Up</c> reversibility, unique <c>(CompanyId, SubsystemCode)</c>,
/// binary-collated <c>CHECK</c> constraints (<c>SubsystemCode</c>, <c>Source</c>, <c>Timestamps</c>),
/// <c>DeleteBehavior.Restrict</c> on <c>Companies</c> and <c>Tenants</c>, <c>RowVersion</c>
/// optimistic concurrency, and live <see cref="TenantManifestBackfillService"/> child-row backfill.
/// </summary>
public sealed class CompanyModuleActivationsSqlServerTests
{
	private const string PreviousMigration = "20261202030000_AddCoreTenantOwnership";
	private const string ModuleActivationsMigration = "20261202040000_AddCompanyModuleActivations";

	private static bool SqlServerAvailable()
	{
		if (IntegrationDatabase.UsesSqlServer)
		{
			return true;
		}

		if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
		{
			throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
		}

		return false;
	}

	private static Data.DatabaseContext CreateContext(string databaseName)
	{
		var builder = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString)
		{
			InitialCatalog = databaseName,
		};

		return new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
			.UseSqlServer(builder.ConnectionString, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
			.Options);
	}

	private static async Task WithDatabaseAsync(Func<string, Task> test)
	{
		TenantMigrationSqlServerValidationTests.Target.Validate(IntegrationDatabase.SqlServerConnectionString!);
		var name = "FaranouTests_ModuleActivations_" + Guid.NewGuid().ToString("N")[..12];
		try
		{
			await test(name);
		}
		finally
		{
			await using var cleanup = CreateContext(name);
			await cleanup.Database.EnsureDeletedAsync();
		}
	}

	[Fact]
	public async Task Migration_SupportsUpDownRoundTrip_EnforcesCheckAndUniqueConstraints_RowVersion_AndBackfill()
	{
		Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

		await WithDatabaseAsync(async databaseName =>
		{
			var tenantId = Guid.NewGuid();
			var companyAId = Guid.NewGuid();
			var companyBId = Guid.NewGuid();
			var legacyCompanyId = Guid.NewGuid();

			await using (var before = CreateContext(databaseName))
			{
				await before.GetService<IMigrator>().MigrateAsync(
					PreviousMigration, TestContext.Current.CancellationToken);

				await before.Database.ExecuteSqlInterpolatedAsync(
					$"INSERT INTO Tenants (Id, Ordering, InsertDateTime, Name, CustomerReference, IsActive, CreatedAtUtc) VALUES ({tenantId}, 1, SYSUTCDATETIME(), {"مشتری اول"}, {"cust-mod-1"}, 1, SYSUTCDATETIME())",
					TestContext.Current.CancellationToken);
				await before.Database.ExecuteSqlInterpolatedAsync(
					$"INSERT INTO Companies (Id, Ordering, InsertDateTime, Name, TenantId, IsActive) VALUES ({companyAId}, 1, SYSUTCDATETIME(), {"شرکت الف"}, {tenantId}, 1)",
					TestContext.Current.CancellationToken);
				await before.Database.ExecuteSqlInterpolatedAsync(
					$"INSERT INTO Companies (Id, Ordering, InsertDateTime, Name, TenantId, IsActive) VALUES ({companyBId}, 1, SYSUTCDATETIME(), {"شرکت ب"}, {tenantId}, 1)",
					TestContext.Current.CancellationToken);
				await before.Database.ExecuteSqlInterpolatedAsync(
					$"INSERT INTO Companies (Id, Ordering, InsertDateTime, Name, TenantId, IsActive) VALUES ({legacyCompanyId}, 1, SYSUTCDATETIME(), {"شرکت قدیمی"}, {(Guid?)null}, 1)",
					TestContext.Current.CancellationToken);
			}

			var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
			Guid activationAFinanceId;

			await using (var context = CreateContext(databaseName))
			{
				await context.Database.MigrateAsync(TestContext.Current.CancellationToken);
				Assert.Contains(
					ModuleActivationsMigration,
					await context.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
				Assert.Empty(await context.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));
				Assert.False(context.Database.HasPendingModelChanges());

				var financeA = new CompanyModuleActivation
				{
					CompanyId = companyAId,
					SubsystemCode = CompanyModuleSubsystems.Finance,
					IsEnabled = true,
					Source = CompanyModuleActivationSources.Provisioning,
					CreatedAtUtc = now,
					UpdatedAtUtc = now,
				};
				var tradeA = new CompanyModuleActivation
				{
					CompanyId = companyAId,
					SubsystemCode = CompanyModuleSubsystems.TradeImport,
					IsEnabled = false,
					Source = CompanyModuleActivationSources.Administration,
					CreatedAtUtc = now,
					UpdatedAtUtc = now,
					ChangeReason = "ثبت اولیه در وضعیت غیرفعال",
				};
				var financeB = new CompanyModuleActivation
				{
					CompanyId = companyBId,
					SubsystemCode = CompanyModuleSubsystems.Finance,
					IsEnabled = false,
					Source = CompanyModuleActivationSources.Provisioning,
					CreatedAtUtc = now,
					UpdatedAtUtc = now,
				};
				var legacyFinance = new CompanyModuleActivation
				{
					CompanyId = legacyCompanyId,
					SubsystemCode = CompanyModuleSubsystems.Finance,
					IsEnabled = true,
					Source = CompanyModuleActivationSources.Provisioning,
					CreatedAtUtc = now,
					UpdatedAtUtc = now,
				};

				context.CompanyModuleActivations.AddRange(financeA, tradeA, financeB, legacyFinance);
				await context.SaveChangesAsync(TestContext.Current.CancellationToken);
				activationAFinanceId = financeA.Id;

				// Auto-synced TenantId for Tenant-owned companies; null preserved for pre-backfill company.
				Assert.Equal(tenantId, financeA.TenantId);
				Assert.Equal(tenantId, tradeA.TenantId);
				Assert.Equal(tenantId, financeB.TenantId);
				Assert.Null(legacyFinance.TenantId);
				Assert.NotEmpty(financeA.RowVersion);

				// Unique (CompanyId, SubsystemCode) rejects duplicates within the same company.
				context.ChangeTracker.Clear();
				context.CompanyModuleActivations.Add(new CompanyModuleActivation
				{
					CompanyId = companyAId,
					SubsystemCode = CompanyModuleSubsystems.Finance,
					IsEnabled = false,
					Source = CompanyModuleActivationSources.Administration,
					CreatedAtUtc = now,
					UpdatedAtUtc = now,
				});
				await Assert.ThrowsAsync<DbUpdateException>(
					() => context.SaveChangesAsync(TestContext.Current.CancellationToken));

				// SQL Server CHECK constraints reject wrong-case/unknown/trailing-space SubsystemCode, wrong-case/trailing-space Source, and inverted timestamps even via raw SQL.
				foreach (var badSubsystem in new[] { "FINANCE", "trade_import", "hr", "*", "finance ", "sales ", "TRADE_IMPORT ", " finance" })
				{
					await Assert.ThrowsAnyAsync<SqlException>(() =>
						context.Database.ExecuteSqlInterpolatedAsync(
							$"INSERT INTO CompanyModuleActivations (Id, TenantId, CompanyId, SubsystemCode, IsEnabled, Source, CreatedAtUtc, UpdatedAtUtc, Ordering, InsertDateTime) VALUES ({Guid.NewGuid()}, {tenantId}, {companyBId}, {badSubsystem}, 1, {"Provisioning"}, {now}, {now}, 1, {now})",
							TestContext.Current.CancellationToken));
				}

				foreach (var badSource in new[] { "provisioning", "System", "Provisioning ", "Administration ", " Provisioning" })
				{
					await Assert.ThrowsAnyAsync<SqlException>(() =>
						context.Database.ExecuteSqlInterpolatedAsync(
							$"INSERT INTO CompanyModuleActivations (Id, TenantId, CompanyId, SubsystemCode, IsEnabled, Source, CreatedAtUtc, UpdatedAtUtc, Ordering, InsertDateTime) VALUES ({Guid.NewGuid()}, {tenantId}, {companyBId}, {"sales"}, 1, {badSource}, {now}, {now}, 1, {now})",
							TestContext.Current.CancellationToken));
				}

				await Assert.ThrowsAnyAsync<SqlException>(() =>
					context.Database.ExecuteSqlInterpolatedAsync(
						$"INSERT INTO CompanyModuleActivations (Id, TenantId, CompanyId, SubsystemCode, IsEnabled, Source, CreatedAtUtc, UpdatedAtUtc, Ordering, InsertDateTime) VALUES ({Guid.NewGuid()}, {tenantId}, {companyBId}, {"sales"}, 1, {"Provisioning"}, {now}, {now.AddMinutes(-1)}, 1, {now})",
						TestContext.Current.CancellationToken));

				// DeleteBehavior.Restrict prevents deleting a Company referenced by CompanyModuleActivations.
				context.ChangeTracker.Clear();
				var companyB = await context.Companies.SingleAsync(c => c.Id == companyBId, TestContext.Current.CancellationToken);
				context.Companies.Remove(companyB);
				await Assert.ThrowsAsync<DbUpdateException>(
					() => context.SaveChangesAsync(TestContext.Current.CancellationToken));

				// Isolate FK_CompanyModuleActivations_Tenants_TenantId: reference a dedicated Tenant solely from an activation
				// whose Company still has TenantId = NULL, so Companies.TenantId cannot mask a missing activation FK.
				var activationOnlyTenantId = Guid.NewGuid();
				var isolatedActivationId = Guid.NewGuid();
				await context.Database.ExecuteSqlInterpolatedAsync(
					$"INSERT INTO Tenants (Id, Ordering, InsertDateTime, Name, CustomerReference, IsActive, CreatedAtUtc) VALUES ({activationOnlyTenantId}, 1, SYSUTCDATETIME(), {"مشتری ایزوله"}, {"cust-isolated-fk"}, 1, SYSUTCDATETIME())",
					TestContext.Current.CancellationToken);
				await context.Database.ExecuteSqlInterpolatedAsync(
					$"INSERT INTO CompanyModuleActivations (Id, TenantId, CompanyId, SubsystemCode, IsEnabled, Source, CreatedAtUtc, UpdatedAtUtc, Ordering, InsertDateTime) VALUES ({isolatedActivationId}, {activationOnlyTenantId}, {legacyCompanyId}, {"inventory"}, 1, {"Provisioning"}, {now}, {now}, 1, {now})",
					TestContext.Current.CancellationToken);

				context.ChangeTracker.Clear();
				var activationOnlyTenant = await context.Tenants.SingleAsync(t => t.Id == activationOnlyTenantId, TestContext.Current.CancellationToken);
				context.Tenants.Remove(activationOnlyTenant);
				await Assert.ThrowsAsync<DbUpdateException>(
					() => context.SaveChangesAsync(TestContext.Current.CancellationToken));

				// Removing the activation unblocks deleting that Tenant and leaves legacyCompanyId clean for backfill below.
				context.ChangeTracker.Clear();
				await context.Database.ExecuteSqlInterpolatedAsync(
					$"DELETE FROM CompanyModuleActivations WHERE Id = {isolatedActivationId}",
					TestContext.Current.CancellationToken);
				await context.Database.ExecuteSqlInterpolatedAsync(
					$"DELETE FROM Tenants WHERE Id = {activationOnlyTenantId}",
					TestContext.Current.CancellationToken);
			}

			// RowVersion optimistic concurrency rejects stale concurrent modifications.
			await using (var writer1 = CreateContext(databaseName))
			await using (var writer2 = CreateContext(databaseName))
			{
				var row1 = await writer1.CompanyModuleActivations.SingleAsync(
					x => x.Id == activationAFinanceId, TestContext.Current.CancellationToken);
				var row2 = await writer2.CompanyModuleActivations.SingleAsync(
					x => x.Id == activationAFinanceId, TestContext.Current.CancellationToken);

				row1.IsEnabled = false;
				row1.Source = CompanyModuleActivationSources.Administration;
				row1.UpdatedAtUtc = now.AddMinutes(5);
				await writer1.SaveChangesAsync(TestContext.Current.CancellationToken);

				row2.IsEnabled = true;
				row2.Source = CompanyModuleActivationSources.Administration;
				row2.UpdatedAtUtc = now.AddMinutes(6);
				await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
					() => writer2.SaveChangesAsync(TestContext.Current.CancellationToken));
			}

			// Live SQL Server TenantManifestBackfillService stamps TenantId onto pre-backfill CompanyModuleActivations.
			var legacyTenantId = Guid.NewGuid();
			var manifest = new TenantBackfillManifest(
			[
				new TenantBackfillManifestEntry(tenantId, "مشتری اول", "cust-mod-1", null, [companyAId, companyBId]),
				new TenantBackfillManifestEntry(legacyTenantId, "مشتری قدیمی", "cust-legacy", null, [legacyCompanyId]),
			]);
			var digest = TenantManifestBackfillService.ComputeManifestSha256(manifest);
			var appSettings = new ApplicationSettings
			{
				MasterUsername = "infra-master",
				MasterPassword = new PasswordHashService().Hash("Infra-Master-Strong-2026!"),
			};

			await using (var backfillDb = CreateContext(databaseName))
			{
				var report = await new TenantManifestBackfillService(backfillDb, TimeProvider.System, appSettings)
					.ExecuteAsync(
						manifest with { ApprovedBy = "infra-master", ExpectedSha256 = digest },
						apply: true,
						TestContext.Current.CancellationToken);
				Assert.True(report.Succeeded, report.ErrorMessage);
				Assert.Equal(1, report.ChildRowsBackfilled);
			}

			await using (var verifyBackfillDb = CreateContext(databaseName))
			{
				var legacyRow = await verifyBackfillDb.CompanyModuleActivations
					.SingleAsync(x => x.CompanyId == legacyCompanyId, TestContext.Current.CancellationToken);
				Assert.Equal(legacyTenantId, legacyRow.TenantId);
			}

			// Verify Down and Up reversibility back to PreviousMigration and forward again.
			await using (var reversibilityDb = CreateContext(databaseName))
			{
				await reversibilityDb.GetService<IMigrator>().MigrateAsync(
					PreviousMigration, TestContext.Current.CancellationToken);

				var remainingTables = await reversibilityDb.Database
					.SqlQueryRaw<string>(
						"SELECT [name] AS [Value] FROM sys.tables WHERE [name] = 'CompanyModuleActivations'")
					.ToListAsync(TestContext.Current.CancellationToken);
				Assert.Empty(remainingTables);

				// Parent Companies and Tenants remain intact after Down.
				Assert.Equal(3, await reversibilityDb.Database
					.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [Companies]")
					.SingleAsync(TestContext.Current.CancellationToken));
				Assert.Equal(2, await reversibilityDb.Database
					.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM [Tenants]")
					.SingleAsync(TestContext.Current.CancellationToken));

				await reversibilityDb.Database.MigrateAsync(TestContext.Current.CancellationToken);
				Assert.Empty(await reversibilityDb.Database.GetPendingMigrationsAsync(TestContext.Current.CancellationToken));
				Assert.Empty(await reversibilityDb.CompanyModuleActivations.ToListAsync(TestContext.Current.CancellationToken));
			}
		});
	}
}
