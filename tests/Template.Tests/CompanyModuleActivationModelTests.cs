using Data;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Security;
using Infrastructure.Settings;
using Infrastructure.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Verifies the domain invariants, EF Core mapping, <see cref="DatabaseContext"/> save-time
/// guards, and <see cref="TenantManifestBackfillService"/> integration for
/// <see cref="CompanyModuleActivation"/>.
/// </summary>
public sealed class CompanyModuleActivationModelTests
{
	private static DatabaseContext CreateModelContext()
	{
		var options = new DbContextOptionsBuilder<DatabaseContext>()
			.UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=Farano_ModuleActivationModelTests;Trusted_Connection=True;")
			.Options;

		return new DatabaseContext(options);
	}

	private static DatabaseContext CreateInMemoryDatabase()
	{
		var options = new DbContextOptionsBuilder<DatabaseContext>()
			.UseInMemoryDatabase("CompanyModuleActivationTests_" + Guid.NewGuid().ToString("N"))
			.Options;

		return new DatabaseContext(options);
	}

	[Fact]
	public void CompanyModuleSubsystems_StayInExactOrdinalParityWithLicenseSubsystemCodes()
	{
		var expected = new[]
		{
			LicenseSubsystemCodes.Finance,
			LicenseSubsystemCodes.Inventory,
			LicenseSubsystemCodes.Sales,
			LicenseSubsystemCodes.TradeImport,
			LicenseSubsystemCodes.Treasury,
		};

		Assert.Equal(expected, CompanyModuleSubsystems.All);

		foreach (var code in expected)
		{
			Assert.True(CompanyModuleSubsystems.IsAllowed(code));
			Assert.True(LicenseSubsystemCodes.IsAllowedCompanyModule(code));
		}

		foreach (var rejected in new string?[]
		{
			null,
			"",
			" ",
			"FINANCE",
			"Sales",
			"trade_import",
			"core",
			"hr",
			"vendor",
			"reporting",
			"*",
			"finance.*",
		})
		{
			Assert.False(CompanyModuleSubsystems.IsAllowed(rejected));
			Assert.False(LicenseSubsystemCodes.IsAllowedCompanyModule(rejected));
		}
	}

