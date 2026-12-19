using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddAccountingScopes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "AccountingScopes",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ScopeReference = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false, collation: "Latin1_General_100_BIN2"),
                    SubjectReference = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    InstallationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AccountingScopes", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AccountingScopes_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AccountingScopes_ScopeReference",
                table: "AccountingScopes",
                column: "ScopeReference",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AccountingScopes_TenantId_Kind",
                table: "AccountingScopes",
                columns: new[] { "TenantId", "Kind" });

            migrationBuilder.Sql("ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_Kind] CHECK ([Kind] IN (1, 2));");
            migrationBuilder.Sql("ALTER TABLE [AccountingScopes] ADD CONSTRAINT [CK_AccountingScopes_References] CHECK ([ScopeReference] <> '' AND [SubjectReference] <> '' AND [InstallationId] <> '' AND DATALENGTH([ScopeReference]) = DATALENGTH(RTRIM([ScopeReference])) AND DATALENGTH([SubjectReference]) = DATALENGTH(RTRIM([SubjectReference])) AND DATALENGTH([InstallationId]) = DATALENGTH(RTRIM([InstallationId])));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("IF EXISTS (SELECT 1 FROM [AccountingScopes] WHERE [Kind] = 2) THROW 51000, 'Rollback blocked: export or retain Individual accounting scope bindings before dropping AccountingScopes (D-141).', 1;");

            migrationBuilder.DropTable(
                name: "AccountingScopes");
        }
    }
}
