using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Faranou.Vendor.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class VendorCustomerSetupWizard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "DeploymentType",
                table: "VendorInstallations",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Domain",
                table: "VendorInstallations",
                type: "nvarchar(253)",
                maxLength: 253,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Edition",
                table: "VendorInstallations",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Hostname",
                table: "VendorInstallations",
                type: "nvarchar(253)",
                maxLength: 253,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "VendorInstallations",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OperatingSystem",
                table: "VendorInstallations",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ProductVersion",
                table: "VendorInstallations",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Address",
                table: "VendorCustomers",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "City",
                table: "VendorCustomers",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactName",
                table: "VendorCustomers",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContactTitle",
                table: "VendorCustomers",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Country",
                table: "VendorCustomers",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CustomerType",
                table: "VendorCustomers",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "EconomicCode",
                table: "VendorCustomers",
                type: "nvarchar(16)",
                maxLength: 16,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Email",
                table: "VendorCustomers",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FinanceEmail",
                table: "VendorCustomers",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Mobile",
                table: "VendorCustomers",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NationalCode",
                table: "VendorCustomers",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "NationalId",
                table: "VendorCustomers",
                type: "nvarchar(11)",
                maxLength: 11,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "VendorCustomers",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Phone",
                table: "VendorCustomers",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PostalCode",
                table: "VendorCustomers",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Province",
                table: "VendorCustomers",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ReferralSource",
                table: "VendorCustomers",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RegistrationNumber",
                table: "VendorCustomers",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SitePhone",
                table: "VendorCustomers",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SupportEmail",
                table: "VendorCustomers",
                type: "nvarchar(254)",
                maxLength: 254,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "Amount",
                table: "VendorContracts",
                type: "decimal(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContractType",
                table: "VendorContracts",
                type: "nvarchar(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                table: "VendorContracts",
                type: "nvarchar(2000)",
                maxLength: 2000,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SignedAtUtc",
                table: "VendorContracts",
                type: "datetimeoffset",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Title",
                table: "VendorContracts",
                type: "nvarchar(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "VendorCustomerSetups",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CustomerId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Status = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    CurrentStep = table.Column<int>(type: "int", nullable: false),
                    ContractSkipped = table.Column<bool>(type: "bit", nullable: false),
                    ContractId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    LicenseId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    InstallationId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ProvisioningRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedByUserId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false, defaultValueSql: "CONVERT(datetimeoffset, SYSUTCDATETIME())"),
                    UpdatedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CompletedAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_VendorCustomerSetups", x => x.Id);
                    table.CheckConstraint("CK_VendorCustomerSetups_CurrentStep", "[CurrentStep] >= 1 AND [CurrentStep] <= 8");
                    table.CheckConstraint("CK_VendorCustomerSetups_Status", "[Status] IN (N'InProgress', N'Completed', N'Cancelled')");
                    table.ForeignKey(
                        name: "FK_VendorCustomerSetups_VendorContracts_ContractId",
                        column: x => x.ContractId,
                        principalTable: "VendorContracts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorCustomerSetups_VendorCustomers_CustomerId",
                        column: x => x.CustomerId,
                        principalTable: "VendorCustomers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorCustomerSetups_VendorInstallations_InstallationId",
                        column: x => x.InstallationId,
                        principalTable: "VendorInstallations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorCustomerSetups_VendorLicenses_LicenseId",
                        column: x => x.LicenseId,
                        principalTable: "VendorLicenses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_VendorCustomerSetups_VendorProvisioningRequests_ProvisioningRequestId",
                        column: x => x.ProvisioningRequestId,
                        principalTable: "VendorProvisioningRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorInstallations_DeploymentType",
                table: "VendorInstallations",
                sql: "[DeploymentType] IS NULL OR [DeploymentType] IN (N'Dedicated', N'Cloud')");

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomers_NationalCode",
                table: "VendorCustomers",
                column: "NationalCode",
                unique: true,
                filter: "[NationalCode] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomers_NationalId",
                table: "VendorCustomers",
                column: "NationalId",
                unique: true,
                filter: "[NationalId] IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorCustomers_CustomerType",
                table: "VendorCustomers",
                sql: "[CustomerType] IS NULL OR [CustomerType] IN (N'Individual', N'Legal')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorContracts_Amount",
                table: "VendorContracts",
                sql: "[Amount] IS NULL OR [Amount] >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "CK_VendorContracts_ContractType",
                table: "VendorContracts",
                sql: "[ContractType] IS NULL OR [ContractType] IN (N'Sale', N'Subscription', N'Support', N'Other')");

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomerSetups_ContractId",
                table: "VendorCustomerSetups",
                column: "ContractId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomerSetups_CustomerId",
                table: "VendorCustomerSetups",
                column: "CustomerId",
                unique: true,
                filter: "[Status] = N'InProgress'");

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomerSetups_CustomerId_Status_CreatedAtUtc",
                table: "VendorCustomerSetups",
                columns: new[] { "CustomerId", "Status", "CreatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomerSetups_InstallationId",
                table: "VendorCustomerSetups",
                column: "InstallationId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomerSetups_LicenseId",
                table: "VendorCustomerSetups",
                column: "LicenseId");

            migrationBuilder.CreateIndex(
                name: "IX_VendorCustomerSetups_ProvisioningRequestId",
                table: "VendorCustomerSetups",
                column: "ProvisioningRequestId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "VendorCustomerSetups");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorInstallations_DeploymentType",
                table: "VendorInstallations");

            migrationBuilder.DropIndex(
                name: "IX_VendorCustomers_NationalCode",
                table: "VendorCustomers");

            migrationBuilder.DropIndex(
                name: "IX_VendorCustomers_NationalId",
                table: "VendorCustomers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorCustomers_CustomerType",
                table: "VendorCustomers");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorContracts_Amount",
                table: "VendorContracts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_VendorContracts_ContractType",
                table: "VendorContracts");

            migrationBuilder.DropColumn(
                name: "DeploymentType",
                table: "VendorInstallations");

            migrationBuilder.DropColumn(
                name: "Domain",
                table: "VendorInstallations");

            migrationBuilder.DropColumn(
                name: "Edition",
                table: "VendorInstallations");

            migrationBuilder.DropColumn(
                name: "Hostname",
                table: "VendorInstallations");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "VendorInstallations");

            migrationBuilder.DropColumn(
                name: "OperatingSystem",
                table: "VendorInstallations");

            migrationBuilder.DropColumn(
                name: "ProductVersion",
                table: "VendorInstallations");

            migrationBuilder.DropColumn(
                name: "Address",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "City",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "ContactName",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "ContactTitle",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "Country",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "CustomerType",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "EconomicCode",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "Email",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "FinanceEmail",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "Mobile",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "NationalCode",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "NationalId",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "Phone",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "PostalCode",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "Province",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "ReferralSource",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "RegistrationNumber",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "SitePhone",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "SupportEmail",
                table: "VendorCustomers");

            migrationBuilder.DropColumn(
                name: "Amount",
                table: "VendorContracts");

            migrationBuilder.DropColumn(
                name: "ContractType",
                table: "VendorContracts");

            migrationBuilder.DropColumn(
                name: "Notes",
                table: "VendorContracts");

            migrationBuilder.DropColumn(
                name: "SignedAtUtc",
                table: "VendorContracts");

            migrationBuilder.DropColumn(
                name: "Title",
                table: "VendorContracts");
        }
    }
}
