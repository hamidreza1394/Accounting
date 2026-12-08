using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorV3SubjectEntitlements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VendorLicenseSubjects",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SubjectReference = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    SubjectKind = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    Descriptor = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Status = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorLicenseSubjects", x => x.Id);
                    table.CheckConstraint("CK_VendorLicenseSubjects_SubjectKind", "[SubjectKind] IN (N'individual', N'legal')");
                    table.CheckConstraint("CK_VendorLicenseSubjects_Status", "[Status] IN (N'Active', N'Inactive')");
                    table.ForeignKey(
                        name: "FK_VendorLicenseSubjects_VendorCustomers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "VendorCustomers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorLicenseSubjects_CustomerId",
                table: "VendorLicenseSubjects",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorLicenseSubjects_SubjectReference",
                table: "VendorLicenseSubjects",
                column: "SubjectReference",
                unique: true);

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Kind",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.AddColumn<int>(
                name: "BaseSequence",
                table: "VendorLicenseAmendmentRequests",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BasePayloadSha256",
                table: "VendorLicenseAmendmentRequests",
                type: "char(64)",
                unicode: false,
                maxLength: 64,
                fixedLength: true,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyFingerprint",
                table: "VendorLicenseAmendmentRequests",
                type: "char(64)",
                unicode: false,
                maxLength: 64,
                fixedLength: true,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "IdempotencyKey",
                table: "VendorLicenseAmendmentRequests",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "IssuedEnvelopeId",
                table: "VendorLicenseAmendmentRequests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Reason",
                table: "VendorLicenseAmendmentRequests",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RequestedEntitlementsJson",
                table: "VendorLicenseAmendmentRequests",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorLicenseAmendmentRequests_IdempotencyKey",
                table: "VendorLicenseAmendmentRequests",
                column: "IdempotencyKey",
                unique: true,
                filter: "[IdempotencyKey] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_VendorLicenseAmendmentRequests_IssuedEnvelopeId",
                table: "VendorLicenseAmendmentRequests",
                column: "IssuedEnvelopeId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_KindV3",
                table: "VendorLicenseAmendmentRequests",
                sql: "[Kind] IN (N'maxCompanies', N'supportUpdates', N'v3Entitlements')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_V3Evidence",
                table: "VendorLicenseAmendmentRequests",
                sql: "([Kind] <> N'v3Entitlements') OR " +
                    "([BaseSequence] IS NOT NULL AND [BaseSequence] >= 1 AND [BasePayloadSha256] IS NOT NULL AND " +
                    "[RequestedEntitlementsJson] IS NOT NULL AND [Reason] IS NOT NULL AND LEN(LTRIM([Reason])) > 0)");

            migrationBuilder.AddForeignKey(
                name: "FK_VendorLicenseAmendmentRequests_VendorSignedLicenseEnvelopes_IssuedEnvelopeId",
                table: "VendorLicenseAmendmentRequests",
                column: "IssuedEnvelopeId",
                principalTable: "VendorSignedLicenseEnvelopes",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_VendorLicenseAmendmentRequests_VendorSignedLicenseEnvelopes_IssuedEnvelopeId",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_V3Evidence",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_KindV3",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropIndex(
                name: "IX_VendorLicenseAmendmentRequests_IssuedEnvelopeId",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropIndex(
                name: "IX_VendorLicenseAmendmentRequests_IdempotencyKey",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(name: "RequestedEntitlementsJson", table: "VendorLicenseAmendmentRequests");
            migrationBuilder.DropColumn(name: "Reason", table: "VendorLicenseAmendmentRequests");
            migrationBuilder.DropColumn(name: "IssuedEnvelopeId", table: "VendorLicenseAmendmentRequests");
            migrationBuilder.DropColumn(name: "IdempotencyKey", table: "VendorLicenseAmendmentRequests");
            migrationBuilder.DropColumn(name: "IdempotencyFingerprint", table: "VendorLicenseAmendmentRequests");
            migrationBuilder.DropColumn(name: "BasePayloadSha256", table: "VendorLicenseAmendmentRequests");
            migrationBuilder.DropColumn(name: "BaseSequence", table: "VendorLicenseAmendmentRequests");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Kind",
                table: "VendorLicenseAmendmentRequests",
                sql: "[Kind] IN (N'maxCompanies', N'supportUpdates')");

            migrationBuilder.DropTable(name: "VendorLicenseSubjects");
        }
    }
}
