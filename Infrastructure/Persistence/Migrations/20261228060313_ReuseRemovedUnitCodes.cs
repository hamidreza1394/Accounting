using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class ReuseRemovedUnitCodes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UnitOfMeasureVersions_CompanyId_FiscalPeriodId_Code",
                table: "UnitOfMeasureVersions");

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_CompanyId_FiscalPeriodId_Code",
                table: "UnitOfMeasureVersions",
                columns: new[] { "CompanyId", "FiscalPeriodId", "Code" },
                unique: true,
                filter: "[IsRemoved] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_UnitOfMeasureVersions_CompanyId_FiscalPeriodId_Code",
                table: "UnitOfMeasureVersions");

            migrationBuilder.CreateIndex(
                name: "IX_UnitOfMeasureVersions_CompanyId_FiscalPeriodId_Code",
                table: "UnitOfMeasureVersions",
                columns: new[] { "CompanyId", "FiscalPeriodId", "Code" },
                unique: true);
        }
    }
}
