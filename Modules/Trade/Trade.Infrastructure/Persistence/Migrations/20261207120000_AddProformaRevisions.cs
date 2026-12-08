using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProformaRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Proformas",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ImportCaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProformaNumberDisplay = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ProformaNumberNormalized = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    SellerPartyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    MaxItemsPerProforma = table.Column<int>(type: "int", nullable: false),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Proformas", x => x.Id);
                    table.UniqueConstraint("AK_Proformas_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.CheckConstraint("CK_Proformas_Status", "[Status] BETWEEN 1 AND 2");
                    table.ForeignKey(
                        name: "FK_Proformas_ImportCases_TenantId_CompanyId_ImportCaseId",
                        columns: x => new { x.TenantId, x.CompanyId, x.ImportCaseId },
                        principalSchema: "trade",
                        principalTable: "ImportCases",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProformaRevisions",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProformaId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevisionNumber = table.Column<int>(type: "int", nullable: false),
                    ValidUntil = table.Column<DateOnly>(type: "date", nullable: false),
                    CurrencyCode = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false),
                    IncotermCode = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: true),
                    FinalAmount = table.Column<decimal>(type: "decimal(28,10)", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    IsFinalized = table.Column<bool>(type: "bit", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    FinalizedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FinalizedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProformaRevisions", x => x.Id);
                    table.UniqueConstraint("AK_ProformaRevisions_TenantId_CompanyId_ProformaId_Id", x => new { x.TenantId, x.CompanyId, x.ProformaId, x.Id });
                    table.CheckConstraint("CK_ProformaRevisions_Finalization_Coherence", "([IsFinalized] = 1 AND [FinalizedByUserId] IS NOT NULL AND [FinalizedAtUtc] IS NOT NULL) OR ([IsFinalized] = 0 AND [FinalizedByUserId] IS NULL AND [FinalizedAtUtc] IS NULL)");
                    table.CheckConstraint("CK_ProformaRevisions_RevisionNumber_Positive", "[RevisionNumber] >= 1");
                    table.CheckConstraint("CK_ProformaRevisions_ValidUntil_NotDefault", "[ValidUntil] > '0001-01-01'");
                    table.ForeignKey(
                        name: "FK_ProformaRevisions_Proformas_TenantId_CompanyId_ProformaId",
                        columns: x => new { x.TenantId, x.CompanyId, x.ProformaId },
                        principalSchema: "trade",
                        principalTable: "Proformas",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProformaRevisionLines",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProformaId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LineNumber = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProductHsCode = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    TradeUnitCode = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    TradeQuantity = table.Column<decimal>(type: "decimal(28,10)", nullable: false),
                    BaseUnitCode = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    ConversionFactor = table.Column<decimal>(type: "decimal(28,10)", nullable: false),
                    BaseQuantity = table.Column<decimal>(type: "decimal(28,10)", nullable: false),
                    RoundingDecimals = table.Column<int>(type: "int", nullable: false),
                    RoundingMode = table.Column<int>(type: "int", nullable: false),
                    UnitPrice = table.Column<decimal>(type: "decimal(28,10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProformaRevisionLines", x => x.Id);
                    table.CheckConstraint("CK_ProformaRevisionLines_LineNumber_Positive", "[LineNumber] >= 1");
                    table.CheckConstraint("CK_ProformaRevisionLines_Quantity_Positive", "[TradeQuantity] > 0 AND [BaseQuantity] > 0 AND [ConversionFactor] > 0");
                    table.CheckConstraint("CK_ProformaRevisionLines_UnitPrice_Positive", "[UnitPrice] > 0");
                    table.ForeignKey(
                        name: "FK_ProformaRevisionLines_ProformaRevisions_TenantId_CompanyId_ProformaId_RevisionId",
                        columns: x => new { x.TenantId, x.CompanyId, x.ProformaId, x.RevisionId },
                        principalSchema: "trade",
                        principalTable: "ProformaRevisions",
                        principalColumns: new[] { "TenantId", "CompanyId", "ProformaId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProformaRevisionPaymentStages",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProformaId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RevisionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StageNumber = table.Column<int>(type: "int", nullable: false),
                    MethodCode = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    Percent = table.Column<decimal>(type: "decimal(28,10)", nullable: true),
                    Amount = table.Column<decimal>(type: "decimal(28,10)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProformaRevisionPaymentStages", x => x.Id);
                    table.CheckConstraint("CK_ProformaRevisionPaymentStages_Amount_Positive", "[Amount] > 0");
                    table.CheckConstraint("CK_ProformaRevisionPaymentStages_StageNumber_Positive", "[StageNumber] >= 1");
                    table.ForeignKey(
                        name: "FK_ProformaRevisionPaymentStages_ProformaRevisions_TenantId_CompanyId_ProformaId_RevisionId",
                        columns: x => new { x.TenantId, x.CompanyId, x.ProformaId, x.RevisionId },
                        principalSchema: "trade",
                        principalTable: "ProformaRevisions",
                        principalColumns: new[] { "TenantId", "CompanyId", "ProformaId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ProformaRevisionLines_TenantId_CompanyId_ProformaId_RevisionId",
                schema: "trade",
                table: "ProformaRevisionLines",
                columns: new[] { "TenantId", "CompanyId", "ProformaId", "RevisionId" });

            migrationBuilder.CreateIndex(
                name: "UX_ProformaRevisionLines_Tenant_Company_Revision_Line",
                schema: "trade",
                table: "ProformaRevisionLines",
                columns: new[] { "TenantId", "CompanyId", "RevisionId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ProformaRevisionPaymentStages_TenantId_CompanyId_ProformaId_RevisionId",
                schema: "trade",
                table: "ProformaRevisionPaymentStages",
                columns: new[] { "TenantId", "CompanyId", "ProformaId", "RevisionId" });

            migrationBuilder.CreateIndex(
                name: "UX_ProformaRevisionPaymentStages_Tenant_Company_Revision_Stage",
                schema: "trade",
                table: "ProformaRevisionPaymentStages",
                columns: new[] { "TenantId", "CompanyId", "RevisionId", "StageNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ProformaRevisions_Tenant_Company_Proforma_Number",
                schema: "trade",
                table: "ProformaRevisions",
                columns: new[] { "TenantId", "CompanyId", "ProformaId", "RevisionNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Proformas_TenantId_CompanyId_ImportCaseId",
                schema: "trade",
                table: "Proformas",
                columns: new[] { "TenantId", "CompanyId", "ImportCaseId" });

            migrationBuilder.CreateIndex(
                name: "UX_Proformas_Tenant_Company_Number",
                schema: "trade",
                table: "Proformas",
                columns: new[] { "TenantId", "CompanyId", "ProformaNumberNormalized" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ProformaRevisionLines",
                schema: "trade");

            migrationBuilder.DropTable(
                name: "ProformaRevisionPaymentStages",
                schema: "trade");

            migrationBuilder.DropTable(
                name: "ProformaRevisions",
                schema: "trade");

            migrationBuilder.DropTable(
                name: "Proformas",
                schema: "trade");
        }
    }
}
