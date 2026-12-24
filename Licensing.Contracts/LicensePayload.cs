namespace Faranou.Licensing.Contracts;

/// <summary>
/// Canonical signed payload. Payload v1 remains byte-compatible; v2 adds company-scoped
/// module/feature/seat entitlements and independent support/update dates.
/// </summary>
public sealed record LicensePayload(
	int FormatVersion,
	string LicenseId,
	string InstallationId,
	string ProductCode,
	string LicenseKind,
	DateTimeOffset IssuedAtUtc,
	DateTimeOffset? NotBeforeUtc,
	DateTimeOffset? ExpiresAtUtc,
	int GraceDays,
	int Sequence,
	LicenseLimits Limits)
{
	public const int LegacyFormatVersion = 1;
	public const int CurrentFormatVersion = 2;

	/// <summary>
	/// Subject-entitlement contract (D-137). Parsed by <see cref="CanonicalJson"/> and validated only by an
	/// explicit <see cref="LicensePayloadV3Validation.ValidatePayloadV3"/> call. It is intentionally NOT
	/// accepted by <see cref="IsSupportedFormatVersion"/> (v1/v2 contract check), so every path rejects it
	/// (fail-closed) unless the Customer host explicitly enables it through
	/// <see cref="SubjectEntitlementEnforcementPolicy"/> (<c>Licensing:SubjectEntitlementEnforcement:Enabled</c>,
	/// default off), which only <see cref="LicenseEnvelopeValidator"/> honours.
	/// </summary>
	public const int SubjectEntitlementFormatVersion = 3;

	public static bool IsSupportedFormatVersion(int version)
		=> version is LegacyFormatVersion or CurrentFormatVersion;

	/// <summary>Null is invalid in v2; an empty list explicitly grants no company entitlements.</summary>
	public IReadOnlyList<CompanyLicenseEntitlement?>? CompanyEntitlements { get; init; }

	/// <summary>Independent support end date; it does not expire a perpetual license.</summary>
	public DateTimeOffset? SupportUntilUtc { get; init; }

	/// <summary>Independent update entitlement end date; it does not expire a perpetual license.</summary>
	public DateTimeOffset? UpdatesUntilUtc { get; init; }

	/// <summary>
	/// <c>dedicated</c> or <c>cloud</c> (see <see cref="LicenseDeploymentModels"/>). Required in v3, optional in
	/// v2 (omitted from the canonical form when null), absent from v1.
	/// </summary>
	public string? DeploymentModel { get; init; }

	/// <summary>Payload v3 only. Null means the member was absent; an empty list is a valid explicit value.</summary>
	public IReadOnlyList<LicenseSubjectEntitlement?>? Subjects { get; init; }

	/// <summary>
	/// Payload v3 only: optional allocations to accounting scopes of Individual Subjects (no Company needed).
	/// Null means the member was absent (it is then omitted from the canonical form); an empty list is a valid
	/// explicit value. Scopes are not Companies and are never counted in <c>limits.maxCompanies</c>.
	/// </summary>
	public IReadOnlyList<ScopeLicenseEntitlement?>? ScopeEntitlements { get; init; }

	/// <summary>
	/// Payload v3 only, installation level (D-133): optional concurrent-session ceiling. It is accepted
	/// structurally so one Envelope is never rejected by a Customer that knows only part of v3; it is NOT enforced
	/// and no session-cap policy is decided (D-133 behaviour stays <c>NeedsApproval</c> / <c>NotImplemented</c>).
	/// Null means the member was absent.
	/// </summary>
	public int? MaxConcurrentSessions { get; init; }

	public const string KindPerpetual = "perpetual";
	public const string KindTerm = "term";
	public const int MaxGraceDaysCeiling = 90;
	public const int DefaultGraceDays = 30;
}
