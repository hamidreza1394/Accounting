using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddTradeBusinessProfileAndImportCases : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ImportCases",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseNumberDisplay = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    CaseNumberNormalized = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ProfileVersion = table.Column<int>(type: "int", nullable: false),
                    MaxItemsPerCase = table.Column<int>(type: "int", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ReplacesImportCaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReplacementReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ReplacementEvidenceReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    ItemsLockedByOrderRegistrationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ItemsLockedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportCases", x => x.Id);
                    table.UniqueConstraint("AK_ImportCases_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.CheckConstraint("CK_ImportCases_Lock_TimePresence", "([ItemsLockedByOrderRegistrationId] IS NOT NULL AND [ItemsLockedAtUtc] IS NOT NULL) OR ([ItemsLockedByOrderRegistrationId] IS NULL AND [ItemsLockedAtUtc] IS NULL)");
                    table.CheckConstraint("CK_ImportCases_Replacement_Coherence", "([ReplacesImportCaseId] IS NOT NULL AND [ReplacementReason] IS NOT NULL AND [ReplacementEvidenceReference] IS NOT NULL) OR [ReplacesImportCaseId] IS NULL");
                });

            migrationBuilder.CreateTable(
                name: "TradeBusinessProfileVersions",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProfileVersion = table.Column<int>(type: "int", nullable: false),
                    MaxItemsPerCase = table.Column<int>(type: "int", nullable: false),
                    MaxItemsPerProforma = table.Column<int>(type: "int", nullable: false),
                    MaxCurrentProformasPerCase = table.Column<int>(type: "int", nullable: false),
                    MaxCurrentOrderRegistrationsPerCase = table.Column<int>(type: "int", nullable: false),
                    AllowProformaSellerChange = table.Column<bool>(type: "bit", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TradeBusinessProfileVersions", x => x.Id);
                    table.UniqueConstraint("AK_TradeBusinessProfileVersions_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.CheckConstraint("CK_TradeBusinessProfileVersions_Caps_Positive", "[MaxItemsPerCase] >= 1 AND [MaxItemsPerProforma] >= 1 AND [MaxCurrentProformasPerCase] >= 1 AND [MaxCurrentOrderRegistrationsPerCase] >= 1");
                    table.CheckConstraint("CK_TradeBusinessProfileVersions_ProfileVersion_Positive", "[ProfileVersion] >= 1");
                });

            migrationBuilder.CreateTable(
                name: "ImportCaseItemChanges",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sequence = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    LineNumber = table.Column<int>(type: "int", nullable: false),
                    PreviousProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PreviousProductCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    PreviousProductName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PreviousProductHsCode = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    NewProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    NewProductCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    NewProductName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    NewProductHsCode = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ActorUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    OccurredAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportCaseItemChanges", x => x.Id);
                    table.CheckConstraint("CK_ImportCaseItemChanges_Sequence_Positive", "[Sequence] >= 1 AND [LineNumber] >= 1");
                    table.ForeignKey(
                        name: "FK_ImportCaseItemChanges_ImportCases_TenantId_CompanyId_CaseId",
                        columns: x => new { x.TenantId, x.CompanyId, x.CaseId },
                        principalSchema: "trade",
                        principalTable: "ImportCases",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ImportCaseItems",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CaseId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LineNumber = table.Column<int>(type: "int", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    ProductName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ProductHsCode = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ImportCaseItems", x => x.Id);
                    table.CheckConstraint("CK_ImportCaseItems_LineNumber_Positive", "[LineNumber] >= 1");
                    table.ForeignKey(
                        name: "FK_ImportCaseItems_ImportCases_TenantId_CompanyId_CaseId",
                        columns: x => new { x.TenantId, x.CompanyId, x.CaseId },
                        principalSchema: "trade",
                        principalTable: "ImportCases",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TradeBusinessProfileIncoterms",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProfileVersionId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "varchar(3)", unicode: false, maxLength: 3, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TradeBusinessProfileIncoterms", x => x.Id);
                    table.CheckConstraint("CK_TradeBusinessProfileIncoterms_Code_Canonical", "LEN([Code]) >= 1 AND [Code] COLLATE Latin1_General_BIN NOT LIKE '%[^A-Z]%'");
                    table.ForeignKey(
                        name: "FK_TradeBusinessProfileIncoterms_TradeBusinessProfileVersions_TenantId_CompanyId_ProfileVersionId",
                        columns: x => new { x.TenantId, x.CompanyId, x.ProfileVersionId },
                        principalSchema: "trade",
                        principalTable: "TradeBusinessProfileVersions",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "UX_ImportCaseItemChanges_Tenant_Company_Case_Sequence",
                schema: "trade",
                table: "ImportCaseItemChanges",
                columns: new[] { "TenantId", "CompanyId", "CaseId", "Sequence" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ImportCaseItems_Tenant_Company_Case_Line",
                schema: "trade",
                table: "ImportCaseItems",
                columns: new[] { "TenantId", "CompanyId", "CaseId", "LineNumber" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_ImportCases_Tenant_Company_Number",
                schema: "trade",
                table: "ImportCases",
                columns: new[] { "TenantId", "CompanyId", "CaseNumberNormalized" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_TradeBusinessProfileIncoterms_Tenant_Company_Profile_Code",
                schema: "trade",
                table: "TradeBusinessProfileIncoterms",
                columns: new[] { "TenantId", "CompanyId", "ProfileVersionId", "Code" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "UX_TradeBusinessProfileVersions_Tenant_Company_Version",
                schema: "trade",
                table: "TradeBusinessProfileVersions",
                columns: new[] { "TenantId", "CompanyId", "ProfileVersion" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ImportCaseItemChanges",
                schema: "trade");

            migrationBuilder.DropTable(
                name: "ImportCaseItems",
                schema: "trade");

            migrationBuilder.DropTable(
                name: "TradeBusinessProfileIncoterms",
                schema: "trade");

            migrationBuilder.DropTable(
                name: "ImportCases",
                schema: "trade");

            migrationBuilder.DropTable(
                name: "TradeBusinessProfileVersions",
                schema: "trade");
        }
    }
}
