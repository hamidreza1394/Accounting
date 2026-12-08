using Data;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Pins the post-D-121 Core Tenant + Company ownership model, keeps the remaining Trade
/// legacy <c>TenantId</c> columns explicitly inventoried until D-122 is decided, and pins the
/// dual-ownership shape (independent TenantId and CompanyId) of the S3 Trade tables.
/// </summary>
public sealed class LegacyTenantIdEntityContractTests
{
	// Core entities that carry true Tenant ownership (nullable Guid? TenantId -> Domain.Tenant during D-092 staged transition).
	private static readonly string[] CoreTrueTenantOwnedEntities =
	[
		"Company.TenantId",
		"CompanyEmployee.TenantId",
		"CompanyEmployeeAssignment.TenantId",
		"CompanyEmployeePhoto.TenantId",
		"CompanyMembershipRequest.TenantId",
		"CompanyModuleActivation.TenantId",
		"CompanyOrganizationalUnit.TenantId",
		"CompanyPosition.TenantId",
		"CompanyRole.TenantId",
		"FiscalPeriod.TenantId",
		"SecurityAuditEvent.TenantId",
		"User.TenantId",
		"UserCompanyMembership.TenantId",
		// The operational command inbox stores the tenant it resolved from the signed customer
		// reference for audit and for the future read-only lock scope (D-131/D-134).
		"VendorOperationalCommandInbox.TenantId",
	];

	// Core company-owned/audit entities whose former legacy TenantId/DestinationTenantId columns were renamed to CompanyId/DestinationCompanyId.
	private static readonly string[] CoreCompanyOwnedColumns =
	[
		"CompanyEmployee.CompanyId",
		"CompanyEmployeeAssignment.CompanyId",
		"CompanyEmployeePhoto.CompanyId",
		"CompanyMembershipRequest.DestinationCompanyId",
		"CompanyModuleActivation.CompanyId",
		"CompanyOrganizationalUnit.CompanyId",
		"CompanyPosition.CompanyId",
		"CompanyRole.CompanyId",
		"FiscalPeriod.CompanyId",
		"SecurityAuditEvent.CompanyId",
		"UserCompanyMembership.CompanyId",
	];

	// Trade entities keep their existing schema until D-122 is approved.
	private static readonly string[] LegacyTradeEntities =
	[
		"Party.TenantId",
		"PartyBankAccount.TenantId",
		"PartyRoleAssignment.TenantId",
		"Product.TenantId",
		"ProductIdentifier.TenantId",
	];

	// S3 Trade entities (S3-1/S3-2 persistence) carry two independent identifiers from the start:
	// a true TenantId plus a CompanyId, with no equation between them (D-087, D-120) and no
	// foreign key to Core (D-090).
	private static readonly string[] DualOwnershipTradeEntities =
	[
		"ImportCaseItemChangeRow",
		"ImportCaseItemRow",
		"ImportCaseRow",
		"ProformaRevisionLineRow",
		"ProformaRevisionPaymentStageRow",
		"ProformaRevisionRow",
		"ProformaRow",
		"ProformaValidityChangeRow",
		"TradeBusinessProfileIncotermRow",
		"TradeBusinessProfileVersionRow",
	];

	[Fact]
	public void TheCoreModel_HasFirstClassTenantAndExplicitTenantAndCompanyColumns()
	{
		using var context = new DatabaseContext(new DbContextOptionsBuilder<DatabaseContext>()
			.UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=Farano_LegacyTenantContract;Trusted_Connection=True;").Options);

		var tenantEntity = context.Model.FindEntityType(typeof(Domain.Tenant));
		Assert.NotNull(tenantEntity);
		Assert.Equal("Tenants", tenantEntity!.GetTableName());

		Assert.Equal(CoreTrueTenantOwnedEntities, TenantColumns(context.Model));

		foreach (var qualified in CoreTrueTenantOwnedEntities)
		{
			var entityName = qualified.Split('.')[0];
			var entity = context.Model.GetEntityTypes().Single(e => e.ClrType.Name == entityName);
			var prop = entity.FindProperty("TenantId");
			Assert.NotNull(prop);
			Assert.Equal(typeof(Guid?), prop!.ClrType);
			Assert.True(prop.IsNullable);

			var fk = Assert.Single(entity.GetForeignKeys(), k =>
				k.Properties.Select(p => p.Name).SequenceEqual(new[] { "TenantId" }));
			Assert.Equal(typeof(Domain.Tenant), fk.PrincipalEntityType.ClrType);
			Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
		}

		foreach (var qualified in CoreCompanyOwnedColumns)
		{
			var parts = qualified.Split('.');
			var entity = context.Model.GetEntityTypes().Single(e => e.ClrType.Name == parts[0]);
			Assert.NotNull(entity.FindProperty(parts[1]));
		}

		// D-118: UserSession and LoginLog stay bound through UserId and never duplicate TenantId/CompanyId.
		foreach (var type in new[] { typeof(Domain.UserSession), typeof(Domain.LoginLog) })
		{
			var entity = context.Model.FindEntityType(type)!;
			Assert.Null(entity.FindProperty("TenantId"));
			Assert.Null(entity.FindProperty("CompanyId"));
		}
	}

	[Fact]
	public void TheTradeModel_HasExactlyTheDeclaredLegacyTenantColumns()
	{
		using var context = new TradeDbContext(new DbContextOptionsBuilder<TradeDbContext>()
			.UseSqlServer("Server=localhost;Database=Trade_LegacyTenantContract;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True").Options);

		var tradeTenantColumns = TenantColumns(context.Model)
			.Where(qualified => DualOwnershipTradeEntities.Contains(qualified.Split('.')[0]) == false)
			.Order(StringComparer.Ordinal)
			.ToArray();
		Assert.Equal(LegacyTradeEntities, tradeTenantColumns);
	}

	[Fact]
	public void TheS3TradeEntities_HaveIndependentTenantAndCompanyColumns_WithNoCoreForeignKey()
	{
		using var context = new TradeDbContext(new DbContextOptionsBuilder<TradeDbContext>()
			.UseSqlServer("Server=localhost;Database=Trade_LegacyTenantContract;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True").Options);

		foreach (var entityName in DualOwnershipTradeEntities)
		{
			var entity = context.Model.GetEntityTypes().Single(e => e.ClrType.Name == entityName);
			var tenant = entity.FindProperty("TenantId");
			var company = entity.FindProperty("CompanyId");
			Assert.NotNull(tenant);
			Assert.NotNull(company);
			Assert.False(tenant!.IsNullable);
			Assert.False(company!.IsNullable);

			// D-090: no Trade foreign key may point into a Core entity type.
			foreach (var foreignKey in entity.GetForeignKeys())
			{
				Assert.StartsWith("Faranou.Modules.Trade", foreignKey.PrincipalEntityType.ClrType.Namespace);
			}
		}
	}

	private static string[] TenantColumns(IModel model) =>
		model.GetEntityTypes()
			.Where(e => !e.IsOwned() && e.BaseType is null)
			.SelectMany(e => e.GetProperties()
				.Where(p => p.Name.EndsWith("TenantId", StringComparison.Ordinal))
				.Select(p => $"{e.ClrType.Name}.{p.Name}"))
			.Order(StringComparer.Ordinal)
			.ToArray();
}
