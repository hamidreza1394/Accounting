using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProformaValidityChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProformaValidityChanges",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProformaId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PreviousValidUntil = table.Column<DateOnly>(type: "date", nullable: false),
                    NewValidUntil = table.Column<DateOnly>(type: "date", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChangedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProformaValidityChanges", x => x.Id);
                    table.CheckConstraint("CK_ProformaValidityChanges_DateChanged", "[PreviousValidUntil] <> [NewValidUntil]");
                    table.ForeignKey(
                        name: "FK_ProformaValidityChanges_ProformaRevisions_TenantId_CompanyId_ProformaId_RevisionId",
                        columns: x => new { x.TenantId, x.CompanyId, x.ProformaId, x.RevisionId },
                        principalSchema: "trade",
                        principalTable: "ProformaRevisions",
                        principalColumns: new[] { "TenantId", "CompanyId", "ProformaId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProformaValidityChanges_TenantId_CompanyId_ProformaId_RevisionId",
                schema: "trade",
                table: "ProformaValidityChanges",
                columns: new[] { "TenantId", "CompanyId", "ProformaId", "RevisionId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProformaValidityChanges",
                schema: "trade");
        }
    }
}
