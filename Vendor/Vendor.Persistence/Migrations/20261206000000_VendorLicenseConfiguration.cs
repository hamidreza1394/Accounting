using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorLicenseConfiguration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "IdempotencyFingerprint",
                table: "VendorLicenses",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "VendorLicenses",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlanCode",
                table: "VendorLicenses",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorLicenses_IdempotencyKey",
                table: "VendorLicenses",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_VendorLicenses_IdempotencyKey",
                table: "VendorLicenses");

            migrationBuilder.DropColumn(
                name: "PlanCode",
                table: "VendorLicenses");

            migrationBuilder.DropColumn(
                name: "IdempotencyKey",
                table: "VendorLicenses");

            migrationBuilder.DropColumn(
                name: "IdempotencyFingerprint",
                table: "VendorLicenses");
        }
    }
}
