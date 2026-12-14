using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProformaValidityChangeSequence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "Sequence",
                schema: "trade",
                table: "ProformaValidityChanges",
                type: "int",
                nullable: false,
                defaultValue: 0);

            // Stored history gets the order it was read with until now (time, then identifier). EXEC keeps the batch of
            // an idempotent script compilable although the column is added just above.
            migrationBuilder.Sql(
                """
                EXEC(N'
                    WITH ordered AS (
                        SELECT [Sequence], ROW_NUMBER() OVER (
                            PARTITION BY [TenantId], [CompanyId], [ProformaId]
                            ORDER BY [ChangedAtUtc], [Id]) AS [Number]
                        FROM [trade].[ProformaValidityChanges])
                    UPDATE ordered SET [Sequence] = [Number];');
                """);

            migrationBuilder.CreateIndex(
                name: "UX_ProformaValidityChanges_Tenant_Company_Proforma_Sequence",
                schema: "trade",
                table: "ProformaValidityChanges",
                columns: new[] { "TenantId", "CompanyId", "ProformaId", "Sequence" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "UX_ProformaValidityChanges_Tenant_Company_Proforma_Sequence",
                schema: "trade",
                table: "ProformaValidityChanges");

            migrationBuilder.DropColumn(
                name: "Sequence",
                schema: "trade",
                table: "ProformaValidityChanges");
        }
    }
}
