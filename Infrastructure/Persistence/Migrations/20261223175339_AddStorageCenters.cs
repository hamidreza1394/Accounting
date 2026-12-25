using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStorageCenters : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryRegions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ParentId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Type = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    SecondName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Abbreviation = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    PhonePrefix = table.Column<string>(type: "nvarchar(10)", maxLength: 10, nullable: false),
                    AssetCode = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryRegions", x => x.Id);
                    table.UniqueConstraint("AK_InventoryRegions_Id_CompanyId", x => new { x.Id, x.CompanyId });
                    table.ForeignKey(
                        name: "FK_InventoryRegions_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryRegions_InventoryRegions_ParentId_CompanyId",
                        columns: x => new { x.ParentId, x.CompanyId },
                        principalTable: "InventoryRegions",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryRegions_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenters",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    StatusReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    RegionId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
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
                    table.PrimaryKey("PK_StorageCenters", x => x.Id);
                    table.UniqueConstraint("AK_StorageCenters_Id_CompanyId", x => new { x.Id, x.CompanyId });
                    table.ForeignKey(
                        name: "FK_StorageCenters_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenters_InventoryRegions_RegionId_CompanyId",
                        columns: x => new { x.RegionId, x.CompanyId },
                        principalTable: "InventoryRegions",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenters_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenterAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Size = table.Column<int>(type: "int", nullable: false),
                    Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageCenterAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageCenterAttachments_StorageCenters_CenterId_CompanyId",
                        columns: x => new { x.CenterId, x.CompanyId },
                        principalTable: "StorageCenters",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StorageCenterAttachments_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenterDocks",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    IsDefault = table.Column<bool>(type: "bit", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageCenterDocks", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageCenterDocks_StorageCenters_CenterId_CompanyId",
                        columns: x => new { x.CenterId, x.CompanyId },
                        principalTable: "StorageCenters",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StorageCenterDocks_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenterMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageCenterMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageCenterMessages_StorageCenters_CenterId_CompanyId",
                        columns: x => new { x.CenterId, x.CompanyId },
                        principalTable: "StorageCenters",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StorageCenterMessages_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenterNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Text = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: false),
                    IsPinned = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageCenterNotes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageCenterNotes_StorageCenters_CenterId_CompanyId",
                        columns: x => new { x.CenterId, x.CompanyId },
                        principalTable: "StorageCenters",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StorageCenterNotes_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Warehouses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(6)", unicode: false, maxLength: 6, nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    StorageCenterId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Warehouses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Warehouses_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Warehouses_StorageCenters_StorageCenterId_CompanyId",
                        columns: x => new { x.StorageCenterId, x.CompanyId },
                        principalTable: "StorageCenters",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Warehouses_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "StorageCenterDockWarehouses",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DockId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WarehouseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StorageCenterDockWarehouses", x => x.Id);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockWarehouses_StorageCenterDocks_DockId",
                        column: x => x.DockId,
                        principalTable: "StorageCenterDocks",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockWarehouses_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_StorageCenterDockWarehouses_Warehouses_WarehouseId",
                        column: x => x.WarehouseId,
                        principalTable: "Warehouses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryRegions_CompanyId_ParentId",
                table: "InventoryRegions",
                columns: new[] { "CompanyId", "ParentId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryRegions_ParentId_CompanyId",
                table: "InventoryRegions",
                columns: new[] { "ParentId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryRegions_TenantId",
                table: "InventoryRegions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterAttachments_CenterId_CompanyId",
                table: "StorageCenterAttachments",
                columns: new[] { "CenterId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterAttachments_TenantId",
                table: "StorageCenterAttachments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDocks_CenterId_CompanyId",
                table: "StorageCenterDocks",
                columns: new[] { "CenterId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDocks_TenantId",
                table: "StorageCenterDocks",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockWarehouses_DockId_WarehouseId",
                table: "StorageCenterDockWarehouses",
                columns: new[] { "DockId", "WarehouseId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockWarehouses_TenantId",
                table: "StorageCenterDockWarehouses",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterDockWarehouses_WarehouseId",
                table: "StorageCenterDockWarehouses",
                column: "WarehouseId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterMessages_CenterId_CompanyId",
                table: "StorageCenterMessages",
                columns: new[] { "CenterId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterMessages_TenantId",
                table: "StorageCenterMessages",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterNotes_CenterId_CompanyId",
                table: "StorageCenterNotes",
                columns: new[] { "CenterId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterNotes_TenantId",
                table: "StorageCenterNotes",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenters_CompanyId_Code",
                table: "StorageCenters",
                columns: new[] { "CompanyId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenters_CompanyId_NormalizedName",
                table: "StorageCenters",
                columns: new[] { "CompanyId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenters_RegionId_CompanyId",
                table: "StorageCenters",
                columns: new[] { "RegionId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenters_TenantId",
                table: "StorageCenters",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_CompanyId_Code",
                table: "Warehouses",
                columns: new[] { "CompanyId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_CompanyId_NormalizedName",
                table: "Warehouses",
                columns: new[] { "CompanyId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_StorageCenterId_CompanyId",
                table: "Warehouses",
                columns: new[] { "StorageCenterId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_Warehouses_TenantId",
                table: "Warehouses",
                column: "TenantId");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000001', 'inventory.storage-centers.view', N'مشاهده مراکز نگهداری کالا', N'اجازه مشاهده فهرست، جزئیات و سوابق مراکز نگهداری، بخش‌ها و انبارها.', 30004, SYSDATETIME());");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000002', 'inventory.storage-centers.create', N'تعریف مرکز نگهداری کالا', N'اجازه تعریف مرکز نگهداری، بخش و انبار.', 30005, SYSDATETIME());");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000003', 'inventory.storage-centers.edit', N'ویرایش مرکز نگهداری کالا', N'اجازه ویرایش مرکز نگهداری، بخش و انبار.', 30006, SYSDATETIME());");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000004', 'inventory.storage-centers.deactivate', N'تغییر وضعیت مرکز نگهداری کالا', N'اجازه فعال، معلق یا غیرفعال کردن مرکز نگهداری.', 30007, SYSDATETIME());");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.storage-centers.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1223-4d00-8000-000000000005', 'inventory.storage-centers.delete', N'حذف مرکز نگهداری کالا', N'اجازه حذف مرکز نگهداری و بخش استفاده‌نشده.', 30008, SYSDATETIME());");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1223-4d00-8000-000000000001', 'f47a2026-1223-4d00-8000-000000000002', 'f47a2026-1223-4d00-8000-000000000003', 'f47a2026-1223-4d00-8000-000000000004', 'f47a2026-1223-4d00-8000-000000000005') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);");

            migrationBuilder.DropTable(
                name: "StorageCenterAttachments");

            migrationBuilder.DropTable(
                name: "StorageCenterDockWarehouses");

            migrationBuilder.DropTable(
                name: "StorageCenterMessages");

            migrationBuilder.DropTable(
                name: "StorageCenterNotes");

            migrationBuilder.DropTable(
                name: "StorageCenterDocks");

            migrationBuilder.DropTable(
                name: "Warehouses");

            migrationBuilder.DropTable(
                name: "StorageCenters");

            migrationBuilder.DropTable(
                name: "InventoryRegions");
        }
    }
}
