namespace Faranou.Licensing.Contracts;

/// <summary>
/// Rights for one opaque company reference inside a single Installation license.
/// CompanyReference is not a company name, tax number, or accounting datum.
/// </summary>
public sealed record CompanyLicenseEntitlement(
	string? CompanyReference,
	IReadOnlyList<string>? Modules,
	int MaxUsers,
	IReadOnlyList<LicenseFeatureEntitlement?>? Features)
{
	/// <summary>Payload v3 only: opaque reference of the single Subject this company is allocated from.</summary>
	public string? SubjectReference { get; init; }
}

/// <summary>
/// Payload v3 only (OD-34 contract, PR-1): rights of one opaque accounting scope of an Individual (real-person)
/// Subject, so that person can be licensed without any Company (B10). Same shape as
/// <see cref="CompanyLicenseEntitlement"/> (modules, seats, features; terms stay on the Subject) but keyed by
/// <c>scopeReference</c>. ScopeReference is Vendor-generated and opaque, same charset/limits as CompanyReference.
/// This is contract only: nothing at Runtime creates or enforces an AccountingScope yet.
/// </summary>
public sealed record ScopeLicenseEntitlement(
	string? ScopeReference,
	string? SubjectReference,
	string? ScopeKind,
	IReadOnlyList<string>? Modules,
	int MaxUsers,
	IReadOnlyList<LicenseFeatureEntitlement?>? Features);

/// <summary>
/// Exactly one value field must match Type: enabled → Enabled, max_count → MaxCount,
/// enum → EnumValue.
/// </summary>
public sealed record LicenseFeatureEntitlement(
	string? Code,
	string? Type,
	bool? Enabled = null,
	int? MaxCount = null,
	string? EnumValue = null);
