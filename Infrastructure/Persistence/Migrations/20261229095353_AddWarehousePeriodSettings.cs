using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddWarehousePeriodSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_StorageCenterDockPeriodSettings_FiscalPeriodId_DockId",
                table: "StorageCenterDockPeriodSettings");

            migrationBuilder.AddUniqueConstraint(
                name: "AK_StorageCenterDockPeriodSettings_FiscalPeriodId_DockId",
                table: "StorageCenterDockPeriodSettings",
                columns: new[] { "FiscalPeriodId", "DockId" });

            migrationBuilder.CreateTable(
                name: "WarehousePeriodSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    StatusReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    CustomTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CustomTypeTitle = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    StockControl = table.Column<int>(type: "int", nullable: false),
                    NegativeStock = table.Column<int>(type: "int", nullable: false),
                    BlocksSales = table.Column<bool>(type: "bit", nullable: false),
                    TafsiliCode = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TafsiliTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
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
                    table.PrimaryKey("PK_WarehousePeriodSettings", x => x.Id);
                    table.UniqueConstraint("AK_WarehousePeriodSettings_FiscalPeriodId_WarehouseId", x => new { x.FiscalPeriodId, x.WarehouseId });
                    table.ForeignKey(
                        name: "FK_WarehousePeriodSettings_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehousePeriodSettings_InventoryWarehouseTypes_CustomTypeId",
                        column: x => x.CustomTypeId,
                        principalTable: "InventoryWarehouseTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehousePeriodSettings_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehousePeriodSettings_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WarehouseCenterPeriodAssignments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StorageCenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseCenterPeriodAssignments", x => x.Id);
                    table.UniqueConstraint("AK_WarehouseCenterPeriodAssignments_FiscalPeriodId_StorageCenterId_WarehouseId", x => new { x.FiscalPeriodId, x.StorageCenterId, x.WarehouseId });
                    table.ForeignKey(
                        name: "FK_WarehouseCenterPeriodAssignments_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehouseCenterPeriodAssignments_StorageCenterPeriodSettings_FiscalPeriodId_StorageCenterId",
                        columns: x => new { x.FiscalPeriodId, x.StorageCenterId },
                        principalTable: "StorageCenterPeriodSettings",
                        principalColumns: new[] { "FiscalPeriodId", "StorageCenterId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehouseCenterPeriodAssignments_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehouseCenterPeriodAssignments_WarehousePeriodSettings_FiscalPeriodId_WarehouseId",
                        columns: x => new { x.FiscalPeriodId, x.WarehouseId },
                        principalTable: "WarehousePeriodSettings",
                        principalColumns: new[] { "FiscalPeriodId", "WarehouseId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "WarehouseItemPeriodSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Location = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    MinQuantity = table.Column<decimal>(type: "decimal(18,3)", nullable: true),
                    MaxQuantity = table.Column<decimal>(type: "decimal(18,3)", nullable: true),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WarehouseItemPeriodSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WarehouseItemPeriodSettings_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehouseItemPeriodSettings_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WarehouseItemPeriodSettings_WarehousePeriodSettings_FiscalPeriodId_WarehouseId",
                        columns: x => new { x.FiscalPeriodId, x.WarehouseId },
                        principalTable: "WarehousePeriodSettings",
                        principalColumns: new[] { "FiscalPeriodId", "WarehouseId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenterDockWarehousePeriodLinks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StorageCenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DockId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageCenterDockWarehousePeriodLinks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockWarehousePeriodLinks_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockWarehousePeriodLinks_StorageCenterDockPeriodSettings_FiscalPeriodId_DockId",
                        columns: x => new { x.FiscalPeriodId, x.DockId },
                        principalTable: "StorageCenterDockPeriodSettings",
                        principalColumns: new[] { "FiscalPeriodId", "DockId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockWarehousePeriodLinks_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockWarehousePeriodLinks_WarehouseCenterPeriodAssignments_FiscalPeriodId_StorageCenterId_WarehouseId",
                        columns: x => new { x.FiscalPeriodId, x.StorageCenterId, x.WarehouseId },
                        principalTable: "WarehouseCenterPeriodAssignments",
                        principalColumns: new[] { "FiscalPeriodId", "StorageCenterId", "WarehouseId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockWarehousePeriodLinks_FiscalPeriodId_CompanyId",
                table: "StorageCenterDockWarehousePeriodLinks",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockWarehousePeriodLinks_FiscalPeriodId_DockId_WarehouseId",
                table: "StorageCenterDockWarehousePeriodLinks",
                columns: new[] { "FiscalPeriodId", "DockId", "WarehouseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockWarehousePeriodLinks_FiscalPeriodId_StorageCenterId_WarehouseId",
                table: "StorageCenterDockWarehousePeriodLinks",
                columns: new[] { "FiscalPeriodId", "StorageCenterId", "WarehouseId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockWarehousePeriodLinks_TenantId",
                table: "StorageCenterDockWarehousePeriodLinks",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseCenterPeriodAssignments_FiscalPeriodId_CompanyId",
                table: "WarehouseCenterPeriodAssignments",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseCenterPeriodAssignments_FiscalPeriodId_WarehouseId",
                table: "WarehouseCenterPeriodAssignments",
                columns: new[] { "FiscalPeriodId", "WarehouseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseCenterPeriodAssignments_TenantId",
                table: "WarehouseCenterPeriodAssignments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseItemPeriodSettings_FiscalPeriodId_CompanyId",
                table: "WarehouseItemPeriodSettings",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseItemPeriodSettings_FiscalPeriodId_WarehouseId_ProductId",
                table: "WarehouseItemPeriodSettings",
                columns: new[] { "FiscalPeriodId", "WarehouseId", "ProductId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseItemPeriodSettings_TenantId",
                table: "WarehouseItemPeriodSettings",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarehousePeriodSettings_CustomTypeId",
                table: "WarehousePeriodSettings",
                column: "CustomTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_WarehousePeriodSettings_FiscalPeriodId_Code",
                table: "WarehousePeriodSettings",
                columns: new[] { "FiscalPeriodId", "Code" },
                unique: true,
                filter: "[IsRemoved] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_WarehousePeriodSettings_FiscalPeriodId_CompanyId",
                table: "WarehousePeriodSettings",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_WarehousePeriodSettings_FiscalPeriodId_NormalizedName",
                table: "WarehousePeriodSettings",
                columns: new[] { "FiscalPeriodId", "NormalizedName" },
                unique: true,
                filter: "[IsRemoved] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_WarehousePeriodSettings_TenantId",
                table: "WarehousePeriodSettings",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_WarehousePeriodSettings_WarehouseId",
                table: "WarehousePeriodSettings",
                column: "WarehouseId");

            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_WarehousePeriodSettings_Guard] ON [WarehousePeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [InventoryWarehouseTypes] AS t ON t.[Id] = i.[CustomTypeId] WHERE t.[TenantId] <> i.[TenantId] OR t.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');");

            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_WarehouseCenterPeriodAssignments_Guard] ON [WarehouseCenterPeriodAssignments] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenters] AS c ON c.[Id] = i.[StorageCenterId] WHERE c.[TenantId] <> i.[TenantId] OR c.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');");

            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_WarehouseItemPeriodSettings_Guard] ON [WarehouseItemPeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');");

            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_StorageCenterDockWarehousePeriodLinks_Guard] ON [StorageCenterDockWarehousePeriodLinks] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [Warehouses] AS w ON w.[Id] = i.[WarehouseId] WHERE w.[TenantId] <> i.[TenantId] OR w.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenterDocks] AS d ON d.[Id] = i.[DockId] WHERE d.[TenantId] <> i.[TenantId] OR d.[CompanyId] <> i.[CompanyId] OR d.[CenterId] <> i.[StorageCenterId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');");

            migrationBuilder.Sql("INSERT INTO [WarehousePeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [Type], [CustomTypeId], [CustomTypeTitle], [StockControl], [NegativeStock], [BlocksSales], [TafsiliCode], [TafsiliTitle], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), w.[TenantId], w.[CompanyId], p.[Id], w.[Id], w.[Code], w.[Name], w.[NormalizedName], w.[Status], w.[StatusReason], w.[Type], w.[CustomTypeId], COALESCE(t.[Name], ''), w.[StockControl], w.[NegativeStock], w.[BlocksSales], w.[TafsiliCode], w.[TafsiliTitle], 0, w.[CreatedAtUtc], w.[CreatedByUserId], w.[UpdatedAtUtc], w.[UpdatedByUserId], w.[Ordering], SYSDATETIME() FROM [Warehouses] AS w CROSS APPLY (SELECT TOP (1) f.[Id] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = w.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p LEFT JOIN [InventoryWarehouseTypes] AS t ON t.[Id] = w.[CustomTypeId] AND t.[CompanyId] = w.[CompanyId] WHERE NOT EXISTS (SELECT 1 FROM [WarehousePeriodSettings] AS s WHERE s.[WarehouseId] = w.[Id]);");

            // The center and its docks need rows in that year before a warehouse can stay attached to them.
            migrationBuilder.Sql("INSERT INTO [StorageCenterPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [RegionId], [RegionTitle], [KeeperName], [Phone], [PostalCode], [Address], [TafsiliCode], [TafsiliTitle], [TafsiliSecondTitle], [TafsiliClassification], [TafsiliParentCode], [TafsiliCurrency], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), c.[TenantId], c.[CompanyId], p.[Id], c.[Id], c.[Code], c.[Name], c.[NormalizedName], c.[Status], c.[StatusReason], c.[RegionId], COALESCE(r.[Name], ''), c.[KeeperName], c.[Phone], c.[PostalCode], c.[Address], c.[TafsiliCode], c.[TafsiliTitle], c.[TafsiliSecondTitle], c.[TafsiliClassification], c.[TafsiliParentCode], c.[TafsiliCurrency], 0, c.[CreatedAtUtc], c.[CreatedByUserId], c.[UpdatedAtUtc], c.[UpdatedByUserId], c.[Ordering], SYSDATETIME() FROM [StorageCenters] AS c CROSS APPLY (SELECT TOP (1) f.[Id] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = c.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p LEFT JOIN [InventoryRegions] AS r ON r.[Id] = c.[RegionId] AND r.[CompanyId] = c.[CompanyId] WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterPeriodSettings] AS s WHERE s.[StorageCenterId] = c.[Id]);");

            migrationBuilder.Sql("INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), d.[TenantId], d.[CompanyId], s.[FiscalPeriodId], d.[CenterId], d.[Id], d.[Name], d.[IsActive], d.[IsDefault], 0, s.[CreatedAtUtc], s.[CreatedByUserId], s.[UpdatedAtUtc], s.[UpdatedByUserId], d.[Ordering], SYSDATETIME() FROM [StorageCenterDocks] AS d INNER JOIN [StorageCenterPeriodSettings] AS s ON s.[StorageCenterId] = d.[CenterId] AND s.[CompanyId] = d.[CompanyId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterDockPeriodSettings] AS x WHERE x.[DockId] = d.[Id]) AND (SELECT COUNT(*) FROM [StorageCenterPeriodSettings] AS n WHERE n.[StorageCenterId] = d.[CenterId]) = 1;");

            migrationBuilder.Sql("DECLARE @Copied TABLE ([StorageCenterId] uniqueidentifier NOT NULL, [FiscalPeriodId] uniqueidentifier NOT NULL, [SourcePeriodId] uniqueidentifier NOT NULL); INSERT INTO @Copied SELECT c.[Id], p.[Id], e.[FiscalPeriodId] FROM [StorageCenters] AS c CROSS APPLY (SELECT TOP (1) f.[Id], f.[StartDate] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = c.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p CROSS APPLY (SELECT TOP (1) s.[FiscalPeriodId], s.[IsRemoved] FROM [StorageCenterPeriodSettings] AS s INNER JOIN [FiscalPeriods] AS y ON y.[Id] = s.[FiscalPeriodId] WHERE s.[StorageCenterId] = c.[Id] AND y.[StartDate] < p.[StartDate] ORDER BY y.[StartDate] DESC, y.[Id] DESC) AS e WHERE e.[IsRemoved] = 0 AND EXISTS (SELECT 1 FROM [Warehouses] AS w WHERE w.[StorageCenterId] = c.[Id]) AND NOT EXISTS (SELECT 1 FROM [StorageCenterPeriodSettings] AS n WHERE n.[StorageCenterId] = c.[Id] AND n.[FiscalPeriodId] = p.[Id]); INSERT INTO [StorageCenterPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [RegionId], [RegionTitle], [KeeperName], [Phone], [PostalCode], [Address], [TafsiliCode], [TafsiliTitle], [TafsiliSecondTitle], [TafsiliClassification], [TafsiliParentCode], [TafsiliCurrency], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), e.[TenantId], e.[CompanyId], p.[Id], e.[StorageCenterId], e.[Code], e.[Name], e.[NormalizedName], e.[Status], e.[StatusReason], e.[RegionId], e.[RegionTitle], e.[KeeperName], e.[Phone], e.[PostalCode], e.[Address], e.[TafsiliCode], e.[TafsiliTitle], e.[TafsiliSecondTitle], e.[TafsiliClassification], e.[TafsiliParentCode], e.[TafsiliCurrency], e.[IsRemoved], e.[CreatedAtUtc], e.[CreatedByUserId], e.[UpdatedAtUtc], e.[UpdatedByUserId], e.[Ordering], SYSDATETIME() FROM @Copied AS p0 INNER JOIN [StorageCenterPeriodSettings] AS e ON e.[StorageCenterId] = p0.[StorageCenterId] AND e.[FiscalPeriodId] = p0.[SourcePeriodId] CROSS APPLY (SELECT p0.[FiscalPeriodId] AS [Id]) AS p; INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), d.[TenantId], d.[CompanyId], p0.[FiscalPeriodId], d.[StorageCenterId], d.[DockId], d.[Name], d.[IsActive], d.[IsDefault], d.[IsRemoved], d.[CreatedAtUtc], d.[CreatedByUserId], d.[UpdatedAtUtc], d.[UpdatedByUserId], d.[Ordering], SYSDATETIME() FROM @Copied AS p0 INNER JOIN [StorageCenterDockPeriodSettings] AS d ON d.[StorageCenterId] = p0.[StorageCenterId] AND d.[FiscalPeriodId] = p0.[SourcePeriodId];");

            migrationBuilder.Sql("INSERT INTO [WarehouseCenterPeriodAssignments] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [StorageCenterId], [Ordering], [InsertDateTime]) SELECT NEWID(), s.[TenantId], s.[CompanyId], s.[FiscalPeriodId], s.[WarehouseId], w.[StorageCenterId], s.[Ordering], SYSDATETIME() FROM [WarehousePeriodSettings] AS s INNER JOIN [Warehouses] AS w ON w.[Id] = s.[WarehouseId] AND w.[CompanyId] = s.[CompanyId] INNER JOIN [StorageCenterPeriodSettings] AS c ON c.[FiscalPeriodId] = s.[FiscalPeriodId] AND c.[StorageCenterId] = w.[StorageCenterId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [WarehouseCenterPeriodAssignments] AS x WHERE x.[WarehouseId] = s.[WarehouseId]) AND (SELECT COUNT(*) FROM [WarehousePeriodSettings] AS n WHERE n.[WarehouseId] = s.[WarehouseId]) = 1;");

            migrationBuilder.Sql("INSERT INTO [WarehouseItemPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [ProductId], [Location], [MinQuantity], [MaxQuantity], [Ordering], [InsertDateTime]) SELECT NEWID(), m.[TenantId], m.[CompanyId], s.[FiscalPeriodId], m.[WarehouseId], m.[ProductId], m.[Location], m.[MinQuantity], m.[MaxQuantity], m.[Ordering], SYSDATETIME() FROM [WarehouseItems] AS m INNER JOIN [WarehousePeriodSettings] AS s ON s.[WarehouseId] = m.[WarehouseId] AND s.[CompanyId] = m.[CompanyId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [WarehouseItemPeriodSettings] AS x WHERE x.[WarehouseId] = m.[WarehouseId] AND x.[ProductId] = m.[ProductId]) AND (SELECT COUNT(*) FROM [WarehousePeriodSettings] AS n WHERE n.[WarehouseId] = m.[WarehouseId]) = 1;");

            migrationBuilder.Sql("INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), e.[TenantId], e.[CompanyId], t.[FiscalPeriodId], e.[StorageCenterId], e.[DockId], e.[Name], e.[IsActive], 0, 0, e.[CreatedAtUtc], e.[CreatedByUserId], e.[UpdatedAtUtc], e.[UpdatedByUserId], e.[Ordering], SYSDATETIME() FROM (SELECT DISTINCT a.[FiscalPeriodId], a.[StorageCenterId], l.[DockId], y.[StartDate] FROM [WarehouseCenterPeriodAssignments] AS a INNER JOIN [StorageCenterDockWarehouses] AS l ON l.[WarehouseId] = a.[WarehouseId] AND l.[CompanyId] = a.[CompanyId] INNER JOIN [FiscalPeriods] AS y ON y.[Id] = a.[FiscalPeriodId] AND y.[Status] = 1) AS t CROSS APPLY (SELECT TOP (1) s.* FROM [StorageCenterDockPeriodSettings] AS s INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] WHERE s.[DockId] = t.[DockId] AND s.[StorageCenterId] = t.[StorageCenterId] AND f.[StartDate] < t.[StartDate] ORDER BY f.[StartDate] DESC, f.[Id] DESC) AS e WHERE e.[IsRemoved] = 0 AND NOT EXISTS (SELECT 1 FROM [StorageCenterDockPeriodSettings] AS x WHERE x.[DockId] = t.[DockId] AND x.[FiscalPeriodId] = t.[FiscalPeriodId]);");

            migrationBuilder.Sql("INSERT INTO [StorageCenterDockWarehousePeriodLinks] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [WarehouseId], [StorageCenterId], [DockId], [Ordering], [InsertDateTime]) SELECT NEWID(), a.[TenantId], a.[CompanyId], a.[FiscalPeriodId], a.[WarehouseId], a.[StorageCenterId], l.[DockId], l.[Ordering], SYSDATETIME() FROM [StorageCenterDockWarehouses] AS l INNER JOIN [StorageCenterDocks] AS d ON d.[Id] = l.[DockId] AND d.[CompanyId] = l.[CompanyId] INNER JOIN [WarehouseCenterPeriodAssignments] AS a ON a.[WarehouseId] = l.[WarehouseId] AND a.[StorageCenterId] = d.[CenterId] INNER JOIN [StorageCenterDockPeriodSettings] AS s ON s.[FiscalPeriodId] = a.[FiscalPeriodId] AND s.[DockId] = l.[DockId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = a.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterDockWarehousePeriodLinks] AS x WHERE x.[DockId] = l.[DockId] AND x.[WarehouseId] = l.[WarehouseId]) AND (SELECT COUNT(*) FROM [WarehouseCenterPeriodAssignments] AS n WHERE n.[WarehouseId] = a.[WarehouseId]) = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StorageCenterDockWarehousePeriodLinks");

            migrationBuilder.DropTable(
                name: "WarehouseItemPeriodSettings");

            migrationBuilder.DropTable(
                name: "WarehouseCenterPeriodAssignments");

            migrationBuilder.DropTable(
                name: "WarehousePeriodSettings");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_StorageCenterDockPeriodSettings_FiscalPeriodId_DockId",
                table: "StorageCenterDockPeriodSettings");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockPeriodSettings_FiscalPeriodId_DockId",
                table: "StorageCenterDockPeriodSettings",
                columns: new[] { "FiscalPeriodId", "DockId" },
                unique: true);
        }
    }
}
