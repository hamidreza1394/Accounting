using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorLockInstallationConfirmation : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // D-171: persisted LockInstallationConfirmed state on the customer row. Three purely
            // additive, nullable columns: nothing existing is altered, no row is rewritten and no
            // licensing or security record changes. While the columns are NULL the customer may
            // still be removed from the active list; once the confirmation is recorded the
            // archive operation refuses. Historical records keep their rows either way.
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LockInstallationConfirmedAtUtc",
                table: "VendorCustomers",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LockInstallationConfirmedInstallationId",
                table: "VendorCustomers",
                type: "varchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "LockInstallationConfirmedRegistrationId",
                table: "VendorCustomers",
                type: "uniqueidentifier",
                nullable: true);
        }

        /// <inheritdoc />
        /// <remarks>
        /// Rolling schema back is only data-safe while no confirmation exists: these columns are the
        /// only durable record of "this lock was installed". A code-only rollback is NOT a safe
        /// substitute either, because the previous build still physically deletes customers; see the
        /// rollback section of D-171 in docs/DECISIONS.md before running this.
        /// </remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LockInstallationConfirmedRegistrationId",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "LockInstallationConfirmedInstallationId",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "LockInstallationConfirmedAtUtc",
                table: "VendorCustomers");
        }
    }
}
