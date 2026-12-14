using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <summary>
    /// Additive table for independent TOTP authenticator devices per Vendor administrator.
    /// Legacy ASP.NET Identity AuthenticatorKey values are migrated idempotently by application code
    /// into Data-Protected rows on first access or verification so no plaintext secret appears in SQL.
    /// </summary>
    public partial class VendorTotpAuthenticators : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VendorTotpAuthenticators",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DeviceName = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    ProtectedSecret = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false, defaultValue: true),
                    LastVerifiedTimeStep = table.Column<long>(type: "bigint", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    LastUsedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorTotpAuthenticators", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VendorTotpAuthenticators_VendorAdminUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "VendorAdminUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorTotpAuthenticators_UserId",
                table: "VendorTotpAuthenticators",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorTotpAuthenticators_UserId_DeviceName",
                table: "VendorTotpAuthenticators",
                columns: new[] { "UserId", "DeviceName" },
                unique: true,
                filter: "[IsEnabled] = 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorTotpAuthenticators");
        }
    }
}
