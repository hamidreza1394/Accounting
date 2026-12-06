namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Commercial license plan applied by the license form and the license API: the initial
/// <c>maxCompanies</c>/<c>maxUsers</c> values come from the plan, and the API validates the
/// submitted company limit against the plan ceiling. Plans are configuration (Options pattern,
/// section <c>Licensing</c>), never hard-coded operational values in request handlers.
/// </summary>
public sealed class VendorLicensePlan
{
    public string Code { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>Initial company limit pre-filled by the form and recorded as the audit "from" value.</summary>
    public int DefaultMaxCompanies { get; set; }
    /// <summary>Server-enforced ceiling for <c>maxCompanies</c> under this plan.</summary>
    public int MaxCompaniesCeiling { get; set; }
    /// <summary>Initial per-company user limit pre-filled when an operator adds a company.</summary>
    public int DefaultMaxUsers { get; set; }
    /// <summary>Form-level ceiling hint for per-company user limits; the contract ceiling stays authoritative.</summary>
    public int MaxUsersCeiling { get; set; }
}

/// <summary>Configuration binding target for the <c>Licensing</c> section.</summary>
public sealed class VendorLicensingOptions
{
    public const string SectionName = "Licensing";

    public string DefaultPlanCode { get; set; } = VendorLicensePlanCodes.Standard;

    /// <summary>
    /// Seed plans for a fresh deployment; operators override them through configuration
    /// (<c>FARANO_VENDOR_Licensing__*</c>). The values are documented defaults pending the
    /// owner's commercial confirmation (see the Phase 1 handoff).
    /// </summary>
    public List<VendorLicensePlan> Plans { get; set; } =
    [
        new()
        {
            Code = VendorLicensePlanCodes.Standard,
            Label = "پایه",
            DefaultMaxCompanies = 1,
            MaxCompaniesCeiling = 100,
            DefaultMaxUsers = 10,
            MaxUsersCeiling = 1_000_000,
        },
        new()
        {
            Code = VendorLicensePlanCodes.Professional,
            Label = "حرفه‌ای",
            DefaultMaxCompanies = 3,
            MaxCompaniesCeiling = 500,
            DefaultMaxUsers = 25,
            MaxUsersCeiling = 1_000_000,
        },
    ];

    public VendorLicensePlan? FindPlan(string? planCode)
    {
        var code = string.IsNullOrWhiteSpace(planCode) ? DefaultPlanCode : planCode.Trim();
        return Plans.FirstOrDefault(plan => string.Equals(plan.Code, code, StringComparison.Ordinal));
    }

    public VendorLicensePlan DefaultPlan() =>
        FindPlan(null) ?? Plans.FirstOrDefault()
        ?? throw new InvalidOperationException("No license plan is configured for the Vendor control plane.");
}

/// <summary>Stable plan codes referenced by configuration and API payloads.</summary>
public static class VendorLicensePlanCodes
{
    public const string Standard = "standard";
    public const string Professional = "professional";
}
