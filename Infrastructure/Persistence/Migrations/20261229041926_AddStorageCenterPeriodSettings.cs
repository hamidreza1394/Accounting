using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStorageCenterPeriodSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "StorageCenterPeriodSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StorageCenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    StatusReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    RegionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RegionTitle = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    KeeperName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Phone = table.Column<string>(type: "varchar(14)", unicode: false, maxLength: 14, nullable: false),
                    PostalCode = table.Column<string>(type: "varchar(10)", unicode: false, maxLength: 10, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    TafsiliCode = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TafsiliTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TafsiliSecondTitle = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TafsiliClassification = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    TafsiliParentCode = table.Column<string>(type: "varchar(20)", unicode: false, maxLength: 20, nullable: false),
                    TafsiliCurrency = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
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
                    table.PrimaryKey("PK_StorageCenterPeriodSettings", x => x.Id);
                    table.UniqueConstraint("AK_StorageCenterPeriodSettings_FiscalPeriodId_StorageCenterId", x => new { x.FiscalPeriodId, x.StorageCenterId });
                    table.ForeignKey(
                        name: "FK_StorageCenterPeriodSettings_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterPeriodSettings_InventoryRegions_RegionId_CompanyId",
                        columns: x => new { x.RegionId, x.CompanyId },
                        principalTable: "InventoryRegions",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterPeriodSettings_StorageCenters_StorageCenterId_CompanyId",
                        columns: x => new { x.StorageCenterId, x.CompanyId },
                        principalTable: "StorageCenters",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterPeriodSettings_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenterDockPeriodSettings",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StorageCenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DockId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    IsDefault = table.Column<bool>(type: "bit", nullable: false),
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
                    table.PrimaryKey("PK_StorageCenterDockPeriodSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockPeriodSettings_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockPeriodSettings_StorageCenterDocks_DockId",
                        column: x => x.DockId,
                        principalTable: "StorageCenterDocks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockPeriodSettings_StorageCenterPeriodSettings_FiscalPeriodId_StorageCenterId",
                        columns: x => new { x.FiscalPeriodId, x.StorageCenterId },
                        principalTable: "StorageCenterPeriodSettings",
                        principalColumns: new[] { "FiscalPeriodId", "StorageCenterId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockPeriodSettings_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockPeriodSettings_DockId",
                table: "StorageCenterDockPeriodSettings",
                column: "DockId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockPeriodSettings_FiscalPeriodId_CompanyId",
                table: "StorageCenterDockPeriodSettings",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockPeriodSettings_FiscalPeriodId_DockId",
                table: "StorageCenterDockPeriodSettings",
                columns: new[] { "FiscalPeriodId", "DockId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockPeriodSettings_FiscalPeriodId_StorageCenterId",
                table: "StorageCenterDockPeriodSettings",
                columns: new[] { "FiscalPeriodId", "StorageCenterId" },
                unique: true,
                filter: "[IsDefault] = 1 AND [IsRemoved] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockPeriodSettings_TenantId",
                table: "StorageCenterDockPeriodSettings",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterPeriodSettings_FiscalPeriodId_Code",
                table: "StorageCenterPeriodSettings",
                columns: new[] { "FiscalPeriodId", "Code" },
                unique: true,
                filter: "[IsRemoved] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterPeriodSettings_FiscalPeriodId_CompanyId",
                table: "StorageCenterPeriodSettings",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterPeriodSettings_FiscalPeriodId_NormalizedName",
                table: "StorageCenterPeriodSettings",
                columns: new[] { "FiscalPeriodId", "NormalizedName" },
                unique: true,
                filter: "[IsRemoved] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterPeriodSettings_RegionId_CompanyId",
                table: "StorageCenterPeriodSettings",
                columns: new[] { "RegionId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterPeriodSettings_StorageCenterId_CompanyId",
                table: "StorageCenterPeriodSettings",
                columns: new[] { "StorageCenterId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterPeriodSettings_TenantId",
                table: "StorageCenterPeriodSettings",
                column: "TenantId");

            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_StorageCenterPeriodSettings_Guard] ON [StorageCenterPeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenters] AS c ON c.[Id] = i.[StorageCenterId] WHERE c.[TenantId] <> i.[TenantId] OR c.[CompanyId] <> i.[CompanyId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');");

            migrationBuilder.Sql("EXEC(N'CREATE TRIGGER [TR_StorageCenterDockPeriodSettings_Guard] ON [StorageCenterDockPeriodSettings] AFTER INSERT, UPDATE, DELETE AS BEGIN SET NOCOUNT ON; IF UPDATE([Id]) AND EXISTS (SELECT 1 FROM deleted) THROW 51414, ''A row cannot move to another fiscal period.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN deleted AS d ON d.[Id] = i.[Id] WHERE i.[FiscalPeriodId] <> d.[FiscalPeriodId]) THROW 51414, ''A row cannot move to another fiscal period.'', 1; DECLARE @Periods TABLE ([Id] uniqueidentifier NOT NULL PRIMARY KEY); INSERT INTO @Periods ([Id]) SELECT [FiscalPeriodId] FROM inserted UNION SELECT [FiscalPeriodId] FROM deleted; DECLARE @Id uniqueidentifier, @Resource nvarchar(255), @Result int; SET @Id = (SELECT TOP (1) [Id] FROM @Periods ORDER BY [Id]); WHILE @Id IS NOT NULL BEGIN SET @Resource = N''faranou:fiscal-period:'' + LOWER(CONVERT(nvarchar(36), @Id)); EXEC @Result = sp_getapplock @Resource = @Resource, @LockMode = ''Shared'', @LockOwner = ''Transaction'', @LockTimeout = 0; IF @Result < 0 THROW 51411, ''The fiscal period is busy.'', 1; SET @Id = (SELECT TOP (1) [Id] FROM @Periods WHERE [Id] > @Id ORDER BY [Id]); END; IF EXISTS (SELECT 1 FROM [FiscalPeriods] AS f WITH (READCOMMITTEDLOCK) INNER JOIN @Periods AS p ON p.[Id] = f.[Id] WHERE f.[Status] <> 1) THROW 51410, ''The fiscal period is not open.'', 1; IF EXISTS (SELECT 1 FROM inserted AS i INNER JOIN [StorageCenterDocks] AS d ON d.[Id] = i.[DockId] WHERE d.[TenantId] <> i.[TenantId] OR d.[CompanyId] <> i.[CompanyId] OR d.[CenterId] <> i.[StorageCenterId]) THROW 51415, ''The row does not belong to the owner of its record.'', 1; END');");

            // Current values move into the latest open period of each company; running it again adds nothing.
            migrationBuilder.Sql("INSERT INTO [StorageCenterPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [Code], [Name], [NormalizedName], [Status], [StatusReason], [RegionId], [RegionTitle], [KeeperName], [Phone], [PostalCode], [Address], [TafsiliCode], [TafsiliTitle], [TafsiliSecondTitle], [TafsiliClassification], [TafsiliParentCode], [TafsiliCurrency], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), c.[TenantId], c.[CompanyId], p.[Id], c.[Id], c.[Code], c.[Name], c.[NormalizedName], c.[Status], c.[StatusReason], c.[RegionId], COALESCE(r.[Name], ''), c.[KeeperName], c.[Phone], c.[PostalCode], c.[Address], c.[TafsiliCode], c.[TafsiliTitle], c.[TafsiliSecondTitle], c.[TafsiliClassification], c.[TafsiliParentCode], c.[TafsiliCurrency], 0, c.[CreatedAtUtc], c.[CreatedByUserId], c.[UpdatedAtUtc], c.[UpdatedByUserId], c.[Ordering], SYSDATETIME() FROM [StorageCenters] AS c CROSS APPLY (SELECT TOP (1) f.[Id] FROM [FiscalPeriods] AS f WHERE f.[CompanyId] = c.[CompanyId] AND f.[Status] = 1 ORDER BY f.[StartDate] DESC, f.[EndDate] DESC, f.[Id] DESC) AS p LEFT JOIN [InventoryRegions] AS r ON r.[Id] = c.[RegionId] AND r.[CompanyId] = c.[CompanyId] WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterPeriodSettings] AS s WHERE s.[StorageCenterId] = c.[Id]);");
            migrationBuilder.Sql("INSERT INTO [StorageCenterDockPeriodSettings] ([Id], [TenantId], [CompanyId], [FiscalPeriodId], [StorageCenterId], [DockId], [Name], [IsActive], [IsDefault], [IsRemoved], [CreatedAtUtc], [CreatedByUserId], [UpdatedAtUtc], [UpdatedByUserId], [Ordering], [InsertDateTime]) SELECT NEWID(), d.[TenantId], d.[CompanyId], s.[FiscalPeriodId], d.[CenterId], d.[Id], d.[Name], d.[IsActive], d.[IsDefault], 0, s.[CreatedAtUtc], s.[CreatedByUserId], s.[UpdatedAtUtc], s.[UpdatedByUserId], d.[Ordering], SYSDATETIME() FROM [StorageCenterDocks] AS d INNER JOIN [StorageCenterPeriodSettings] AS s ON s.[StorageCenterId] = d.[CenterId] AND s.[CompanyId] = d.[CompanyId] INNER JOIN [FiscalPeriods] AS f ON f.[Id] = s.[FiscalPeriodId] AND f.[Status] = 1 WHERE NOT EXISTS (SELECT 1 FROM [StorageCenterDockPeriodSettings] AS x WHERE x.[DockId] = d.[Id]) AND (SELECT COUNT(*) FROM [StorageCenterPeriodSettings] AS n WHERE n.[StorageCenterId] = d.[CenterId]) = 1;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "StorageCenterDockPeriodSettings");

            migrationBuilder.DropTable(
                name: "StorageCenterPeriodSettings");
        }
    }
}
