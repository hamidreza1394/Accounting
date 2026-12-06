using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorLicensePlanLimitsAndAccountingSubsystem : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "InternalNotes",
                table: "VendorLicenses",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxUsers",
                table: "VendorLicenses",
                type: "int",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenses_MaxUsers",
                table: "VendorLicenses",
                sql: "[MaxUsers] IS NULL OR [MaxUsers] >= 1");

            // Subsystem backfill (owner decision, 2026-12-06): the legacy 'finance' code becomes
            // 'accounting' in stored license metadata. The quoted-token match cannot touch any other
            // value, and signed envelopes are never rewritten — only this JSON metadata column.
            migrationBuilder.Sql(
                """
                UPDATE dbo.VendorLicenses
                SET SubsystemsJson = REPLACE(SubsystemsJson, N'"finance"', N'"accounting"')
                WHERE SubsystemsJson LIKE N'%"finance"%';
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Mirror of the backfill for a controlled downgrade.
            migrationBuilder.Sql(
                """
                UPDATE dbo.VendorLicenses
                SET SubsystemsJson = REPLACE(SubsystemsJson, N'"accounting"', N'"finance"')
                WHERE SubsystemsJson LIKE N'%"accounting"%';
                """);

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenses_MaxUsers",
                table: "VendorLicenses");

            migrationBuilder.DropColumn(
                name: "InternalNotes",
                table: "VendorLicenses");

            migrationBuilder.DropColumn(
                name: "MaxUsers",
                table: "VendorLicenses");
        }
    }
}
