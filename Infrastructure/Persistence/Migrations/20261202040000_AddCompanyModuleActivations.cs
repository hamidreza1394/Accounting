using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCompanyModuleActivations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CompanyModuleActivations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubsystemCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    Source = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ChangeReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanyModuleActivations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompanyModuleActivations_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_CompanyModuleActivations_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyModuleActivations_CompanyId_IsEnabled",
                table: "CompanyModuleActivations",
                columns: new[] { "CompanyId", "IsEnabled" });

            migrationBuilder.CreateIndex(
                name: "IX_CompanyModuleActivations_CompanyId_SubsystemCode",
                table: "CompanyModuleActivations",
                columns: new[] { "CompanyId", "SubsystemCode" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CompanyModuleActivations_TenantId",
                table: "CompanyModuleActivations",
                column: "TenantId");

            migrationBuilder.Sql("ALTER TABLE [CompanyModuleActivations] ADD CONSTRAINT [CK_CompanyModuleActivations_SubsystemCode] CHECK ([SubsystemCode] COLLATE Latin1_General_BIN2 IN ('finance', 'sales', 'inventory', 'treasury', 'TRADE_IMPORT') AND DATALENGTH([SubsystemCode]) = DATALENGTH(RTRIM([SubsystemCode])));");
            migrationBuilder.Sql("ALTER TABLE [CompanyModuleActivations] ADD CONSTRAINT [CK_CompanyModuleActivations_Source] CHECK ([Source] COLLATE Latin1_General_BIN2 IN ('Provisioning', 'Administration') AND DATALENGTH([Source]) = DATALENGTH(RTRIM([Source])));");
            migrationBuilder.Sql("ALTER TABLE [CompanyModuleActivations] ADD CONSTRAINT [CK_CompanyModuleActivations_Timestamps] CHECK ([UpdatedAtUtc] >= [CreatedAtUtc]);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CompanyModuleActivations");
        }
    }
}
