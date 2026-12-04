using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVendorOperationalCommandExecutionAndAck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementEnvelopeJson",
                table: "VendorOperationalCommandInbox",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "AcknowledgementId",
                table: "VendorOperationalCommandInbox",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementResult",
                table: "VendorOperationalCommandInbox",
                type: "varchar(32)",
                unicode: false,
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementSigningKeyId",
                table: "VendorOperationalCommandInbox",
                type: "varchar(128)",
                unicode: false,
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ExecutionErrorCode",
                table: "VendorOperationalCommandInbox",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProcessingCompletedAtUtc",
                table: "VendorOperationalCommandInbox",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProcessingMilliseconds",
                table: "VendorOperationalCommandInbox",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ProcessingStartedAtUtc",
                table: "VendorOperationalCommandInbox",
                type: "datetime2",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ProcessingStartedAtUtc",
                table: "VendorOperationalCommandInbox");

            migrationBuilder.DropColumn(
                name: "ProcessingMilliseconds",
                table: "VendorOperationalCommandInbox");

            migrationBuilder.DropColumn(
                name: "ProcessingCompletedAtUtc",
                table: "VendorOperationalCommandInbox");

            migrationBuilder.DropColumn(
                name: "ExecutionErrorCode",
                table: "VendorOperationalCommandInbox");

            migrationBuilder.DropColumn(
                name: "AcknowledgementSigningKeyId",
                table: "VendorOperationalCommandInbox");

            migrationBuilder.DropColumn(
                name: "AcknowledgementResult",
                table: "VendorOperationalCommandInbox");

            migrationBuilder.DropColumn(
                name: "AcknowledgementId",
                table: "VendorOperationalCommandInbox");

            migrationBuilder.DropColumn(
                name: "AcknowledgementEnvelopeJson",
                table: "VendorOperationalCommandInbox");
        }
    }
}
