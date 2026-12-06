namespace Faranou.Licensing.Contracts;

/// <summary>
/// Stable subsystem identifiers. Payload v1 retains its installation-wide allowlist; payload v2
/// uses company-scoped modules and additionally recognizes the approved Trade code.
/// </summary>
/// <remarks>
/// Subsystem vocabulary (owner decision, 2026-12-06): the commercial Accounting subsystem is
/// <see cref="Accounting"/> (<c>accounting</c>) and Payroll is <see cref="Payroll"/>
/// (<c>payroll</c>). The historic <see cref="Finance"/> code (<c>finance</c>) stays accepted
/// server-side as a read-only legacy alias so stored metadata and already-signed payloads keep
/// verifying; it is never offered for new selections and existing rows are backfilled to
/// <see cref="Accounting"/> by the accompanying migration. Trade remains the company-scoped
/// module code <see cref="TradeImport"/> per the current gates (D-094); it is not an
/// installation-wide package code.
/// </remarks>
public static class LicenseSubsystemCodes
{
	public const string Accounting = "accounting";

	/// <summary>Legacy alias of <see cref="Accounting"/>; accepted for verification, never offered to new input.</summary>
	public const string Finance = "finance";

	public const string Sales = "sales";
	public const string Inventory = "inventory";
	public const string Treasury = "treasury";
	public const string Payroll = "payroll";
	public const string TradeImport = "TRADE_IMPORT";

	/// <summary>Codes a payload v1 (installation-wide) allowlist may contain, including the legacy alias.</summary>
	public static bool IsAllowed(string? code)
		=> code is Finance or Accounting or Sales or Inventory or Treasury or Payroll;

	public static bool IsAllowedCompanyModule(string? code)
		=> IsAllowed(code) || string.Equals(code, TradeImport, StringComparison.Ordinal);

	/// <summary>
	/// Canonicalizes a stored or submitted code: the legacy <c>finance</c> alias maps to
	/// <see cref="Accounting"/>; everything else is returned unchanged. Unknown codes are returned as-is
	/// so callers can reject them with their own error contract.
	/// </summary>
	public static string Canonicalize(string? code) =>
		string.Equals(code, Finance, StringComparison.Ordinal) ? Accounting : code ?? string.Empty;
}
