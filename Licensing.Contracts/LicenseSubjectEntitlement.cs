namespace Faranou.Licensing.Contracts;

public static class LicenseDeploymentModels
{
	public const string Dedicated = "dedicated";
	public const string Cloud = "cloud";

	public static bool IsValid(string? value) => value is Dedicated or Cloud;
}

public static class LicenseSubjectKinds
{
	public const string Individual = "individual";
	public const string Legal = "legal";

	public static bool IsValid(string? value) => value is Individual or Legal;
}

public static class LicenseScopeKinds
{
	public const string Individual = "individual";

	public static bool IsValid(string? value) => value is Individual;
}

/// <summary>
/// A JSON date member that distinguishes "property absent" from "explicit null" from a value.
/// The default value is <see cref="Absent"/>. Dedicated terms need this: <c>supportUntilUtc: null</c>
/// is valid while an absent property is not, and <c>accessUntilUtc</c> must be absent (even null is forbidden).
/// </summary>
public readonly record struct LicenseOptionalDate(bool IsPresent, DateTimeOffset? Value)
{
	public static LicenseOptionalDate Absent => default;
	public static LicenseOptionalDate Null => new(true, null);
	public static LicenseOptionalDate At(DateTimeOffset value) => new(true, value);
}

/// <summary>Independent period of one purchased module of a Subject.</summary>
public sealed record LicenseModuleTerm(string? Code)
{
	/// <summary>Cloud: required. Dedicated: must be absent.</summary>
	public LicenseOptionalDate AccessUntil { get; init; }

	/// <summary>Dedicated: property required (null allowed). Cloud: optional, must equal accessUntilUtc when present.</summary>
	public LicenseOptionalDate SupportUntil { get; init; }

	/// <summary>Same presence rules as <see cref="SupportUntil"/>.</summary>
	public LicenseOptionalDate UpdatesUntil { get; init; }
}

/// <summary>
/// The purchased right of one License Subject (payload v3). Company entitlements only allocate a subset of it.
/// </summary>
public sealed record LicenseSubjectEntitlement(
	string? SubjectReference,
	string? SubjectKind,
	IReadOnlyList<string>? Modules,
	IReadOnlyList<LicenseModuleTerm?>? ModuleTerms,
	IReadOnlyList<LicenseFeatureEntitlement?>? Features);
