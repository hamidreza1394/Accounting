using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddVendorOperationalCommandInbox : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "VendorOperationalCommandInbox",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CommandId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InstallationId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    CustomerReference = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    CompanyReference = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Nonce = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Action = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    ReasonCode = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    ReasonNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ReferenceDocument = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LicenseId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    LicenseSequence = table.Column<int>(type: "int", nullable: true),
                    VendorKeyId = table.Column<string>(type: "varchar(128)", unicode: false, maxLength: 128, nullable: false),
                    IssuedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PayloadSha256 = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: false),
                    State = table.Column<string>(type: "varchar(24)", unicode: false, maxLength: 24, nullable: false),
                    ReceivedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    AppliedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    Ordering = table.Column<int>(type: "int", nullable: false),
                    InsertDateTime = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorOperationalCommandInbox", x => x.Id);
                    table.ForeignKey(
                        name: "FK_VendorOperationalCommandInbox_Companies_CompanyId",
                        column: x => x.CompanyId,
                        principalTable: "Companies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorOperationalCommandInbox_Tenants_TenantId",
                        column: x => x.TenantId,
                        principalTable: "Tenants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // The signed identifiers are compared bit for bit (D-134 item 5, vendor review L-2):
            // each column is re-collated before any index exists on it, so the unique indexes
            // below are built with the binary collation. Type, length and nullability are unchanged.
            migrationBuilder.Sql("ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [InstallationId] nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL;");
            migrationBuilder.Sql("ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [CustomerReference] nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL;");
            migrationBuilder.Sql("ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [CompanyReference] nvarchar(128) COLLATE Latin1_General_BIN2 NULL;");
            migrationBuilder.Sql("ALTER TABLE [VendorOperationalCommandInbox] ALTER COLUMN [Nonce] nvarchar(128) COLLATE Latin1_General_BIN2 NOT NULL;");

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommandInbox_CommandId",
                table: "VendorOperationalCommandInbox",
                column: "CommandId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommandInbox_CompanyId",
                table: "VendorOperationalCommandInbox",
                column: "CompanyId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommandInbox_InstallationId_Nonce",
                table: "VendorOperationalCommandInbox",
                columns: new[] { "InstallationId", "Nonce" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommandInbox_InstallationId_Sequence",
                table: "VendorOperationalCommandInbox",
                columns: new[] { "InstallationId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_VendorOperationalCommandInbox_TenantId_State",
                table: "VendorOperationalCommandInbox",
                columns: new[] { "TenantId", "State" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorOperationalCommandInbox");
        }
    }
}