	[Fact]
	public void DomainRules_FailClosedOnEveryInvalidFieldAndAcceptCanonicalStates()
	{
		var companyId = Guid.NewGuid();
		var tenantId = Guid.NewGuid();
		var actorId = Guid.NewGuid();
		var createdAt = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
		var updatedAt = createdAt.AddMinutes(5);

		Assert.Equal(
			CompanyModuleActivationRuleViolation.None,
			CompanyModuleActivationRules.Validate(
				companyId,
				tenantId,
				CompanyModuleSubsystems.Finance,
				CompanyModuleActivationSources.Provisioning,
				createdAt,
				createdAt,
				updatedByUserId: null,
				changeReason: null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.None,
			CompanyModuleActivationRules.Validate(
				companyId,
				tenantId: null,
				CompanyModuleSubsystems.TradeImport,
				CompanyModuleActivationSources.Administration,
				createdAt,
				updatedAt,
				actorId,
				"فعال‌سازی اولیه پس از بررسی لایسنس"));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidCompanyId,
			CompanyModuleActivationRules.Validate(
				Guid.Empty, tenantId, CompanyModuleSubsystems.Finance, CompanyModuleActivationSources.Provisioning, createdAt, updatedAt, null, null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidTenantId,
			CompanyModuleActivationRules.Validate(
				companyId, Guid.Empty, CompanyModuleSubsystems.Finance, CompanyModuleActivationSources.Provisioning, createdAt, updatedAt, null, null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidSubsystemCode,
			CompanyModuleActivationRules.Validate(
				companyId, tenantId, "FINANCE", CompanyModuleActivationSources.Provisioning, createdAt, updatedAt, null, null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidSubsystemCode,
			CompanyModuleActivationRules.Validate(
				companyId, tenantId, "hr", CompanyModuleActivationSources.Administration, createdAt, updatedAt, actorId, null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidSource,
			CompanyModuleActivationRules.Validate(
				companyId, tenantId, CompanyModuleSubsystems.Finance, "provisioning", createdAt, updatedAt, null, null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidUpdatedByUserId,
			CompanyModuleActivationRules.Validate(
				companyId, tenantId, CompanyModuleSubsystems.Finance, CompanyModuleActivationSources.Administration, createdAt, updatedAt, Guid.Empty, null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidTimestamps,
			CompanyModuleActivationRules.Validate(
				companyId, tenantId, CompanyModuleSubsystems.Finance, CompanyModuleActivationSources.Administration, updatedAt, createdAt, actorId, null));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidChangeReason,
			CompanyModuleActivationRules.Validate(
				companyId, tenantId, CompanyModuleSubsystems.Finance, CompanyModuleActivationSources.Administration, createdAt, updatedAt, actorId, new string('x', 501)));

		Assert.Equal(
			CompanyModuleActivationRuleViolation.InvalidChangeReason,
			CompanyModuleActivationRules.Validate(
				companyId, tenantId, CompanyModuleSubsystems.Finance, CompanyModuleActivationSources.Administration, createdAt, updatedAt, actorId, "line1\nline2"));
	}

	[Fact]
	public void EfCoreModel_MapsCompanyModuleActivationsWithStrictIndexesForeignKeysAndUtcConverters()
	{
		using var context = CreateModelContext();
		var entity = context.Model.FindEntityType(typeof(CompanyModuleActivation));
		Assert.NotNull(entity);
		Assert.Equal("CompanyModuleActivations", entity!.GetTableName());
		Assert.Equal("Id", Assert.Single(entity.FindPrimaryKey()!.Properties).Name);

		var subsystemProp = entity.FindProperty(nameof(CompanyModuleActivation.SubsystemCode));
		Assert.NotNull(subsystemProp);
		Assert.False(subsystemProp!.IsNullable);
		Assert.Equal(64, subsystemProp.GetMaxLength());
		Assert.Equal(false, subsystemProp.IsUnicode());

		var sourceProp = entity.FindProperty(nameof(CompanyModuleActivation.Source));
		Assert.NotNull(sourceProp);
		Assert.False(sourceProp!.IsNullable);
		Assert.Equal(32, sourceProp.GetMaxLength());
		Assert.Equal(false, sourceProp.IsUnicode());

		var reasonProp = entity.FindProperty(nameof(CompanyModuleActivation.ChangeReason));
		Assert.NotNull(reasonProp);
		Assert.True(reasonProp!.IsNullable);
		Assert.Equal(500, reasonProp.GetMaxLength());

		var rowVersion = entity.FindProperty(nameof(CompanyModuleActivation.RowVersion));
		Assert.NotNull(rowVersion);
		Assert.Equal("rowversion", rowVersion!.GetColumnType(), ignoreCase: true);
		Assert.True(rowVersion.IsConcurrencyToken);
		Assert.Equal(ValueGenerated.OnAddOrUpdate, rowVersion.ValueGenerated);

		foreach (var utcName in new[]
		{
			nameof(CompanyModuleActivation.CreatedAtUtc),
			nameof(CompanyModuleActivation.UpdatedAtUtc),
		})
		{
			var utcProp = entity.FindProperty(utcName);
			Assert.NotNull(utcProp);
			Assert.NotNull(utcProp!.GetValueConverter());
		}

		var uniqueCompanySubsystem = Assert.Single(entity.GetIndexes(), index =>
			index.Properties.Select(p => p.Name).SequenceEqual(new[] { "CompanyId", "SubsystemCode" }));
		Assert.True(uniqueCompanySubsystem.IsUnique);

		var companyEnabledIndex = Assert.Single(entity.GetIndexes(), index =>
			index.Properties.Select(p => p.Name).SequenceEqual(new[] { "CompanyId", "IsEnabled" }));
		Assert.False(companyEnabledIndex.IsUnique);

		var tenantIndex = Assert.Single(entity.GetIndexes(), index =>
			index.Properties.Select(p => p.Name).SequenceEqual(new[] { "TenantId" }));
		Assert.False(tenantIndex.IsUnique);

		var companyFk = Assert.Single(entity.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(Company));
		Assert.True(companyFk.IsRequired);
		Assert.Equal(DeleteBehavior.Restrict, companyFk.DeleteBehavior);

		var tenantFk = Assert.Single(entity.GetForeignKeys(), fk => fk.PrincipalEntityType.ClrType == typeof(Tenant));
		Assert.False(tenantFk.IsRequired);
		Assert.Equal(DeleteBehavior.Restrict, tenantFk.DeleteBehavior);
	}

	[Fact]
	public async Task SaveChanges_SyncsCompanyTenantId_RejectsMismatchedTenant_AndBlocksImmutableIdentityMutation()
	{
		await using var db = CreateInMemoryDatabase();
		var tenantA = new Tenant { Name = "Tenant A", CustomerReference = "cust-a", IsActive = true };
		var tenantB = new Tenant { Name = "Tenant B", CustomerReference = "cust-b", IsActive = true };
		var companyA = new Company { Name = "Company A", TenantId = tenantA.Id, IsActive = true };
		db.Tenants.AddRange(tenantA, tenantB);
		db.Companies.Add(companyA);
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var now = new DateTime(2026, 12, 2, 11, 0, 0, DateTimeKind.Utc);
		var activation = new CompanyModuleActivation
		{
			CompanyId = companyA.Id,
			SubsystemCode = CompanyModuleSubsystems.Finance,
			IsEnabled = true,
			Source = CompanyModuleActivationSources.Provisioning,
			CreatedAtUtc = now,
			UpdatedAtUtc = now,
		};
		db.CompanyModuleActivations.Add(activation);
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		// TenantId is automatically synced from Company.TenantId when omitted by caller.
		Assert.Equal(tenantA.Id, activation.TenantId);

		// Mismatched explicit TenantId fails closed.
		var mismatched = new CompanyModuleActivation
		{
			CompanyId = companyA.Id,
			TenantId = tenantB.Id,
			SubsystemCode = CompanyModuleSubsystems.Sales,
			IsEnabled = true,
			Source = CompanyModuleActivationSources.Administration,
			CreatedAtUtc = now,
			UpdatedAtUtc = now,
		};
		db.CompanyModuleActivations.Add(mismatched);
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
		db.Entry(mismatched).State = EntityState.Detached;

		// Legitimate toggle updates IsEnabled, Source, UpdatedAtUtc, UpdatedByUserId, ChangeReason.
		var adminUserId = Guid.NewGuid();
		activation.IsEnabled = false;
		activation.Source = CompanyModuleActivationSources.Administration;
		activation.UpdatedAtUtc = now.AddMinutes(10);
		activation.UpdatedByUserId = adminUserId;
		activation.ChangeReason = "غیرفعال‌سازی موقت توسط مدیر شرکت";
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		// Mutating SubsystemCode on an existing row is rejected.
		activation.SubsystemCode = CompanyModuleSubsystems.Inventory;
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
		await db.Entry(activation).ReloadAsync(TestContext.Current.CancellationToken);

		// Reassigning an already-populated TenantId is rejected.
		activation.TenantId = tenantB.Id;
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
		await db.Entry(activation).ReloadAsync(TestContext.Current.CancellationToken);

		// Populating a previously-null TenantId on a Modified activation must match Company.TenantId (including pending Company changes).
		var legacyCompany = new Company { Name = "Unbackfilled Company", TenantId = null, IsActive = true };
		db.Companies.Add(legacyCompany);
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var legacyActivation = new CompanyModuleActivation
		{
			CompanyId = legacyCompany.Id,
			TenantId = null,
			SubsystemCode = CompanyModuleSubsystems.Treasury,
			IsEnabled = true,
			Source = CompanyModuleActivationSources.Provisioning,
			CreatedAtUtc = now,
			UpdatedAtUtc = now,
		};
		db.CompanyModuleActivations.Add(legacyActivation);
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		// Reject null -> tenantB when Company.TenantId is still null.
		legacyActivation.TenantId = tenantB.Id;
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => db.SaveChangesAsync(TestContext.Current.CancellationToken));
		await db.Entry(legacyActivation).ReloadAsync(TestContext.Current.CancellationToken);

		// Reject null -> tenantB when Company.TenantId is concurrently stamped to tenantA.
		legacyCompany.TenantId = tenantA.Id;
		legacyActivation.TenantId = tenantB.Id;
		await Assert.ThrowsAsync<InvalidOperationException>(
			() => db.SaveChangesAsync(TestContext.Current.CancellationToken));

		// Accept null -> tenantA when Company.TenantId and activation.TenantId agree.
		legacyActivation.TenantId = tenantA.Id;
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);
		Assert.Equal(tenantA.Id, legacyActivation.TenantId);
	}

	[Fact]
	public async Task TenantManifestBackfillService_BackfillsNullTenantIdAndRejectsConflictingActivationTenant()
	{
		await using var db = CreateInMemoryDatabase();
		var company = new Company { Name = "Legacy Co", TenantId = null, IsActive = true };
		db.Companies.Add(company);
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
		var preBackfillActivation = new CompanyModuleActivation
		{
			CompanyId = company.Id,
			TenantId = null,
			SubsystemCode = CompanyModuleSubsystems.Finance,
			IsEnabled = true,
			Source = CompanyModuleActivationSources.Provisioning,
			CreatedAtUtc = now,
			UpdatedAtUtc = now,
		};
		db.CompanyModuleActivations.Add(preBackfillActivation);
		await db.SaveChangesAsync(TestContext.Current.CancellationToken);

		var targetTenantId = Guid.NewGuid();
		var otherTenantId = Guid.NewGuid();
		var baseManifest = new TenantBackfillManifest(
		[
			new TenantBackfillManifestEntry(targetTenantId, "Backfilled Tenant", "cust-backfill", "backfill.example.test", [company.Id]),
		]);
		var digest = TenantManifestBackfillService.ComputeManifestSha256(baseManifest);
		var appSettings = new ApplicationSettings
		{
			MasterUsername = "infra-master",
			MasterPassword = new PasswordHashService().Hash("Infra-Master-Strong-2026!"),
		};
		var service = new TenantManifestBackfillService(db, TimeProvider.System, appSettings);

		// Dry-run counts the pre-backfill activation in ChildRowsBackfilled without mutating DB.
		var dryRun = await service.ExecuteAsync(baseManifest, apply: false, TestContext.Current.CancellationToken);
		Assert.True(dryRun.Succeeded);
		Assert.Equal(1, dryRun.ChildRowsBackfilled);
		Assert.Null((await db.CompanyModuleActivations.FindAsync([preBackfillActivation.Id], TestContext.Current.CancellationToken))!.TenantId);

		// Apply stamps TenantId on the CompanyModuleActivation row.
		var applied = await service.ExecuteAsync(
			baseManifest with { ApprovedBy = "infra-master", ExpectedSha256 = digest },
			apply: true,
			TestContext.Current.CancellationToken);
		Assert.True(applied.Succeeded, applied.ErrorMessage);
		Assert.Equal(1, applied.ChildRowsBackfilled);
		Assert.Equal(
			targetTenantId,
			(await db.CompanyModuleActivations.FindAsync([preBackfillActivation.Id], TestContext.Current.CancellationToken))!.TenantId);

		// If another company has an activation pre-stamped to a conflicting TenantId, backfill fails closed.
		await using var conflictDb = CreateInMemoryDatabase();
		var conflictCompany = new Company { Name = "Conflict Co", TenantId = otherTenantId, IsActive = true };
		conflictDb.Companies.Add(conflictCompany);
		conflictDb.CompanyModuleActivations.Add(new CompanyModuleActivation
		{
			CompanyId = conflictCompany.Id,
			TenantId = otherTenantId,
			SubsystemCode = CompanyModuleSubsystems.Sales,
			IsEnabled = true,
			Source = CompanyModuleActivationSources.Provisioning,
			CreatedAtUtc = now,
			UpdatedAtUtc = now,
		});
		await conflictDb.SaveChangesAsync(TestContext.Current.CancellationToken);

		// Simulate drifted company row with null TenantId while child activation still carries otherTenantId.
		conflictCompany.TenantId = null;
		await conflictDb.SaveChangesAsync(TestContext.Current.CancellationToken);

		var conflictManifest = new TenantBackfillManifest(
		[
			new TenantBackfillManifestEntry(targetTenantId, "Target Tenant", "cust-target", null, [conflictCompany.Id]),
		]);
		var conflictReport = await new TenantManifestBackfillService(conflictDb, TimeProvider.System, appSettings)
			.ExecuteAsync(conflictManifest, apply: false, TestContext.Current.CancellationToken);
		Assert.False(conflictReport.Succeeded);
		Assert.Equal("child_row_tenant_mismatch", conflictReport.ErrorCode);
	}
}
