using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddUnitsOfMeasure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "UnitsOfMeasure",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitsOfMeasure", x => x.Id);
                    table.UniqueConstraint("AK_UnitsOfMeasure_Id_CompanyId_TenantId", x => new { x.Id, x.CompanyId, x.TenantId });
                    table.ForeignKey(
                        name: "FK_UnitsOfMeasure_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitsOfMeasure_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UnitOfMeasureVersions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FiscalPeriodId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitOfMeasureId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    NormalizedName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ShortName = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Dimension = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_UnitOfMeasureVersions", x => x.Id);
                    table.UniqueConstraint("AK_UnitOfMeasureVersions_Id_CompanyId_TenantId", x => new { x.Id, x.CompanyId, x.TenantId });
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureVersions_FiscalPeriods_FiscalPeriodId_CompanyId",
                        columns: x => new { x.FiscalPeriodId, x.CompanyId },
                        principalTable: "FiscalPeriods",
                        principalColumns: new[] { "Id", "CompanyId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureVersions_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureVersions_UnitsOfMeasure_UnitOfMeasureId_CompanyId_TenantId",
                        columns: x => new { x.UnitOfMeasureId, x.CompanyId, x.TenantId },
                        principalTable: "UnitsOfMeasure",
                        principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "UnitOfMeasureAttachments",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitOfMeasureVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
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
                    table.PrimaryKey("PK_UnitOfMeasureAttachments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureAttachments_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureAttachments_UnitOfMeasureVersions_UnitOfMeasureVersionId_CompanyId_TenantId",
                        columns: x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId },
                        principalTable: "UnitOfMeasureVersions",
                        principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UnitOfMeasureMessages",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitOfMeasureVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Text = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitOfMeasureMessages", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureMessages_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureMessages_UnitOfMeasureVersions_UnitOfMeasureVersionId_CompanyId_TenantId",
                        columns: x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId },
                        principalTable: "UnitOfMeasureVersions",
                        principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UnitOfMeasureNotes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitOfMeasureVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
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
                    table.PrimaryKey("PK_UnitOfMeasureNotes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureNotes_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureNotes_UnitOfMeasureVersions_UnitOfMeasureVersionId_CompanyId_TenantId",
                        columns: x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId },
                        principalTable: "UnitOfMeasureVersions",
                        principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "UnitOfMeasureUploads",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UnitOfMeasureVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UnitOfMeasureUploads", x => x.Id);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureUploads_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_UnitOfMeasureUploads_UnitOfMeasureVersions_UnitOfMeasureVersionId_CompanyId_TenantId",
                        columns: x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId },
                        principalTable: "UnitOfMeasureVersions",
                        principalColumns: new[] { "Id", "CompanyId", "TenantId" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureAttachments_TenantId",
                table: "UnitOfMeasureAttachments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureAttachments_UnitOfMeasureVersionId_CompanyId_TenantId",
                table: "UnitOfMeasureAttachments",
                columns: new[] { "UnitOfMeasureVersionId", "CompanyId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureMessages_TenantId",
                table: "UnitOfMeasureMessages",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureMessages_UnitOfMeasureVersionId_CompanyId_TenantId",
                table: "UnitOfMeasureMessages",
                columns: new[] { "UnitOfMeasureVersionId", "CompanyId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureNotes_TenantId",
                table: "UnitOfMeasureNotes",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureNotes_UnitOfMeasureVersionId_CompanyId_TenantId",
                table: "UnitOfMeasureNotes",
                columns: new[] { "UnitOfMeasureVersionId", "CompanyId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureUploads_TenantId",
                table: "UnitOfMeasureUploads",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureUploads_UnitOfMeasureVersionId_CompanyId_TenantId",
                table: "UnitOfMeasureUploads",
                columns: new[] { "UnitOfMeasureVersionId", "CompanyId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_CompanyId_FiscalPeriodId_Code",
                table: "UnitOfMeasureVersions",
                columns: new[] { "CompanyId", "FiscalPeriodId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_CompanyId_FiscalPeriodId_NormalizedName",
                table: "UnitOfMeasureVersions",
                columns: new[] { "CompanyId", "FiscalPeriodId", "NormalizedName" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_CompanyId_FiscalPeriodId_UnitOfMeasureId",
                table: "UnitOfMeasureVersions",
                columns: new[] { "CompanyId", "FiscalPeriodId", "UnitOfMeasureId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_FiscalPeriodId_CompanyId",
                table: "UnitOfMeasureVersions",
                columns: new[] { "FiscalPeriodId", "CompanyId" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_TenantId",
                table: "UnitOfMeasureVersions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_UnitOfMeasureId_CompanyId_TenantId",
                table: "UnitOfMeasureVersions",
                columns: new[] { "UnitOfMeasureId", "CompanyId", "TenantId" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitsOfMeasure_CompanyId",
                table: "UnitsOfMeasure",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_UnitsOfMeasure_TenantId",
                table: "UnitsOfMeasure",
                column: "TenantId");


            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.view') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000001', 'inventory.units.view', N'مشاهده واحدهای سنجش', N'اجازه مشاهده فهرست، جزئیات، سوابق و خروجی Excel واحدهای سنجش.', 30014, SYSDATETIME());");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.create') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000002', 'inventory.units.create', N'تعریف واحد سنجش', N'اجازه تعریف واحد سنجش و دریافت آن از Excel.', 30015, SYSDATETIME());");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.edit') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000003', 'inventory.units.edit', N'ویرایش واحد سنجش', N'اجازه ویرایش واحد سنجش و پیوست‌ها.', 30016, SYSDATETIME());");

            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.deactivate') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000004', 'inventory.units.deactivate', N'تغییر وضعیت واحد سنجش', N'اجازه فعال، معلق یا غیرفعال کردن واحد سنجش.', 30017, SYSDATETIME());");
            migrationBuilder.Sql("IF NOT EXISTS (SELECT 1 FROM [PermissionDefinitions] WHERE [Code] = 'inventory.units.delete') INSERT INTO [PermissionDefinitions] ([Id], [Code], [Name], [Description], [Ordering], [InsertDateTime]) VALUES ('f47a2026-1225-4d00-8000-000000000005', 'inventory.units.delete', N'حذف واحد سنجش', N'اجازه حذف واحد سنجش استفاده‌نشده.', 30018, SYSDATETIME());");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM [PermissionDefinitions] WHERE [Id] IN ('f47a2026-1225-4d00-8000-000000000001', 'f47a2026-1225-4d00-8000-000000000002', 'f47a2026-1225-4d00-8000-000000000003', 'f47a2026-1225-4d00-8000-000000000004', 'f47a2026-1225-4d00-8000-000000000005') AND NOT EXISTS (SELECT 1 FROM [CompanyRolePermissions] WHERE [CompanyRolePermissions].[PermissionId] = [PermissionDefinitions].[Id]);");

            migrationBuilder.DropTable(
                name: "UnitOfMeasureAttachments");

            migrationBuilder.DropTable(
                name: "UnitOfMeasureMessages");

            migrationBuilder.DropTable(
                name: "UnitOfMeasureNotes");

            migrationBuilder.DropTable(
                name: "UnitOfMeasureUploads");

            migrationBuilder.DropTable(
                name: "UnitOfMeasureVersions");

            migrationBuilder.DropTable(
                name: "UnitsOfMeasure");
        }
    }
}
