using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorOfflineRevocationLedger : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Singleton ledger of the global offline-revocation sequence (one row per database).
            // It records what was already issued by ANY path — approval-backed revocations and the
            // activation-bundle assembler — so a sequence can never be reused and the next issuance
            // always continues above the last committed one. The immutable
            // VendorSignedRevocationSnapshots table is untouched; this table only adds the counter
            // and the idempotent-reassembly pointer for bundle snapshots. Creating the table is
            // purely additive: no existing row, index or constraint changes, and licensing state is
            // never reset. The row is seeded with counter 0 ("nothing issued through the ledger"),
            // and every allocation still takes the maximum of the stored snapshots and the ledger,
            // so databases upgraded from the previous schema (which may already hold snapshots)
            // can never hand out a colliding sequence.
            migrationBuilder.CreateTable(
                name: "VendorOfflineRevocationLedgers",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastIssuedSequence = table.Column<long>(type: "bigint", nullable: false),
                    LastEnvelopeJson = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    LastEnvelopePayloadSha256 = table.Column<string>(type: "char(64)", unicode: false, maxLength: 64, fixedLength: true, nullable: true),
                    LastEnvelopeKeyId = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    LastEnvelopeAlgorithm = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    LastEnvelopeIssuedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false,
                        defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false,
                        defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorOfflineRevocationLedgers", item => item.Id);
                    table.CheckConstraint("CK_VendorOfflineRevocationLedgers_LastIssuedSequence", "[LastIssuedSequence] >= 0");
                });

            migrationBuilder.InsertData(
                table: "VendorOfflineRevocationLedgers",
                columns: new[] { "Id", "LastIssuedSequence", "LastEnvelopeJson", "LastEnvelopePayloadSha256", "LastEnvelopeKeyId", "LastEnvelopeAlgorithm", "LastEnvelopeIssuedAtUtc" },
                values: new object[]
                {
                    new Guid("4E5A1B7C-9D42-4E8F-B3A1-2C6D8F0E5A71"),
                    0L,
                    null,
                    null,
                    null,
                    null,
                    null
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorOfflineRevocationLedgers");
        }
    }
}
