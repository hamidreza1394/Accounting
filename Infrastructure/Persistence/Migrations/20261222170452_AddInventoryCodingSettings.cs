using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryCodingSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryCodingSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Separator = table.Column<string>(type: "varchar(1)", unicode: false, maxLength: 1, nullable: false),
                    AutoCode = table.Column<bool>(type: "bit", nullable: false),
                    ItemSerialEnabled = table.Column<bool>(type: "bit", nullable: false),
                    ItemSerialKind = table.Column<int>(type: "int", nullable: false),
                    ItemSerialLength = table.Column<int>(type: "int", nullable: false),
                    WarehouseCodeLength = table.Column<int>(type: "int", nullable: false),
                    StorageCenterCodeLength = table.Column<int>(type: "int", nullable: false),
                    AllowManualCode = table.Column<bool>(type: "bit", nullable: false),
                    UniqueName = table.Column<bool>(type: "bit", nullable: false),
                    UniqueLatinName = table.Column<bool>(type: "bit", nullable: false),
                    AllowRenameWithTransactions = table.Column<bool>(type: "bit", nullable: false),
                    LastLayerOnly = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryCodingSettings", x => x.Id);
                    table.UniqueConstraint("AK_InventoryCodingSettings_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_InventoryCodingSettings_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCodingSettings_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryCodingSettings_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryCodingLayers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StableKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SettingsId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Length = table.Column<int>(type: "int", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryCodingLayers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryCodingLayers_InventoryCodingSettings_TenantId_CompanyId_SettingsId",
                        columns: x => new { x.TenantId, x.CompanyId, x.SettingsId },
                        principalTable: "InventoryCodingSettings",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InventoryCodingLayers_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryItemAttributes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StableKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    SettingsId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Length = table.Column<int>(type: "int", nullable: false),
                    IsTree = table.Column<bool>(type: "bit", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryItemAttributes", x => x.Id);
                    table.UniqueConstraint("AK_InventoryItemAttributes_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_InventoryItemAttributes_InventoryCodingSettings_TenantId_CompanyId_SettingsId",
                        columns: x => new { x.TenantId, x.CompanyId, x.SettingsId },
                        principalTable: "InventoryCodingSettings",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InventoryItemAttributes_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryAttributeTreeLevels",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StableKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    AttributeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Length = table.Column<int>(type: "int", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryAttributeTreeLevels", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryAttributeTreeLevels_InventoryItemAttributes_TenantId_CompanyId_AttributeId",
                        columns: x => new { x.TenantId, x.CompanyId, x.AttributeId },
                        principalTable: "InventoryItemAttributes",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InventoryAttributeTreeLevels_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryAttributeValues",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StableKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordinal = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    AttributeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryAttributeValues", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryAttributeValues_InventoryItemAttributes_TenantId_CompanyId_AttributeId",
                        columns: x => new { x.TenantId, x.CompanyId, x.AttributeId },
                        principalTable: "InventoryItemAttributes",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_InventoryAttributeValues_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryAttributeTreeLevels_TenantId_CompanyId_AttributeId",
                table: "InventoryAttributeTreeLevels",
                columns: new[] { "TenantId", "CompanyId", "AttributeId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryAttributeValues_TenantId_CompanyId_AttributeId",
                table: "InventoryAttributeValues",
                columns: new[] { "TenantId", "CompanyId", "AttributeId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCodingLayers_TenantId_CompanyId_SettingsId",
                table: "InventoryCodingLayers",
                columns: new[] { "TenantId", "CompanyId", "SettingsId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCodingSettings_CompanyId_FiscalPeriodId",
                table: "InventoryCodingSettings",
                columns: new[] { "CompanyId", "FiscalPeriodId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryCodingSettings_FiscalPeriodId_CompanyId",
                table: "InventoryCodingSettings",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryItemAttributes_TenantId_CompanyId_SettingsId",
                table: "InventoryItemAttributes",
                columns: new[] { "TenantId", "CompanyId", "SettingsId" });

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.settings.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1222-4d00-8000-000000000001', 'inventory.settings.view', N'مشاهده تنظیمات انبار و کالا', N'اجازه مشاهده تنظیمات کدینگ کالا، ویژگی‌ها و کد انبار در دوره مالی.', 30001, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.settings.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1222-4d00-8000-000000000002', 'inventory.settings.edit', N'ویرایش تنظیمات انبار و کالا', N'اجازه ویرایش تنظیمات کدینگ کالا، ویژگی‌ها و کد انبار در دوره مالی.', 30002, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.settings.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1222-4d00-8000-000000000003', 'inventory.settings.create', N'ایجاد تنظیمات انبار و کالا', N'اجازه نخستین ثبت تنظیمات کدینگ کالا، ویژگی‌ها و کد انبار در دوره مالی.', 30003, SYSDATETIME());");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1222-4d00-8000-000000000001', 'f47a2026-1222-4d00-8000-000000000002', 'f47a2026-1222-4d00-8000-000000000003') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);");

            migrationBuilder.DropTable(
                name: "InventoryAttributeTreeLevels");

            migrationBuilder.DropTable(
                name: "InventoryAttributeValues");

            migrationBuilder.DropTable(
                name: "InventoryCodingLayers");

            migrationBuilder.DropTable(
                name: "InventoryItemAttributes");

            migrationBuilder.DropTable(
                name: "InventoryCodingSettings");
        }
    }
}
