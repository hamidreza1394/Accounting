using Data;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Pins the post-D-121 Core Tenant + Company ownership model and the D-120 Trade ownership shape: every Trade
/// entity carries an independent, non-nullable TenantId and CompanyId and has no foreign key into Core (D-090).
/// </summary>
public sealed class TenantCompanyOwnershipContractTests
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

	// Core entities whose TenantId is mandatory (non-nullable Guid, FK -> Domain.Tenant, Restrict). The Accounting
	// scope of an Individual has no Company; its tenant is server-resolved and never stored as null (D-087, D-141).
	private static readonly string[] CoreRequiredTenantOwnedEntities =
	[
		"AccountingScope.TenantId",
		"InventoryAttributeDefinition.TenantId",
		"InventoryAttributeTreeLevel.TenantId",
		"InventoryAttributeValue.TenantId",
		"InventoryCodingLayer.TenantId",
		"InventoryCodingSettings.TenantId",
		"InventoryGoodsFile.TenantId",
		"InventoryGoodsGroup.TenantId",
		"InventoryGoodsItem.TenantId",
		"InventoryGoodsLookup.TenantId",
		"InventoryListLayout.TenantId",
		"InventoryPrintTemplate.TenantId",
		"InventoryRegion.TenantId",
		"InventoryTaxId.TenantId",
		"InventoryWarehouseType.TenantId",
		"StorageCenter.TenantId",
		"StorageCenterAttachment.TenantId",
		"StoredFile.TenantId",
		"StorageCenterDock.TenantId",
		"StorageCenterDockPeriodSettings.TenantId",
		"StorageCenterDockWarehouse.TenantId",
		"UnitOfMeasure.TenantId",
		"UnitOfMeasureUpload.TenantId",
		"UnitOfMeasureVersion.TenantId",
		"UnitOfMeasureAttachment.TenantId",
		"UnitOfMeasureMessage.TenantId",
		"UnitOfMeasureNote.TenantId",
		"StorageCenterMessage.TenantId",
		"StorageCenterNote.TenantId",
		"StorageCenterPeriodSettings.TenantId",
		"Warehouse.TenantId",
		"WarehouseAttachment.TenantId",
		"WarehousePeriodSettings.TenantId",
		"WarehouseCenterPeriodAssignment.TenantId",
		"WarehouseItemPeriodSettings.TenantId",
		"StorageCenterDockWarehousePeriodLink.TenantId",
		"WarehouseItem.TenantId",
		"WarehouseMessage.TenantId",
		"WarehouseNote.TenantId",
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
		"InventoryAttributeDefinition.CompanyId",
		"InventoryAttributeTreeLevel.CompanyId",
		"InventoryAttributeValue.CompanyId",
		"InventoryCodingLayer.CompanyId",
		"InventoryCodingSettings.CompanyId",
		"InventoryGoodsFile.CompanyId",
		"InventoryGoodsGroup.CompanyId",
		"InventoryGoodsItem.CompanyId",
		"InventoryGoodsLookup.CompanyId",
		"InventoryListLayout.CompanyId",
		"InventoryPrintTemplate.CompanyId",
		"InventoryRegion.CompanyId",
		"InventoryTaxId.CompanyId",
		"InventoryWarehouseType.CompanyId",
		"StorageCenter.CompanyId",
		"StorageCenterAttachment.CompanyId",
		"StoredFile.CompanyId",
		"StorageCenterDock.CompanyId",
		"StorageCenterDockPeriodSettings.CompanyId",
		"StorageCenterDockWarehouse.CompanyId",
		"UnitOfMeasure.CompanyId",
		"UnitOfMeasureUpload.CompanyId",
		"UnitOfMeasureVersion.CompanyId",
		"UnitOfMeasureAttachment.CompanyId",
		"UnitOfMeasureMessage.CompanyId",
		"UnitOfMeasureNote.CompanyId",
		"StorageCenterMessage.CompanyId",
		"StorageCenterNote.CompanyId",
		"StorageCenterPeriodSettings.CompanyId",
		"Warehouse.CompanyId",
		"WarehouseAttachment.CompanyId",
		"WarehousePeriodSettings.CompanyId",
		"WarehouseCenterPeriodAssignment.CompanyId",
		"WarehouseItemPeriodSettings.CompanyId",
		"StorageCenterDockWarehousePeriodLink.CompanyId",
		"WarehouseItem.CompanyId",
		"WarehouseMessage.CompanyId",
		"WarehouseNote.CompanyId",
		"SecurityAuditEvent.CompanyId",
		"UserCompanyMembership.CompanyId",
	];

	// The complete Trade model. A new entity must be added here and therefore declare both identifiers.
	private static readonly string[] TradeEntities =
	[
		"ImportCaseItemChangeRow",
		"ImportCaseItemRow",
		"ImportCaseRow",
		"Party",
		"PartyBankAccount",
		"PartyRoleAssignment",
		"Product",
		"ProductIdentifier",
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

		Assert.Equal(
			CoreTrueTenantOwnedEntities.Concat(CoreRequiredTenantOwnedEntities).Order(StringComparer.Ordinal),
			TenantColumns(context.Model));

		foreach (var qualified in CoreRequiredTenantOwnedEntities)
		{
			var entityName = qualified.Split('.')[0];
			var entity = context.Model.GetEntityTypes().Single(e => e.ClrType.Name == entityName);
			var prop = entity.FindProperty("TenantId");
			Assert.NotNull(prop);
			Assert.Equal(typeof(Guid), prop!.ClrType);
			Assert.False(prop.IsNullable);

			var fk = Assert.Single(entity.GetForeignKeys(), k =>
				k.Properties.Select(p => p.Name).SequenceEqual(new[] { "TenantId" }));
			Assert.Equal(typeof(Domain.Tenant), fk.PrincipalEntityType.ClrType);
			Assert.Equal(DeleteBehavior.Restrict, fk.DeleteBehavior);
		}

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
	public void EveryTradeEntity_HasIndependentTenantAndCompanyColumns_WithNoCoreForeignKey()
	{
		using var context = new TradeDbContext(new DbContextOptionsBuilder<TradeDbContext>()
			.UseSqlServer("Server=localhost;Database=Trade_OwnershipContract;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True").Options);

		var entities = context.Model.GetEntityTypes().Where(e => !e.IsOwned()).ToArray();
		Assert.Equal(TradeEntities, entities.Select(e => e.ClrType.Name).Order(StringComparer.Ordinal));

		foreach (var entity in entities)
		{
			var tenant = entity.FindProperty("TenantId");
			var company = entity.FindProperty("CompanyId");
			Assert.NotNull(tenant);
			Assert.NotNull(company);
			Assert.Equal(typeof(Guid), tenant!.ClrType);
			Assert.Equal(typeof(Guid), company!.ClrType);
			Assert.False(tenant.IsNullable);
			Assert.False(company.IsNullable);
			Assert.Equal("TenantId", tenant.GetColumnName());
			Assert.Equal("CompanyId", company.GetColumnName());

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
