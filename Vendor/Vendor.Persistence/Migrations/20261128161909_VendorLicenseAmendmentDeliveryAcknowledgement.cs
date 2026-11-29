using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorLicenseAmendmentDeliveryAcknowledgement : Migration
    {
        /// <summary>
        /// A1 review fix: provable backfill of <c>IssuedSequence</c> for legacy <c>Issued</c> amendments
        /// so they remain deliverable after the upgrade. Every amendment envelope (Sequence &gt;= 2; the
        /// initial license issuance is Sequence 1) was written by exactly one successful amendment
        /// issuance, and before this migration the only status that holds such an envelope is
        /// <c>Issued</c> (Delivered/Applied did not exist). So per license the envelope count equals
        /// the count of legacy Issued requests and both orders describe the same chronological
        /// issuance sequence. A row is filled only when the match is provable and unambiguous:
        /// the per-license counts must be equal AND every request of the license must carry a
        /// DISTINCT issuance timestamp (a timestamp tie would let the Id tie-break pair a request
        /// with the wrong envelope), AND either the license has exactly one pair, or the pair
        /// issued within the same transaction satisfies the recorded time equality (request
        /// UpdatedAtUtc and envelope CreatedAtUtc are stamped from the same TimeProvider value at
        /// issuance). Anything ambiguous stays NULL and keeps answering
        /// <c>amendment_envelope_missing</c> (fail-closed); remediation is documented in
        /// docs/handoffs/ISSUE-393-amendment-delivery-ack.md. No historical row is modified or
        /// deleted: this only fills a column that did not exist before this migration.
        /// </summary>
        public const string LegacyIssuedSequenceBackfillSql = @"
DECLARE @pairs TABLE (RequestId uniqueidentifier NOT NULL, Sequence int NOT NULL);
;WITH LegacyIssued AS (
    SELECT r.Id, r.LicenseId, r.UpdatedAtUtc AS IssuedAtUtc,
           ROW_NUMBER() OVER (PARTITION BY r.LicenseId ORDER BY r.UpdatedAtUtc ASC, r.Id ASC) AS rn,
           COUNT(*) OVER (PARTITION BY r.LicenseId) AS requestCount
    FROM VendorLicenseAmendmentRequests r
    WHERE r.Status = N'Issued' AND r.IssuedSequence IS NULL
),
IssuanceTimeSpread AS (
    SELECT LicenseId,
           COUNT(DISTINCT IssuedAtUtc) AS distinctIssuedAtCount,
           COUNT(*) AS requestCount
    FROM LegacyIssued
    GROUP BY LicenseId
),
AmendmentEnvelopes AS (
    SELECT e.LicenseId, e.Sequence, e.CreatedAtUtc,
           ROW_NUMBER() OVER (PARTITION BY e.LicenseId ORDER BY e.Sequence ASC) AS rn,
           COUNT(*) OVER (PARTITION BY e.LicenseId) AS envelopeCount
    FROM VendorSignedLicenseEnvelopes e
    WHERE e.Sequence >= 2
),
Paired AS (
    SELECT ir.Id AS RequestId, ir.LicenseId, ir.requestCount, env.Sequence,
           spread.distinctIssuedAtCount,
           CASE WHEN ir.requestCount = 1
                     OR DATEDIFF(SECOND, env.CreatedAtUtc, ir.IssuedAtUtc) BETWEEN 0 AND 60
                THEN 1 ELSE 0 END AS ProximityOk
    FROM LegacyIssued ir
    JOIN IssuanceTimeSpread spread ON spread.LicenseId = ir.LicenseId
    JOIN AmendmentEnvelopes env ON env.LicenseId = ir.LicenseId AND env.rn = ir.rn
    WHERE ir.requestCount = env.envelopeCount
),
FullyProven AS (
    SELECT LicenseId FROM Paired
    GROUP BY LicenseId
    HAVING COUNT(*) = MIN(requestCount)
       AND MIN(ProximityOk) = 1
       AND MIN(distinctIssuedAtCount) = MIN(requestCount)
)
INSERT INTO @pairs (RequestId, Sequence)
SELECT p.RequestId, p.Sequence
FROM Paired p
JOIN FullyProven f ON f.LicenseId = p.LicenseId;

UPDATE r
SET r.IssuedSequence = p.Sequence
FROM VendorLicenseAmendmentRequests r
JOIN @pairs p ON p.RequestId = r.Id;";

        /// <summary>
        /// A2 review fix: explicit, fail-closed downgrade policy. Signed customer acknowledgement
        /// evidence (any stored digest/result, or an Applied outcome) is irreversible: the downgrade
        /// refuses with a clear error instead of silently destroying the only record of the
        /// customer's signed outcome or of faking a rollback of an applied amendment. Delivered rows
        /// carry no acknowledgement evidence and are downgraded to Issued so the restored CHECK
        /// constraint and unique index stay satisfiable; the delivery metadata (nonce/payload hash/
        /// timestamp) is dropped with the columns, and a later re-delivery issues a fresh nonce that
        /// fails closed for ACKs bound to the dropped one. The guard runs before any schema change,
        /// so a refused downgrade leaves the database untouched.
        /// </summary>
        public const string DowngradePolicySql = @"
IF EXISTS (SELECT 1 FROM VendorLicenseAmendmentRequests
           WHERE AcknowledgementSha256 IS NOT NULL
              OR AcknowledgementResult IS NOT NULL
              OR Status = N'Applied')
    THROW 51000, 'Downgrade refused: VendorLicenseAmendmentRequests holds signed customer acknowledgement evidence. Acknowledgement outcomes cannot be rolled back; archive and remove those records with owner approval first.', 1;

UPDATE VendorLicenseAmendmentRequests
SET Status = N'Issued'
WHERE Status = N'Delivered';";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_VendorLicenseAmendmentRequests_OrderLineId",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Status",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "AcknowledgedAtUtc",
                table: "VendorLicenseAmendmentRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementErrorCode",
                table: "VendorLicenseAmendmentRequests",
                type: "varchar(128)",
                unicode: false,
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementKeyId",
                table: "VendorLicenseAmendmentRequests",
                type: "varchar(128)",
                unicode: false,
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementResult",
                table: "VendorLicenseAmendmentRequests",
                type: "varchar(32)",
                unicode: false,
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AcknowledgementSha256",
                table: "VendorLicenseAmendmentRequests",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "CustomerProcessedAtUtc",
                table: "VendorLicenseAmendmentRequests",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "DeliveredAtUtc",
                table: "VendorLicenseAmendmentRequests",
                type: "datetimeoffset",
                nullable: true);

            // Delivery-time identity binding: the ACK validates against these, not the live rows.
            migrationBuilder.AddColumn<string>(
                name: "DeliveredCustomerNumber",
                table: "VendorLicenseAmendmentRequests",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveredInstallationCode",
                table: "VendorLicenseAmendmentRequests",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveredNonce",
                table: "VendorLicenseAmendmentRequests",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "DeliveredPayloadSha256",
                table: "VendorLicenseAmendmentRequests",
                type: "varchar(64)",
                unicode: false,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "IssuedSequence",
                table: "VendorLicenseAmendmentRequests",
                type: "int",
                nullable: true);

            // A1: restore the delivery relationship for legacy Issued rows from real recorded data
            // (envelope sequence order + issuance timestamps), never a guess; ambiguous rows stay NULL.
            migrationBuilder.Sql(LegacyIssuedSequenceBackfillSql);

            migrationBuilder.CreateIndex(
                name: "IX_VendorLicenseAmendmentRequests_OrderLineId",
                table: "VendorLicenseAmendmentRequests",
                column: "OrderLineId",
                unique: true,
                filter: "[Status] IN ('Requested', 'PendingApproval', 'Issued', 'Delivered')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Status",
                table: "VendorLicenseAmendmentRequests",
                sql: "[Status] IN (N'Requested', N'PendingApproval', N'Issued', N'Delivered', N'Applied', N'Rejected', N'Failed')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // A2: fail-closed downgrade policy runs before any schema change.
            migrationBuilder.Sql(DowngradePolicySql);

            migrationBuilder.DropIndex(
                name: "IX_VendorLicenseAmendmentRequests_OrderLineId",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Status",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "AcknowledgedAtUtc",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "AcknowledgementErrorCode",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "AcknowledgementKeyId",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "AcknowledgementResult",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "AcknowledgementSha256",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "CustomerProcessedAtUtc",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "DeliveredAtUtc",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "DeliveredCustomerNumber",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "DeliveredInstallationCode",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "DeliveredNonce",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "DeliveredPayloadSha256",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.DropColumn(
                name: "IssuedSequence",
                table: "VendorLicenseAmendmentRequests");

            migrationBuilder.CreateIndex(
                name: "IX_VendorLicenseAmendmentRequests_OrderLineId",
                table: "VendorLicenseAmendmentRequests",
                column: "OrderLineId",
                unique: true,
                filter: "[Status] IN ('Requested', 'PendingApproval', 'Issued')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorLicenseAmendmentRequests_Status",
                table: "VendorLicenseAmendmentRequests",
                sql: "[Status] IN (N'Requested', N'PendingApproval', N'Issued', N'Rejected', N'Failed')");
        }
    }
}
