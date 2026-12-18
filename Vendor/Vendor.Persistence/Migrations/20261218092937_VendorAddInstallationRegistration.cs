using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorAddInstallationRegistration : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Kind",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.CreateTable(
                name: "VendorInstallationRegistrationConsumedRequests",
                columns: table => new
                {
                    RequestId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Nonce = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    RequestJsonSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    InstallationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Decision = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    ResponseJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SignatureBase64 = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    ResponseKeyId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    ConsumedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorInstallationRegistrationConsumedRequests", x => x.RequestId);
                });

            migrationBuilder.CreateTable(
                name: "VendorInstallationRegistrations",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    InstallationId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    BaselineVersion = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Decision = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    ErrorCode = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    VendorInstallationReference = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: true),
                    KeyId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    KeyVersion = table.Column<int>(type: "int", nullable: false),
                    PublicKeyFingerprintSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    AssuranceLevel = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    ProviderName = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    MachineKind = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    CloudProvider = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    HardwareProfileJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    HardwareProfileSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    SoftwareProfileJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ProductCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ProductVersion = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RequestId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    RegisteredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorInstallationRegistrations", x => x.Id);
                    table.CheckConstraint("CK_VendorInstallationRegistrations_Status", "[Status] IN (N'Current', N'Superseded', N'PendingReview', N'Rejected') AND [Decision] IN (N'Accepted', N'PendingReview', N'Rejected') AND [AssuranceLevel] IN (N'HardwareTpm', N'SoftwareProtected') AND [MachineKind] IN (N'Dedicated', N'Cloud') AND [BaselineVersion] >= 1");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_KindV3",
                table: "VendorLicenseAmendmentRequests",
                sql: "[Kind] IN (N'maxCompanies', N'supportUpdates', N'v3Entitlements')");

            migrationBuilder.CreateIndex(
                name: "IX_VendorInstallationRegistrationConsumedRequests_InstallationId",
                table: "VendorInstallationRegistrationConsumedRequests",
                column: "InstallationId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorInstallationRegistrationConsumedRequests_Nonce",
                table: "VendorInstallationRegistrationConsumedRequests",
                column: "Nonce",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorInstallationRegistrations_CustomerReference",
                table: "VendorInstallationRegistrations",
                column: "CustomerReference");

            migrationBuilder.CreateIndex(
                name: "IX_VendorInstallationRegistrations_HardwareProfileSha256",
                table: "VendorInstallationRegistrations",
                column: "HardwareProfileSha256");

            migrationBuilder.CreateIndex(
                name: "IX_VendorInstallationRegistrations_InstallationId",
                table: "VendorInstallationRegistrations",
                column: "InstallationId",
                unique: true,
                filter: "[Status] = 'Current'");

            migrationBuilder.CreateIndex(
                name: "IX_VendorInstallationRegistrations_RequestId",
                table: "VendorInstallationRegistrations",
                column: "RequestId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorInstallationRegistrationConsumedRequests");

            migrationBuilder.DropTable(
                name: "VendorInstallationRegistrations");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_KindV3",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Kind",
                table: "VendorLicenseAmendmentRequests",
                sql: "[Kind] IN (N'maxCompanies', N'supportUpdates', N'v3Entitlements')");
        }
    }
}
