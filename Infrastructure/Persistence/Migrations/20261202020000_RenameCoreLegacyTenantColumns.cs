using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Data.Migrations
{
    /// <inheritdoc />
    public partial class RenameCoreLegacyTenantColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "CompanyEmployeeAssignments",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "CompanyEmployeePhotos",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "CompanyEmployees",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "DestinationTenantId",
                table: "CompanyMembershipRequests",
                newName: "DestinationCompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "CompanyOrganizationalUnits",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "CompanyPositions",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "CompanyRoles",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "FiscalPeriods",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "SecurityAuditEvents",
                newName: "CompanyId");

            migrationBuilder.RenameColumn(
                name: "TenantId",
                table: "UserCompanyMemberships",
                newName: "CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_EmployeeId_TenantId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_EmployeeId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_ManagerEmployeeId_TenantId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_ManagerEmployeeId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_OrganizationalUnitId_TenantId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_OrganizationalUnitId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_PositionId_TenantId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_PositionId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_TenantId_EmployeeId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_CompanyId_EmployeeId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_TenantId_OrganizationalUnitId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_CompanyId_OrganizationalUnitId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_TenantId_PositionId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_CompanyId_PositionId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeePhotos_EmployeeId_TenantId",
                table: "CompanyEmployeePhotos",
                newName: "IX_CompanyEmployeePhotos_EmployeeId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeePhotos_TenantId",
                table: "CompanyEmployeePhotos",
                newName: "IX_CompanyEmployeePhotos_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployees_TenantId_EmployeeNumber",
                table: "CompanyEmployees",
                newName: "IX_CompanyEmployees_CompanyId_EmployeeNumber");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployees_UserCompanyMembershipId_TenantId",
                table: "CompanyEmployees",
                newName: "IX_CompanyEmployees_UserCompanyMembershipId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyMembershipRequests_ApprovedRoleId_DestinationTenantId",
                table: "CompanyMembershipRequests",
                newName: "IX_CompanyMembershipRequests_ApprovedRoleId_DestinationCompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyMembershipRequests_DestinationTenantId_Status_RequestedAtUtc",
                table: "CompanyMembershipRequests",
                newName: "IX_CompanyMembershipRequests_DestinationCompanyId_Status_RequestedAtUtc");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyMembershipRequests_UserId_DestinationTenantId",
                table: "CompanyMembershipRequests",
                newName: "IX_CompanyMembershipRequests_UserId_DestinationCompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyOrganizationalUnits_ParentUnitId_TenantId",
                table: "CompanyOrganizationalUnits",
                newName: "IX_CompanyOrganizationalUnits_ParentUnitId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyOrganizationalUnits_TenantId_Code",
                table: "CompanyOrganizationalUnits",
                newName: "IX_CompanyOrganizationalUnits_CompanyId_Code");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyOrganizationalUnits_TenantId_ParentUnitId",
                table: "CompanyOrganizationalUnits",
                newName: "IX_CompanyOrganizationalUnits_CompanyId_ParentUnitId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyPositions_TenantId_Code",
                table: "CompanyPositions",
                newName: "IX_CompanyPositions_CompanyId_Code");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyRoles_TenantId_Code",
                table: "CompanyRoles",
                newName: "IX_CompanyRoles_CompanyId_Code");

            migrationBuilder.RenameIndex(
                name: "IX_FiscalPeriods_TenantId_StartDate_EndDate",
                table: "FiscalPeriods",
                newName: "IX_FiscalPeriods_CompanyId_StartDate_EndDate");

            migrationBuilder.RenameIndex(
                name: "IX_FiscalPeriods_TenantId_Status",
                table: "FiscalPeriods",
                newName: "IX_FiscalPeriods_CompanyId_Status");

            migrationBuilder.RenameIndex(
                name: "IX_SecurityAuditEvents_TenantId_OccurredAtUtc",
                table: "SecurityAuditEvents",
                newName: "IX_SecurityAuditEvents_CompanyId_OccurredAtUtc");

            migrationBuilder.RenameIndex(
                name: "IX_UserCompanyMemberships_RoleId_TenantId",
                table: "UserCompanyMemberships",
                newName: "IX_UserCompanyMemberships_RoleId_CompanyId");

            migrationBuilder.RenameIndex(
                name: "IX_UserCompanyMemberships_TenantId_IsActive",
                table: "UserCompanyMemberships",
                newName: "IX_UserCompanyMemberships_CompanyId_IsActive");

            migrationBuilder.RenameIndex(
                name: "IX_UserCompanyMemberships_UserId_TenantId",
                table: "UserCompanyMemberships",
                newName: "IX_UserCompanyMemberships_UserId_CompanyId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameIndex(
                name: "IX_UserCompanyMemberships_UserId_CompanyId",
                table: "UserCompanyMemberships",
                newName: "IX_UserCompanyMemberships_UserId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_UserCompanyMemberships_CompanyId_IsActive",
                table: "UserCompanyMemberships",
                newName: "IX_UserCompanyMemberships_TenantId_IsActive");

            migrationBuilder.RenameIndex(
                name: "IX_UserCompanyMemberships_RoleId_CompanyId",
                table: "UserCompanyMemberships",
                newName: "IX_UserCompanyMemberships_RoleId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_SecurityAuditEvents_CompanyId_OccurredAtUtc",
                table: "SecurityAuditEvents",
                newName: "IX_SecurityAuditEvents_TenantId_OccurredAtUtc");

            migrationBuilder.RenameIndex(
                name: "IX_FiscalPeriods_CompanyId_Status",
                table: "FiscalPeriods",
                newName: "IX_FiscalPeriods_TenantId_Status");

            migrationBuilder.RenameIndex(
                name: "IX_FiscalPeriods_CompanyId_StartDate_EndDate",
                table: "FiscalPeriods",
                newName: "IX_FiscalPeriods_TenantId_StartDate_EndDate");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyRoles_CompanyId_Code",
                table: "CompanyRoles",
                newName: "IX_CompanyRoles_TenantId_Code");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyPositions_CompanyId_Code",
                table: "CompanyPositions",
                newName: "IX_CompanyPositions_TenantId_Code");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyOrganizationalUnits_CompanyId_ParentUnitId",
                table: "CompanyOrganizationalUnits",
                newName: "IX_CompanyOrganizationalUnits_TenantId_ParentUnitId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyOrganizationalUnits_CompanyId_Code",
                table: "CompanyOrganizationalUnits",
                newName: "IX_CompanyOrganizationalUnits_TenantId_Code");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyOrganizationalUnits_ParentUnitId_CompanyId",
                table: "CompanyOrganizationalUnits",
                newName: "IX_CompanyOrganizationalUnits_ParentUnitId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyMembershipRequests_UserId_DestinationCompanyId",
                table: "CompanyMembershipRequests",
                newName: "IX_CompanyMembershipRequests_UserId_DestinationTenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyMembershipRequests_DestinationCompanyId_Status_RequestedAtUtc",
                table: "CompanyMembershipRequests",
                newName: "IX_CompanyMembershipRequests_DestinationTenantId_Status_RequestedAtUtc");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyMembershipRequests_ApprovedRoleId_DestinationCompanyId",
                table: "CompanyMembershipRequests",
                newName: "IX_CompanyMembershipRequests_ApprovedRoleId_DestinationTenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployees_UserCompanyMembershipId_CompanyId",
                table: "CompanyEmployees",
                newName: "IX_CompanyEmployees_UserCompanyMembershipId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployees_CompanyId_EmployeeNumber",
                table: "CompanyEmployees",
                newName: "IX_CompanyEmployees_TenantId_EmployeeNumber");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeePhotos_CompanyId",
                table: "CompanyEmployeePhotos",
                newName: "IX_CompanyEmployeePhotos_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeePhotos_EmployeeId_CompanyId",
                table: "CompanyEmployeePhotos",
                newName: "IX_CompanyEmployeePhotos_EmployeeId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_CompanyId_PositionId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_TenantId_PositionId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_CompanyId_OrganizationalUnitId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_TenantId_OrganizationalUnitId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_CompanyId_EmployeeId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_TenantId_EmployeeId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_PositionId_CompanyId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_PositionId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_OrganizationalUnitId_CompanyId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_OrganizationalUnitId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_ManagerEmployeeId_CompanyId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_ManagerEmployeeId_TenantId");

            migrationBuilder.RenameIndex(
                name: "IX_CompanyEmployeeAssignments_EmployeeId_CompanyId",
                table: "CompanyEmployeeAssignments",
                newName: "IX_CompanyEmployeeAssignments_EmployeeId_TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "UserCompanyMemberships",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "SecurityAuditEvents",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "FiscalPeriods",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "CompanyRoles",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "CompanyPositions",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "CompanyOrganizationalUnits",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "DestinationCompanyId",
                table: "CompanyMembershipRequests",
                newName: "DestinationTenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "CompanyEmployees",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "CompanyEmployeePhotos",
                newName: "TenantId");

            migrationBuilder.RenameColumn(
                name: "CompanyId",
                table: "CompanyEmployeeAssignments",
                newName: "TenantId");
        }
    }
}
