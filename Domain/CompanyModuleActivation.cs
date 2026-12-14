namespace Domain;

/// <summary>
/// Canonical provenance of a <see cref="CompanyModuleActivation"/> state transition.
/// </summary>
public static class CompanyModuleActivationSources
{
	public const string Provisioning = "Provisioning";
	public const string Administration = "Administration";

	public static bool IsValid(string? source) =>
		source is Provisioning or Administration;
}

/// <summary>
/// Stable, server-owned commercial subsystem codes eligible for per-company activation.
/// Must stay in 1:1 ordinal parity with <c>Faranou.Licensing.Contracts.LicenseSubsystemCodes</c>;
/// verified by unit tests so <c>Domain</c> keeps zero project dependency on licensing assemblies.
/// </summary>
public static class CompanyModuleSubsystems
{
	public const string Finance = "finance";
	public const string Sales = "sales";
	public const string Inventory = "inventory";
	public const string Treasury = "treasury";
	public const string TradeImport = "TRADE_IMPORT";

	public static IReadOnlyList<string> All { get; } =
	[
		Finance,
		Inventory,
		Sales,
		TradeImport,
		Treasury,
	];

	public static bool IsAllowed(string? subsystemCode) =>
		subsystemCode is Finance or Sales or Inventory or Treasury or TradeImport;
}

/// <summary>
/// Pure domain validation failure codes for <see cref="CompanyModuleActivation"/>.
/// </summary>
public enum CompanyModuleActivationRuleViolation
{
	None = 0,
	InvalidCompanyId = 1,
	InvalidTenantId = 2,
	InvalidSubsystemCode = 3,
	InvalidSource = 4,
	InvalidUpdatedByUserId = 5,
	InvalidTimestamps = 6,
	InvalidChangeReason = 7,
}

/// <summary>
/// Pure, fail-closed domain invariants for <see cref="CompanyModuleActivation"/>.
/// </summary>
public static class CompanyModuleActivationRules
{
	public const int MaxSubsystemCodeLength = 64;
	public const int MaxSourceLength = 32;
	public const int MaxChangeReasonLength = 500;

	public static CompanyModuleActivationRuleViolation Validate(
		Guid companyId,
		Guid? tenantId,
		string? subsystemCode,
		string? source,
		DateTime createdAtUtc,
		DateTime updatedAtUtc,
		Guid? updatedByUserId,
		string? changeReason)
	{
		if (companyId == Guid.Empty)
		{
			return CompanyModuleActivationRuleViolation.InvalidCompanyId;
		}

		if (tenantId == Guid.Empty)
		{
			return CompanyModuleActivationRuleViolation.InvalidTenantId;
		}

		if (!CompanyModuleSubsystems.IsAllowed(subsystemCode))
		{
			return CompanyModuleActivationRuleViolation.InvalidSubsystemCode;
		}

		if (!CompanyModuleActivationSources.IsValid(source))
		{
			return CompanyModuleActivationRuleViolation.InvalidSource;
		}

		if (updatedByUserId == Guid.Empty)
		{
			return CompanyModuleActivationRuleViolation.InvalidUpdatedByUserId;
		}

		if (updatedAtUtc < createdAtUtc)
		{
			return CompanyModuleActivationRuleViolation.InvalidTimestamps;
		}

		if (changeReason is not null &&
			(changeReason.Length > MaxChangeReasonLength || changeReason.Any(char.IsControl)))
		{
			return CompanyModuleActivationRuleViolation.InvalidChangeReason;
		}

		return CompanyModuleActivationRuleViolation.None;
	}
}

/// <summary>
/// Persistent per-company administrative activation state of a commercial subsystem (D-059, D-074, D-087).
/// Enabling a module here never overrides or substitutes for the signed license entitlement:
/// runtime access requires BOTH valid license entitlement AND an enabled per-company activation,
/// in addition to active company membership and operational role permissions (fail-closed).
/// </summary>
public sealed class CompanyModuleActivation : Seedwork.Entity
{
	public Guid? TenantId { get; set; }
	public Guid CompanyId { get; set; }
	public Company Company { get; set; } = null!;
	public string SubsystemCode { get; set; } = string.Empty;
	public bool IsEnabled { get; set; }
	public string Source { get; set; } = CompanyModuleActivationSources.Administration;
	public DateTime CreatedAtUtc { get; set; }
	public DateTime UpdatedAtUtc { get; set; }
	public Guid? UpdatedByUserId { get; set; }
	public string? ChangeReason { get; set; }
	public byte[] RowVersion { get; set; } = [];
}
