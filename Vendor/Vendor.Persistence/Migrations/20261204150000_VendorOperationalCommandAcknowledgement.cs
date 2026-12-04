using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorOperationalCommandAcknowledgement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorOperationalCommands_Status",
                table: "VendorOperationalCommands");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorOperationalCommandHistories_EventType",
                table: "VendorOperationalCommandHistories");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AcknowledgedAtUtc",
                table: "VendorOperationalCommands",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementDigest",
                table: "VendorOperationalCommands",
                type: "char(64)",
                unicode: false,
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementEnvelopeJson",
                table: "VendorOperationalCommands",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementErrorCode",
                table: "VendorOperationalCommands",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AcknowledgementId",
                table: "VendorOperationalCommands",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementKeyId",
                table: "VendorOperationalCommands",
                type: "varchar(128)",
                unicode: false,
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementResult",
                table: "VendorOperationalCommands",
                type: "varchar(32)",
                unicode: false,
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementTenantId",
                table: "VendorOperationalCommands",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessingCompletedAtUtc",
                table: "VendorOperationalCommands",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "ProcessingMilliseconds",
                table: "VendorOperationalCommands",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProcessingStartedAtUtc",
                table: "VendorOperationalCommands",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_AcknowledgementId",
                table: "VendorOperationalCommands",
                column: "AcknowledgementId",
                unique: true,
                filter: "[AcknowledgementId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorOperationalCommands_Status",
                table: "VendorOperationalCommands",
                sql: "[Status] IN (N'Issued', N'Delivered', N'Expired', N'Superseded', N'Applied', N'Acknowledged', N'Rejected', N'Failed')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorOperationalCommandHistories_EventType",
                table: "VendorOperationalCommandHistories",
                sql: "[EventType] IN (N'Issued', N'Exported', N'Delivered', N'Superseded', N'Expired', N'Applied', N'Acknowledged', N'Rejected', N'Failed', N'AcknowledgementRejected')");
        }

        /// <inheritdoc />
        /// <remarks>
        /// ROLLBACK LIMITATION: Once acknowledgement processing has populated rows with status/event
        /// values ('Applied', 'Failed', 'AcknowledgementRejected') or stored signed receipts in
        /// AcknowledgementEnvelopeJson / AcknowledgementDigest, executing Down() against that
        /// populated database will fail when restoring the narrower CHECK constraints and would drop
        /// signed acknowledgement evidence. Rolling back after production ACK ingestion MUST be done
        /// by archiving/exporting signed acknowledgement evidence and restoring from a pre-migration
        /// database backup rather than running Down() in place.
        /// </remarks>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_VendorOperationalCommands_AcknowledgementId",
                table: "VendorOperationalCommands");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorOperationalCommands_Status",
                table: "VendorOperationalCommands");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorOperationalCommandHistories_EventType",
                table: "VendorOperationalCommandHistories");

            migrationBuilder.DropColumn(
                name: "AcknowledgedAtUtc",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "AcknowledgementDigest",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "AcknowledgementEnvelopeJson",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "AcknowledgementErrorCode",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "AcknowledgementId",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "AcknowledgementKeyId",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "AcknowledgementResult",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "AcknowledgementTenantId",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "ProcessingCompletedAtUtc",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "ProcessingMilliseconds",
                table: "VendorOperationalCommands");

            migrationBuilder.DropColumn(
                name: "ProcessingStartedAtUtc",
                table: "VendorOperationalCommands");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorOperationalCommands_Status",
                table: "VendorOperationalCommands",
                sql: "[Status] IN (N'Issued', N'Delivered', N'Expired', N'Superseded', N'Acknowledged', N'Rejected')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorOperationalCommandHistories_EventType",
                table: "VendorOperationalCommandHistories",
                sql: "[EventType] IN (N'Issued', N'Exported', N'Delivered', N'Superseded', N'Expired')");
        }
    }
}
