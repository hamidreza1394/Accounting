using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddStoredFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "StoredFileId",
                table: "WarehouseAttachments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StoredFileId",
                table: "UnitOfMeasureAttachments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StoredFileId",
                table: "StorageCenterAttachments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "StoredFileId",
                table: "CompanyEmployeePhotos",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "StoredFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RelativePath = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    OriginalName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Size = table.Column<int>(type: "int", nullable: false),
                    Sha256 = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PurgeAfterUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_StoredFiles", x => x.Id);
                    table.UniqueConstraint("AK_StoredFiles_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_StoredFiles_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WarehouseAttachments_TenantId_CompanyId_StoredFileId",
                table: "WarehouseAttachments",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" });

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureAttachments_TenantId_CompanyId_StoredFileId",
                table: "UnitOfMeasureAttachments",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" });

            migrationBuilder.CreateIndex(
                name: "IX_StorageCenterAttachments_TenantId_CompanyId_StoredFileId",
                table: "StorageCenterAttachments",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyEmployeePhotos_TenantId_CompanyId_StoredFileId",
                table: "CompanyEmployeePhotos",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" });

            migrationBuilder.CreateIndex(
                name: "IX_StoredFiles_PurgeAfterUtc",
                table: "StoredFiles",
                column: "PurgeAfterUtc");

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyEmployeePhotos_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "CompanyEmployeePhotos",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" },
                principalTable: "StoredFiles",
                principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_StorageCenterAttachments_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "StorageCenterAttachments",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" },
                principalTable: "StoredFiles",
                principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_UnitOfMeasureAttachments_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "UnitOfMeasureAttachments",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" },
                principalTable: "StoredFiles",
                principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_WarehouseAttachments_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "WarehouseAttachments",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" },
                principalTable: "StoredFiles",
                principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_CompanyEmployeePhotos_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "CompanyEmployeePhotos");

            migrationBuilder.DropForeignKey(
                name: "FK_StorageCenterAttachments_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "StorageCenterAttachments");

            migrationBuilder.DropForeignKey(
                name: "FK_UnitOfMeasureAttachments_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "UnitOfMeasureAttachments");

            migrationBuilder.DropForeignKey(
                name: "FK_WarehouseAttachments_StoredFiles_TenantId_CompanyId_StoredFileId",
                table: "WarehouseAttachments");

            migrationBuilder.DropTable(
                name: "StoredFiles");

            migrationBuilder.DropIndex(
                name: "IX_WarehouseAttachments_TenantId_CompanyId_StoredFileId",
                table: "WarehouseAttachments");

            migrationBuilder.DropIndex(
                name: "IX_UnitOfMeasureAttachments_TenantId_CompanyId_StoredFileId",
                table: "UnitOfMeasureAttachments");

            migrationBuilder.DropIndex(
                name: "IX_StorageCenterAttachments_TenantId_CompanyId_StoredFileId",
                table: "StorageCenterAttachments");

            migrationBuilder.DropIndex(
                name: "IX_CompanyEmployeePhotos_TenantId_CompanyId_StoredFileId",
                table: "CompanyEmployeePhotos");

            migrationBuilder.DropColumn(
                name: "StoredFileId",
                table: "WarehouseAttachments");

            migrationBuilder.DropColumn(
                name: "StoredFileId",
                table: "UnitOfMeasureAttachments");

            migrationBuilder.DropColumn(
                name: "StoredFileId",
                table: "StorageCenterAttachments");

            migrationBuilder.DropColumn(
                name: "StoredFileId",
                table: "CompanyEmployeePhotos");
        }
    }
}
