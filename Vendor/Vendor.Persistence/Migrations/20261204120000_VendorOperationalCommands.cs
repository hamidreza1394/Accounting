using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorOperationalCommands : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VendorOperationalCommands",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CommandId = table.Column<string>(type: "varchar(36)", unicode: false, maxLength: 36, nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InstallationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LicenseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CustomerReference = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    InstallationCode = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    CompanyReference = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    LicenseSequence = table.Column<int>(type: "int", nullable: true),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Action = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Status = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ReasonNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ReferenceDocument = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Nonce = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    PayloadJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    PayloadSha256 = table.Column<string>(type: "char(64)", unicode: false, fixedLength: true, maxLength: 64, nullable: false),
                    KeyId = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    Algorithm = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    SignatureBase64 = table.Column<string>(type: "varchar(256)", unicode: false, maxLength: 256, nullable: false),
                    EnvelopeJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    IssuedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IssuedByUserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    IssuedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    ExpiresAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LastExportedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    ExportCount = table.Column<int>(type: "int", nullable: false, defaultValue: 0),
                    DeliveredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SupersededAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    SupersededByCommandId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorOperationalCommands", x => x.Id);
                    table.CheckConstraint("CK_VendorOperationalCommands_Action", "[Action] IN (N'lock', N'unlock')");
                    table.CheckConstraint("CK_VendorOperationalCommands_ExportCount", "[ExportCount] >= 0");
                    table.CheckConstraint("CK_VendorOperationalCommands_Sequence", "[Sequence] >= 1");
                    table.CheckConstraint("CK_VendorOperationalCommands_Status", "[Status] IN (N'Issued', N'Delivered', N'Expired', N'Superseded', N'Acknowledged', N'Rejected')");
                    table.ForeignKey(
                        name: "FK_VendorOperationalCommands_VendorCustomers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "VendorCustomers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorOperationalCommands_VendorInstallations_InstallationId",
                        column: x => x.InstallationId,
                        principalTable: "VendorInstallations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorOperationalCommands_VendorLicenses_LicenseId",
                        column: x => x.LicenseId,
                        principalTable: "VendorLicenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "VendorOperationalCommandHistories",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OperationalCommandId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EventType = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    FromStatus = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    ToStatus = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: false),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ActorUserName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    Note = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    CorrelationId = table.Column<string>(type: "varchar(100)", unicode: false, maxLength: 100, nullable: true),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorOperationalCommandHistories", x => x.Id);
                    table.CheckConstraint("CK_VendorOperationalCommandHistories_EventType", "[EventType] IN (N'Issued', N'Exported', N'Delivered', N'Superseded', N'Expired')");
                    table.ForeignKey(
                        name: "FK_VendorOperationalCommandHistories_VendorOperationalCommands_OperationalCommandId",
                        column: x => x.OperationalCommandId,
                        principalTable: "VendorOperationalCommands",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommandHistories_OperationalCommandId_OccurredAtUtc",
                table: "VendorOperationalCommandHistories",
                columns: new[] { "OperationalCommandId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_CommandId",
                table: "VendorOperationalCommands",
                column: "CommandId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_CustomerId",
                table: "VendorOperationalCommands",
                column: "CustomerId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_ExpiresAtUtc",
                table: "VendorOperationalCommands",
                column: "ExpiresAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_InstallationId_Nonce",
                table: "VendorOperationalCommands",
                columns: new[] { "InstallationId", "Nonce" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_InstallationId_Sequence",
                table: "VendorOperationalCommands",
                columns: new[] { "InstallationId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_LicenseId",
                table: "VendorOperationalCommands",
                column: "LicenseId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommands_Status_IssuedAtUtc",
                table: "VendorOperationalCommands",
                columns: new[] { "Status", "IssuedAtUtc" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorOperationalCommandHistories");

            migrationBuilder.DropTable(
                name: "VendorOperationalCommands");
        }
    }
}
