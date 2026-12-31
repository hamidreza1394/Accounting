using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryGoodsItems : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryGoodsItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StableKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GroupKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Serial = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    SerialKey = table.Column<string>(type: "nvarchar(32)", maxLength: 32, nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NormalizedTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    LatinTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ExternalCode = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    TechnicalNumber = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    UnitId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    NatureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Valuation = table.Column<int>(type: "int", nullable: false),
                    ValueClassId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReserveLevel = table.Column<int>(type: "int", nullable: false),
                    TaxId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TaxTitle = table.Column<string>(type: "nvarchar(300)", maxLength: 300, nullable: false),
                    TaxGroupId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CanBuy = table.Column<bool>(type: "bit", nullable: false),
                    CanSell = table.Column<bool>(type: "bit", nullable: false),
                    CanMake = table.Column<bool>(type: "bit", nullable: false),
                    IsNonStock = table.Column<bool>(type: "bit", nullable: false),
                    HasSerialNumbers = table.Column<bool>(type: "bit", nullable: false),
                    HasExpiryDate = table.Column<bool>(type: "bit", nullable: false),
                    ReservesByFactor = table.Column<bool>(type: "bit", nullable: false),
                    HoldsOnReceipt = table.Column<bool>(type: "bit", nullable: false),
                    HoldsOnIssue = table.Column<bool>(type: "bit", nullable: false),
                    TechnicalSpec = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    MakerId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    OtherSpec = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Length = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    Width = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    Height = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    Weight = table.Column<decimal>(type: "decimal(18,4)", nullable: true),
                    Extra1 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Extra2 = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Description = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    StatusReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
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
                    table.PrimaryKey("PK_InventoryGoodsItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsItems_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsItems_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InventoryGoodsLookups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NormalizedTitle = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_InventoryGoodsLookups", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsLookups_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsLookups_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsItems_CompanyId_FiscalPeriodId_GroupKey_SerialKey",
                table: "InventoryGoodsItems",
                columns: new[] { "CompanyId", "FiscalPeriodId", "GroupKey", "SerialKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsItems_CompanyId_FiscalPeriodId_NormalizedTitle",
                table: "InventoryGoodsItems",
                columns: new[] { "CompanyId", "FiscalPeriodId", "NormalizedTitle" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsItems_CompanyId_FiscalPeriodId_StableKey",
                table: "InventoryGoodsItems",
                columns: new[] { "CompanyId", "FiscalPeriodId", "StableKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsItems_FiscalPeriodId_CompanyId",
                table: "InventoryGoodsItems",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsItems_TenantId",
                table: "InventoryGoodsItems",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsLookups_CompanyId_Kind_NormalizedTitle",
                table: "InventoryGoodsLookups",
                columns: new[] { "CompanyId", "Kind", "NormalizedTitle" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsLookups_TenantId",
                table: "InventoryGoodsLookups",
                column: "TenantId");

            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_InventoryGoodsItems_FiscalPeriodGuard] ON [InventoryGoodsItems] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; END');");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS [TR_InventoryGoodsItems_FiscalPeriodGuard];");

            migrationBuilder.DropTable(
                name: "InventoryGoodsItems");

            migrationBuilder.DropTable(
                name: "InventoryGoodsLookups");
        }
    }
}
