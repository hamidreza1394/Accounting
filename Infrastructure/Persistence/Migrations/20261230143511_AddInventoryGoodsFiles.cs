using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddInventoryGoodsFiles : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "InventoryGoodsFiles",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    GoodsKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CombinationKey = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false),
                    IsImage = table.Column<bool>(type: "bit", nullable: false),
                    IsPrimary = table.Column<bool>(type: "bit", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Size = table.Column<int>(type: "int", nullable: false),
                    StoredFileId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InventoryGoodsFiles", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsFiles_StoredFiles_TenantId_CompanyId_StoredFileId",
                        columns: x => new { x.TenantId, x.CompanyId, x.StoredFileId },
                        principalTable: "StoredFiles",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_InventoryGoodsFiles_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsFiles_CompanyId_GoodsKey",
                table: "InventoryGoodsFiles",
                columns: new[] { "CompanyId", "GoodsKey" });

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsFiles_TenantId",
                table: "InventoryGoodsFiles",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_InventoryGoodsFiles_TenantId_CompanyId_StoredFileId",
                table: "InventoryGoodsFiles",
                columns: new[] { "TenantId", "CompanyId", "StoredFileId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InventoryGoodsFiles");
        }
    }
}
