using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryGoodsGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryGoodsGroups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StableKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Level = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(6)", maxLength: 6, nullable: false),
                    CodeKey = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NormalizedTitle = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    LatinTitle = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsLastLayer = table.Column<bool>(type: "bit", nullable: false),
                    KeepsSubGroups = table.Column<bool>(type: "bit", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    IsRemoved = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_InventoryGoodsGroups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsGroups_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsGroups_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsGroups_CompanyId_FiscalPeriodId_ParentKey_CodeKey",
                table: "InventoryGoodsGroups",
                columns: new[] { "CompanyId", "FiscalPeriodId", "ParentKey", "CodeKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsGroups_CompanyId_FiscalPeriodId_ParentKey_NormalizedTitle",
                table: "InventoryGoodsGroups",
                columns: new[] { "CompanyId", "FiscalPeriodId", "ParentKey", "NormalizedTitle" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsGroups_CompanyId_FiscalPeriodId_StableKey",
                table: "InventoryGoodsGroups",
                columns: new[] { "CompanyId", "FiscalPeriodId", "StableKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsGroups_FiscalPeriodId_CompanyId",
                table: "InventoryGoodsGroups",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsGroups_TenantId",
                table: "InventoryGoodsGroups",
                column: "TenantId");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000021', 'inventory.goods.view', N'مشاهده کالا', N'اجازه مشاهده کالاها، گروه‌های کالا و سوابق آن‌ها.', 30032, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000022', 'inventory.goods.create', N'تعریف کالا', N'اجازه تعریف کالا و گروه کالا.', 30033, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000023', 'inventory.goods.edit', N'ویرایش کالا', N'اجازه ویرایش کالا و گروه کالا.', 30034, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000024', 'inventory.goods.deactivate', N'تغییر وضعیت کالا', N'اجازه فعال یا غیرفعال کردن کالا و گروه کالا.', 30035, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.goods.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1230-4d00-8000-000000000025', 'inventory.goods.delete', N'حذف کالا', N'اجازه حذف کالا و گروه کالای استفاده‌نشده.', 30036, SYSDATETIME());");
            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_InventoryGoodsGroups_FiscalPeriodGuard] ON [InventoryGoodsGroups] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [TR_InventoryGoodsGroups_FiscalPeriodGuard];");
            migrationBuilder.Sql("DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1230-4d00-8000-000000000021', 'f47a2026-1230-4d00-8000-000000000022', 'f47a2026-1230-4d00-8000-000000000023', 'f47a2026-1230-4d00-8000-000000000024', 'f47a2026-1230-4d00-8000-000000000025') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);");

            migrationBuilder.DropTable(
                name: "InventoryGoodsGroups");
        }
    }
}
