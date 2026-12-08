using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SeparateTenantAndCompanyOwnership : Migration
    {
        // The only place Trade reads a Core table (owner decision 2026-12-08, documented exception to D-090):
        // a one-time ownership mapping. dbo.Companies is referenced only through dynamic SQL, so an empty Trade
        // database without Core still migrates.
        internal const string PreflightSql = """
            IF EXISTS (SELECT 1 FROM [trade].[Parties]) OR EXISTS (SELECT 1 FROM [trade].[Products])
               OR EXISTS (SELECT 1 FROM [trade].[PartyRoleAssignments]) OR EXISTS (SELECT 1 FROM [trade].[ImportCases])
               OR EXISTS (SELECT 1 FROM [trade].[TradeBusinessProfileVersions])
            BEGIN
                IF OBJECT_ID(N'[dbo].[Companies]', N'U') IS NULL OR COL_LENGTH(N'dbo.Companies', N'TenantId') IS NULL
                    THROW 51200, 'Trade ownership migration stopped: dbo.Companies with a TenantId column is required. Apply the Core migrations first. Nothing was changed.', 1;

                EXEC sys.sp_executesql N'
                    IF EXISTS (
                        SELECT 1 FROM (SELECT [TenantId] AS [CompanyId] FROM [trade].[Parties]
                                       UNION ALL SELECT [TenantId] FROM [trade].[Products]
                                       UNION ALL SELECT [TenantId] FROM [trade].[PartyRoleAssignments]) AS [legacy]
                        LEFT JOIN [dbo].[Companies] AS [c] ON [c].[Id] = [legacy].[CompanyId]
                        WHERE [c].[Id] IS NULL)
                        THROW 51201, ''Trade ownership migration stopped: a Trade row refers to a company that does not exist. Nothing was changed.'', 1;

                    IF EXISTS (
                        SELECT 1 FROM (SELECT [TenantId] AS [CompanyId] FROM [trade].[Parties]
                                       UNION ALL SELECT [TenantId] FROM [trade].[Products]
                                       UNION ALL SELECT [TenantId] FROM [trade].[PartyRoleAssignments]) AS [legacy]
                        INNER JOIN [dbo].[Companies] AS [c] ON [c].[Id] = [legacy].[CompanyId]
                        WHERE [c].[TenantId] IS NULL)
                        THROW 51202, ''Trade ownership migration stopped: a company that owns Trade rows has no TenantId. Run the approved tenant manifest backfill first. Nothing was changed.'', 1;

                    IF EXISTS (
                        SELECT 1 FROM (SELECT [TenantId], [CompanyId] FROM [trade].[ImportCases]
                                       UNION ALL SELECT [TenantId], [CompanyId] FROM [trade].[TradeBusinessProfileVersions]) AS [s]
                        LEFT JOIN [dbo].[Companies] AS [c] ON [c].[Id] = [s].[CompanyId]
                        WHERE [c].[Id] IS NULL OR [c].[TenantId] IS NULL OR [c].[TenantId] <> [s].[TenantId])
                        THROW 51203, ''Trade ownership migration stopped: an import case or business profile does not match the tenant of its company. Nothing was changed.'', 1;';
            END
            """;

        internal const string BackfillSql = """
            IF EXISTS (SELECT 1 FROM [trade].[Parties]) OR EXISTS (SELECT 1 FROM [trade].[Products])
               OR EXISTS (SELECT 1 FROM [trade].[PartyRoleAssignments])
            BEGIN
                EXEC sys.sp_executesql N'
                    UPDATE [t] SET [TenantId] = [c].[TenantId] FROM [trade].[Parties] AS [t]
                        INNER JOIN [dbo].[Companies] AS [c] ON [c].[Id] = [t].[CompanyId];
                    UPDATE [t] SET [TenantId] = [c].[TenantId] FROM [trade].[Products] AS [t]
                        INNER JOIN [dbo].[Companies] AS [c] ON [c].[Id] = [t].[CompanyId];
                    UPDATE [t] SET [TenantId] = [c].[TenantId] FROM [trade].[PartyRoleAssignments] AS [t]
                        INNER JOIN [dbo].[Companies] AS [c] ON [c].[Id] = [t].[CompanyId];

                    IF EXISTS (
                        SELECT 1 FROM (SELECT [TenantId], [CompanyId] FROM [trade].[Parties]
                                       UNION ALL SELECT [TenantId], [CompanyId] FROM [trade].[Products]
                                       UNION ALL SELECT [TenantId], [CompanyId] FROM [trade].[PartyRoleAssignments]) AS [m]
                        LEFT JOIN [dbo].[Companies] AS [c] ON [c].[Id] = [m].[CompanyId] AND [c].[TenantId] = [m].[TenantId]
                        WHERE [c].[Id] IS NULL)
                        THROW 51204, ''Trade ownership migration stopped: the backfill left a row without verified ownership.'', 1;';
            END
            """;

        // Dropping the two new tables would lose data, so a downgrade is refused once they hold any.
        internal const string DowngradePreflightSql = """
            IF EXISTS (SELECT 1 FROM [trade].[PartyBankAccounts]) OR EXISTS (SELECT 1 FROM [trade].[ProductIdentifiers])
                THROW 51205, 'Trade ownership downgrade stopped: bank accounts or product identifiers exist. Restore a backup instead.', 1;
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // D-120/D-092: every check runs before the first schema change; a THROW rolls the migration back.
            migrationBuilder.Sql(PreflightSql);

            migrationBuilder.DropForeignKey(name: "FK_PartyRoleAssignments_Parties_TenantId_PartyId", schema: "trade", table: "PartyRoleAssignments");
            migrationBuilder.DropIndex(name: "UX_Parties_Tenant_Code_Active", schema: "trade", table: "Parties");
            migrationBuilder.DropUniqueConstraint(name: "AK_Parties_TenantId_Id", schema: "trade", table: "Parties");
            migrationBuilder.DropIndex(name: "UX_Products_Tenant_Code_Active", schema: "trade", table: "Products");
            migrationBuilder.DropUniqueConstraint(name: "AK_Products_TenantId_Id", schema: "trade", table: "Products");
            migrationBuilder.DropIndex(name: "UX_PartyRoleAssignments_Tenant_Party_Role_Active", schema: "trade", table: "PartyRoleAssignments");
            migrationBuilder.DropUniqueConstraint(name: "AK_PartyRoleAssignments_TenantId_Id", schema: "trade", table: "PartyRoleAssignments");

            // The legacy column holds Company.Id: rename it, then add the real tenant next to it.
            migrationBuilder.RenameColumn(name: "TenantId", schema: "trade", table: "Parties", newName: "CompanyId");
            migrationBuilder.RenameColumn(name: "TenantId", schema: "trade", table: "Products", newName: "CompanyId");
            migrationBuilder.RenameColumn(name: "TenantId", schema: "trade", table: "PartyRoleAssignments", newName: "CompanyId");
            migrationBuilder.AddColumn<Guid>(name: "TenantId", schema: "trade", table: "Parties", type: "uniqueidentifier", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "TenantId", schema: "trade", table: "Products", type: "uniqueidentifier", nullable: true);
            migrationBuilder.AddColumn<Guid>(name: "TenantId", schema: "trade", table: "PartyRoleAssignments", type: "uniqueidentifier", nullable: true);

            migrationBuilder.Sql(BackfillSql);

            migrationBuilder.AlterColumn<Guid>(name: "TenantId", schema: "trade", table: "Parties", type: "uniqueidentifier", nullable: false, oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);
            migrationBuilder.AlterColumn<Guid>(name: "TenantId", schema: "trade", table: "Products", type: "uniqueidentifier", nullable: false, oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);
            migrationBuilder.AlterColumn<Guid>(name: "TenantId", schema: "trade", table: "PartyRoleAssignments", type: "uniqueidentifier", nullable: false, oldClrType: typeof(Guid), oldType: "uniqueidentifier", oldNullable: true);

            migrationBuilder.AddUniqueConstraint(name: "AK_Parties_TenantId_CompanyId_Id", schema: "trade", table: "Parties", columns: new[] { "TenantId", "CompanyId", "Id" });
            migrationBuilder.CreateIndex(
                name: "UX_Parties_Company_Code_Active",
                schema: "trade",
                table: "Parties",
                columns: new[] { "CompanyId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddUniqueConstraint(name: "AK_Products_TenantId_CompanyId_Id", schema: "trade", table: "Products", columns: new[] { "TenantId", "CompanyId", "Id" });
            migrationBuilder.CreateIndex(
                name: "UX_Products_Company_Code_Active",
                schema: "trade",
                table: "Products",
                columns: new[] { "CompanyId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddUniqueConstraint(name: "AK_PartyRoleAssignments_TenantId_CompanyId_Id", schema: "trade", table: "PartyRoleAssignments", columns: new[] { "TenantId", "CompanyId", "Id" });
            migrationBuilder.CreateIndex(
                name: "UX_PartyRoleAssignments_Company_Party_Role_Active",
                schema: "trade",
                table: "PartyRoleAssignments",
                columns: new[] { "CompanyId", "PartyId", "Role" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddForeignKey(
                name: "FK_PartyRoleAssignments_Parties_TenantId_CompanyId_PartyId",
                schema: "trade",
                table: "PartyRoleAssignments",
                columns: new[] { "TenantId", "CompanyId", "PartyId" },
                principalSchema: "trade",
                principalTable: "Parties",
                principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateIndex(
                name: "IX_PartyRoleAssignments_TenantId_CompanyId_PartyId",
                schema: "trade",
                table: "PartyRoleAssignments",
                columns: new[] { "TenantId", "CompanyId", "PartyId" });

            migrationBuilder.CreateTable(
                name: "PartyBankAccounts",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PartyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BankName = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    AccountNumber = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false),
                    Iban = table.Column<string>(type: "varchar(34)", unicode: false, maxLength: 34, nullable: true),
                    AccountHolder = table.Column<string>(type: "nvarchar(160)", maxLength: 160, nullable: false),
                    VerificationStatus = table.Column<string>(type: "varchar(16)", unicode: false, maxLength: 16, nullable: false),
                    VerifiedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    VerifiedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    RejectionReason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PartyBankAccounts", x => x.Id);
                    table.UniqueConstraint("AK_PartyBankAccounts_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_PartyBankAccounts_Parties_TenantId_CompanyId_PartyId",
                        columns: x => new { x.TenantId, x.CompanyId, x.PartyId },
                        principalSchema: "trade",
                        principalTable: "Parties",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ProductIdentifiers",
                schema: "trade",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ProductId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SupplierPartyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RegistrationSourceCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    OriginCountryCode = table.Column<string>(type: "varchar(2)", unicode: false, maxLength: 2, nullable: true),
                    CommodityTypeCode = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Gtin = table.Column<string>(type: "varchar(32)", unicode: false, maxLength: 32, nullable: true),
                    Irc = table.Column<string>(type: "varchar(64)", unicode: false, maxLength: 64, nullable: true),
                    ValidUntil = table.Column<DateOnly>(type: "date", nullable: false),
                    IsLinked = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CompanyId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    UpdatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false, defaultValue: false),
                    DeletedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProductIdentifiers", x => x.Id);
                    table.UniqueConstraint("AK_ProductIdentifiers_TenantId_CompanyId_Id", x => new { x.TenantId, x.CompanyId, x.Id });
                    table.ForeignKey(
                        name: "FK_ProductIdentifiers_Products_TenantId_CompanyId_ProductId",
                        columns: x => new { x.TenantId, x.CompanyId, x.ProductId },
                        principalSchema: "trade",
                        principalTable: "Products",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ProductIdentifiers_Parties_TenantId_CompanyId_SupplierPartyId",
                        columns: x => new { x.TenantId, x.CompanyId, x.SupplierPartyId },
                        principalSchema: "trade",
                        principalTable: "Parties",
                        principalColumns: new[] { "TenantId", "CompanyId", "Id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_PartyBankAccounts_TenantId_CompanyId_PartyId",
                schema: "trade",
                table: "PartyBankAccounts",
                columns: new[] { "TenantId", "CompanyId", "PartyId" });

            migrationBuilder.CreateIndex(
                name: "UX_PartyBankAccounts_Company_Iban_Active",
                schema: "trade",
                table: "PartyBankAccounts",
                columns: new[] { "CompanyId", "Iban" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [Iban] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_PartyBankAccounts_Company_Bank_Account_Active",
                schema: "trade",
                table: "PartyBankAccounts",
                columns: new[] { "CompanyId", "BankName", "AccountNumber" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_ProductIdentifiers_TenantId_CompanyId_ProductId",
                schema: "trade",
                table: "ProductIdentifiers",
                columns: new[] { "TenantId", "CompanyId", "ProductId" });

            migrationBuilder.CreateIndex(
                name: "IX_ProductIdentifiers_TenantId_CompanyId_SupplierPartyId",
                schema: "trade",
                table: "ProductIdentifiers",
                columns: new[] { "TenantId", "CompanyId", "SupplierPartyId" });

            migrationBuilder.CreateIndex(
                name: "UX_ProductIdentifiers_Company_GTIN_Active",
                schema: "trade",
                table: "ProductIdentifiers",
                columns: new[] { "CompanyId", "Gtin" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [Gtin] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "UX_ProductIdentifiers_Company_IRC_Active",
                schema: "trade",
                table: "ProductIdentifiers",
                columns: new[] { "CompanyId", "Irc" },
                unique: true,
                filter: "[IsDeleted] = 0 AND [Irc] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DowngradePreflightSql);

            migrationBuilder.DropTable(name: "ProductIdentifiers", schema: "trade");
            migrationBuilder.DropTable(name: "PartyBankAccounts", schema: "trade");

            migrationBuilder.DropForeignKey(name: "FK_PartyRoleAssignments_Parties_TenantId_CompanyId_PartyId", schema: "trade", table: "PartyRoleAssignments");
            migrationBuilder.DropIndex(name: "IX_PartyRoleAssignments_TenantId_CompanyId_PartyId", schema: "trade", table: "PartyRoleAssignments");
            migrationBuilder.DropIndex(name: "UX_Parties_Company_Code_Active", schema: "trade", table: "Parties");
            migrationBuilder.DropUniqueConstraint(name: "AK_Parties_TenantId_CompanyId_Id", schema: "trade", table: "Parties");
            migrationBuilder.DropIndex(name: "UX_Products_Company_Code_Active", schema: "trade", table: "Products");
            migrationBuilder.DropUniqueConstraint(name: "AK_Products_TenantId_CompanyId_Id", schema: "trade", table: "Products");
            migrationBuilder.DropIndex(name: "UX_PartyRoleAssignments_Company_Party_Role_Active", schema: "trade", table: "PartyRoleAssignments");
            migrationBuilder.DropUniqueConstraint(name: "AK_PartyRoleAssignments_TenantId_CompanyId_Id", schema: "trade", table: "PartyRoleAssignments");

            migrationBuilder.DropColumn(name: "TenantId", schema: "trade", table: "Parties");
            migrationBuilder.RenameColumn(name: "CompanyId", schema: "trade", table: "Parties", newName: "TenantId");
            migrationBuilder.DropColumn(name: "TenantId", schema: "trade", table: "Products");
            migrationBuilder.RenameColumn(name: "CompanyId", schema: "trade", table: "Products", newName: "TenantId");
            migrationBuilder.DropColumn(name: "TenantId", schema: "trade", table: "PartyRoleAssignments");
            migrationBuilder.RenameColumn(name: "CompanyId", schema: "trade", table: "PartyRoleAssignments", newName: "TenantId");

            migrationBuilder.AddUniqueConstraint(name: "AK_Parties_TenantId_Id", schema: "trade", table: "Parties", columns: new[] { "TenantId", "Id" });
            migrationBuilder.CreateIndex(
                name: "UX_Parties_Tenant_Code_Active",
                schema: "trade",
                table: "Parties",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddUniqueConstraint(name: "AK_Products_TenantId_Id", schema: "trade", table: "Products", columns: new[] { "TenantId", "Id" });
            migrationBuilder.CreateIndex(
                name: "UX_Products_Tenant_Code_Active",
                schema: "trade",
                table: "Products",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddUniqueConstraint(name: "AK_PartyRoleAssignments_TenantId_Id", schema: "trade", table: "PartyRoleAssignments", columns: new[] { "TenantId", "Id" });
            migrationBuilder.CreateIndex(
                name: "UX_PartyRoleAssignments_Tenant_Party_Role_Active",
                schema: "trade",
                table: "PartyRoleAssignments",
                columns: new[] { "TenantId", "PartyId", "Role" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddForeignKey(
                name: "FK_PartyRoleAssignments_Parties_TenantId_PartyId",
                schema: "trade",
                table: "PartyRoleAssignments",
                columns: new[] { "TenantId", "PartyId" },
                principalSchema: "trade",
                principalTable: "Parties",
                principalColumns: new[] { "TenantId", "Id" },
                onDelete: ReferentialAction.Restrict);
        }
    }
}
