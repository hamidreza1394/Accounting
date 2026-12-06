namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Versioned server-side permission identifiers for Vendor management operations.
/// Permission identifiers are API/security contracts, not UI labels or role names.
/// </summary>
public static class VendorPermissionCatalog
{
    public const int Version = 1;
    public const string ClaimType = "vendor:permission:v1";
    public const string PolicyPrefix = "VendorPermission:v1:";

    public const string CustomersRead = "vendor.customers.read";
    public const string CustomersManage = "vendor.customers.manage";
    public const string InstallationsRead = "vendor.installations.read";
    public const string InstallationsManage = "vendor.installations.manage";
    public const string ContractsRead = "vendor.contracts.read";
    public const string ContractsManage = "vendor.contracts.manage";
    public const string LicensesRead = "vendor.licenses.read";
    public const string LicensesManage = "vendor.licenses.manage";
    public const string LicensesIssue = "vendor.licenses.issue";

    /// <summary>
    /// Separate permission for changing a license's plan limits (company capacity and user limit).
    /// Editing the rest of a draft stays under <see cref="LicensesManage"/>; a limit change additionally
    /// needs this code and a mandatory change reason (both enforced server-side).
    /// </summary>
    public const string LicensesLimitsManage = "vendor.licenses.limits.manage";
    public const string PaymentsRead = "vendor.payments.read";
    public const string PaymentsManage = "vendor.payments.manage";
    public const string PaymentsVerify = "vendor.payments.verify";
    public const string AdministratorsManage = "vendor.administrators.manage";
    public const string AuditRead = "vendor.audit.read";
    public const string ApprovalsRead = "vendor.approvals.read";
    public const string ApprovalsRequest = "vendor.approvals.request";
    public const string ApprovalsReview = "vendor.approvals.review";
    public const string OperationalCommandsRead = "vendor.operational-commands.read";
    public const string OperationalCommandsIssue = "vendor.operational-commands.issue";

    private static readonly HashSet<string> Permissions = new(StringComparer.Ordinal)
    {
        CustomersRead,
        CustomersManage,
        InstallationsRead,
        InstallationsManage,
        ContractsRead,
        ContractsManage,
        LicensesRead,
        LicensesManage,
        LicensesIssue,
        LicensesLimitsManage,
        PaymentsRead,
        PaymentsManage,
        PaymentsVerify,
        AdministratorsManage,
        AuditRead,
        ApprovalsRead,
        ApprovalsRequest,
        ApprovalsReview,
        OperationalCommandsRead,
        OperationalCommandsIssue
    };

    public static IReadOnlyCollection<string> All { get; } =
        Array.AsReadOnly(Permissions.Order(StringComparer.Ordinal).ToArray());

    public static bool Contains(string permission) =>
        !string.IsNullOrWhiteSpace(permission) && Permissions.Contains(permission);

    public static string PolicyFor(string permission)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(permission);
        return PolicyPrefix + permission;
    }
}
