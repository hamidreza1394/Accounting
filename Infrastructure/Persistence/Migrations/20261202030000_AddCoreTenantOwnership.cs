using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCoreTenantOwnership : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Users_Username",
                table: "Users");

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "Companies",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "CompanyEmployees",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "CompanyEmployeeAssignments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "CompanyEmployeePhotos",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "CompanyMembershipRequests",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "CompanyOrganizationalUnits",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "CompanyPositions",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "CompanyRoles",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "FiscalPeriods",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "SecurityAuditEvents",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "Users",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                table: "UserCompanyMemberships",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Companies_TenantId",
                table: "Companies",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyEmployees_TenantId",
                table: "CompanyEmployees",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyEmployeeAssignments_TenantId",
                table: "CompanyEmployeeAssignments",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyEmployeePhotos_TenantId",
                table: "CompanyEmployeePhotos",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyMembershipRequests_TenantId",
                table: "CompanyMembershipRequests",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyOrganizationalUnits_TenantId",
                table: "CompanyOrganizationalUnits",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyPositions_TenantId",
                table: "CompanyPositions",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_CompanyRoles_TenantId",
                table: "CompanyRoles",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_FiscalPeriods_TenantId",
                table: "FiscalPeriods",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_SecurityAuditEvents_TenantId_OccurredAtUtc",
                table: "SecurityAuditEvents",
                columns: new[] { "TenantId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_Users_TenantId_Username",
                table: "Users",
                columns: new[] { "TenantId", "Username" },
                unique: true,
                filter: "[TenantId] IS NOT NULL AND [Username] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Username",
                table: "Users",
                column: "Username",
                unique: true,
                filter: "[Username] IS NOT NULL AND [TenantId] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_UserCompanyMemberships_TenantId",
                table: "UserCompanyMemberships",
                column: "TenantId");

            migrationBuilder.AddForeignKey(
                name: "FK_Companies_Tenants_TenantId",
                table: "Companies",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyEmployees_Tenants_TenantId",
                table: "CompanyEmployees",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyEmployeeAssignments_Tenants_TenantId",
                table: "CompanyEmployeeAssignments",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyEmployeePhotos_Tenants_TenantId",
                table: "CompanyEmployeePhotos",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyMembershipRequests_Tenants_TenantId",
                table: "CompanyMembershipRequests",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyOrganizationalUnits_Tenants_TenantId",
                table: "CompanyOrganizationalUnits",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyPositions_Tenants_TenantId",
                table: "CompanyPositions",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_CompanyRoles_Tenants_TenantId",
                table: "CompanyRoles",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_FiscalPeriods_Tenants_TenantId",
                table: "FiscalPeriods",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_SecurityAuditEvents_Tenants_TenantId",
                table: "SecurityAuditEvents",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Users_Tenants_TenantId",
                table: "Users",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_UserCompanyMemberships_Tenants_TenantId",
                table: "UserCompanyMemberships",
                column: "TenantId",
                principalTable: "Tenants",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_UserCompanyMemberships_Tenants_TenantId",
                table: "UserCompanyMemberships");

            migrationBuilder.DropForeignKey(
                name: "FK_Users_Tenants_TenantId",
                table: "Users");

            migrationBuilder.DropForeignKey(
                name: "FK_SecurityAuditEvents_Tenants_TenantId",
                table: "SecurityAuditEvents");

            migrationBuilder.DropForeignKey(
                name: "FK_FiscalPeriods_Tenants_TenantId",
                table: "FiscalPeriods");

            migrationBuilder.DropForeignKey(
                name: "FK_CompanyRoles_Tenants_TenantId",
                table: "CompanyRoles");

            migrationBuilder.DropForeignKey(
                name: "FK_CompanyPositions_Tenants_TenantId",
                table: "CompanyPositions");

            migrationBuilder.DropForeignKey(
                name: "FK_CompanyOrganizationalUnits_Tenants_TenantId",
                table: "CompanyOrganizationalUnits");

            migrationBuilder.DropForeignKey(
                name: "FK_CompanyMembershipRequests_Tenants_TenantId",
                table: "CompanyMembershipRequests");

            migrationBuilder.DropForeignKey(
                name: "FK_CompanyEmployeePhotos_Tenants_TenantId",
                table: "CompanyEmployeePhotos");

            migrationBuilder.DropForeignKey(
                name: "FK_CompanyEmployeeAssignments_Tenants_TenantId",
                table: "CompanyEmployeeAssignments");

            migrationBuilder.DropForeignKey(
                name: "FK_CompanyEmployees_Tenants_TenantId",
                table: "CompanyEmployees");

            migrationBuilder.DropForeignKey(
                name: "FK_Companies_Tenants_TenantId",
                table: "Companies");

            migrationBuilder.DropIndex(
                name: "IX_UserCompanyMemberships_TenantId",
                table: "UserCompanyMemberships");

            migrationBuilder.DropIndex(
                name: "IX_Users_Username",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_Users_TenantId_Username",
                table: "Users");

            migrationBuilder.DropIndex(
                name: "IX_SecurityAuditEvents_TenantId_OccurredAtUtc",
                table: "SecurityAuditEvents");

            migrationBuilder.DropIndex(
                name: "IX_FiscalPeriods_TenantId",
                table: "FiscalPeriods");

            migrationBuilder.DropIndex(
                name: "IX_CompanyRoles_TenantId",
                table: "CompanyRoles");

            migrationBuilder.DropIndex(
                name: "IX_CompanyPositions_TenantId",
                table: "CompanyPositions");

            migrationBuilder.DropIndex(
                name: "IX_CompanyOrganizationalUnits_TenantId",
                table: "CompanyOrganizationalUnits");

            migrationBuilder.DropIndex(
                name: "IX_CompanyMembershipRequests_TenantId",
                table: "CompanyMembershipRequests");

            migrationBuilder.DropIndex(
                name: "IX_CompanyEmployeePhotos_TenantId",
                table: "CompanyEmployeePhotos");

            migrationBuilder.DropIndex(
                name: "IX_CompanyEmployeeAssignments_TenantId",
                table: "CompanyEmployeeAssignments");

            migrationBuilder.DropIndex(
                name: "IX_CompanyEmployees_TenantId",
                table: "CompanyEmployees");

            migrationBuilder.DropIndex(
                name: "IX_Companies_TenantId",
                table: "Companies");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "UserCompanyMemberships");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Users");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "SecurityAuditEvents");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "FiscalPeriods");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "CompanyRoles");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "CompanyPositions");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "CompanyOrganizationalUnits");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "CompanyMembershipRequests");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "CompanyEmployeePhotos");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "CompanyEmployeeAssignments");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "CompanyEmployees");

            migrationBuilder.DropColumn(
                name: "TenantId",
                table: "Companies");

            migrationBuilder.CreateIndex(
                name: "IX_Users_Username",
                table: "Users",
                column: "Username",
                unique: true,
                filter: "[Username] IS NOT NULL");
        }
    }
}
