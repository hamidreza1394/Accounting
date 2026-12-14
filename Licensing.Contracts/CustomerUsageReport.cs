using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Technical environment facts of one installation. It carries no personal data, no accounting
/// data, and no secret. IP/MAC are deliberately absent: they are not stable installation identity.
/// </summary>
public sealed record CustomerEnvironmentSnapshot(
	string HardwareFingerprintSha256,
	string? SystemType,
	string? Cpu,
	int? MemoryGigabytes,
	string? Storage,
	string? OperatingSystem,
	string? DotNetRuntime,
	string? DatabaseSchemaVersion,
	string? LicensingContractsVersion,
	string? ProtocolVersion,
	string? ServiceState);

/// <summary>Usage facts for one licensed company inside the installation.</summary>
public sealed record CustomerCompanyUsage(
	string CompanyReference,
	int ActiveUsers,
	int MaxUsers,
	int ActiveSessions,
	int? MaxConcurrentSessions,
	IReadOnlyList<string> Modules);

/// <summary>
/// Versioned, signed usage and environment report produced by a customer installation.
/// The Vendor never reads the customer database; this report is the only usage source.
/// Absence of a fresh report must never be treated as zero usage.
/// </summary>
public sealed record CustomerUsageReport(
	int SchemaVersion,
	string ReportId,
	int Sequence,
	string CustomerReference,
	string InstallationId,
	DateTimeOffset GeneratedAtUtc,
	string ProductVersion,
	string DeploymentMode,
	string ConnectionMode,
	string LicenseStatus,
	string InstallationState,
	string? LicenseId,
	int? LicenseSequence,
	int? MaxConcurrentSessions,
	IReadOnlyList<CustomerCompanyUsage> Companies,
	CustomerEnvironmentSnapshot? Environment,
	DateTimeOffset? PreviousReportAtUtc);

/// <summary>
/// Signed usage report envelope. KeyId is a lookup hint only; the Vendor must resolve it against
/// an independently configured trusted customer key set.
/// </summary>
public sealed record CustomerUsageReportEnvelope(
	int FormatVersion,
	string KeyId,
	string Algorithm,
	string ReportJson,
	string SignatureBase64);

/// <summary>Canonical v1 representation and strict verifier for signed customer usage reports.</summary>
public static class CustomerUsageReportValidator
{
	public const int CurrentSchemaVersion = 1;
	public const int CurrentFormatVersion = 1;
	public const int MaxReportJsonChars = 64 * 1024;
	public const int ClockSkewMinutes = 2;
	public const int MaxTextChars = 200;
	public const int MaxMemoryGigabytes = 65_536;

	public const string DeploymentCloud = "cloud";
	public const string DeploymentDedicated = "dedicated";
	public const string ConnectionOnline = "online";
	public const string ConnectionOffline = "offline";

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
	};

	/// <summary>Stable UTF-8 JSON used as the exact signature input.</summary>
	public static string Serialize(CustomerUsageReport report)
	{
		ArgumentNullException.ThrowIfNull(report);
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteNumber("schemaVersion", report.SchemaVersion);
			writer.WriteString("reportId", report.ReportId);
			writer.WriteNumber("sequence", report.Sequence);
			writer.WriteString("customerReference", report.CustomerReference);
			writer.WriteString("installationId", report.InstallationId);
			writer.WriteString("generatedAtUtc", report.GeneratedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
			writer.WriteString("productVersion", report.ProductVersion);
			writer.WriteString("deploymentMode", report.DeploymentMode);
			writer.WriteString("connectionMode", report.ConnectionMode);
			writer.WriteString("licenseStatus", report.LicenseStatus);
			writer.WriteString("installationState", report.InstallationState);
			writer.WriteString("licenseId", report.LicenseId);
			if (report.LicenseSequence is { } licenseSequence)
				writer.WriteNumber("licenseSequence", licenseSequence);
			else
				writer.WriteNull("licenseSequence");
			if (report.MaxConcurrentSessions is { } maxConcurrentSessions)
				writer.WriteNumber("maxConcurrentSessions", maxConcurrentSessions);
			else
				writer.WriteNull("maxConcurrentSessions");

			writer.WritePropertyName("companies");
			writer.WriteStartArray();
			foreach (var company in (report.Companies ?? Array.Empty<CustomerCompanyUsage>())
				.OrderBy(item => item?.CompanyReference, StringComparer.Ordinal))
			{
				WriteCompany(writer, company);
			}
			writer.WriteEndArray();

			if (report.Environment is { } environment)
			{
				writer.WritePropertyName("environment");
				writer.WriteStartObject();
				writer.WriteString("hardwareFingerprintSha256", environment.HardwareFingerprintSha256);
				writer.WriteString("systemType", environment.SystemType);
				writer.WriteString("cpu", environment.Cpu);
				if (environment.MemoryGigabytes is { } memoryGigabytes)
					writer.WriteNumber("memoryGigabytes", memoryGigabytes);
				else
					writer.WriteNull("memoryGigabytes");
				writer.WriteString("storage", environment.Storage);
				writer.WriteString("operatingSystem", environment.OperatingSystem);
				writer.WriteString("dotNetRuntime", environment.DotNetRuntime);
				writer.WriteString("databaseSchemaVersion", environment.DatabaseSchemaVersion);
				writer.WriteString("licensingContractsVersion", environment.LicensingContractsVersion);
				writer.WriteString("protocolVersion", environment.ProtocolVersion);
				writer.WriteString("serviceState", environment.ServiceState);
				writer.WriteEndObject();
			}
			else
			{
				writer.WriteNull("environment");
			}

			writer.WriteString("previousReportAtUtc", report.PreviousReportAtUtc?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	/// <summary>Lowercase SHA-256 hex of the exact canonical report bytes (storage/deduplication key).</summary>
	public static string ComputeReportSha256(string reportJson) =>
		SignedMessageValidation.ComputeSha256Hex(reportJson);

	/// <summary>
	/// Verifies the exact bounded UTF-8 bytes before parsing, then applies schema, canonical-form
	/// and time rules. Staleness and sequence policy remain a Vendor decision.
	/// </summary>
	public static bool TryValidateAndVerify(
		CustomerUsageReportEnvelope? envelope,
		ReadOnlySpan<byte> trustedPublicKeySubjectPublicKeyInfo,
		DateTimeOffset nowUtc,
		out CustomerUsageReport? report,
		out string errorCode)
	{
		report = null;
		errorCode = "usage_report_invalid";

		if (envelope is null ||
			!SignedMessageValidation.HasValidEnvelopeShape(
				envelope.FormatVersion,
				CurrentFormatVersion,
				envelope.KeyId,
				envelope.Algorithm,
				envelope.ReportJson,
				MaxReportJsonChars,
				envelope.SignatureBase64))
		{
			errorCode = "usage_report_envelope_invalid";
			return false;
		}

		if (!SignedMessageValidation.TryVerifySignature(
				envelope.ReportJson,
				envelope.SignatureBase64,
				trustedPublicKeySubjectPublicKeyInfo,
				out var signatureError))
		{
			errorCode = signatureError == "trusted_key_invalid"
				? "usage_report_trusted_key_invalid"
				: "usage_report_signature_invalid";
			return false;
		}

		if (!TryValidateReport(envelope.ReportJson, nowUtc, out report, out errorCode))
			return false;

		errorCode = string.Empty;
		return true;
	}

	/// <summary>Validates the canonical report independently of a signature.</summary>
	public static bool TryValidateReport(
		string? reportJson,
		DateTimeOffset nowUtc,
		out CustomerUsageReport? report,
		out string errorCode)
	{
		report = null;
		errorCode = "usage_report_payload_invalid";

		if (string.IsNullOrEmpty(reportJson) || reportJson.Length > MaxReportJsonChars)
			return false;

		try
		{
			report = JsonSerializer.Deserialize<CustomerUsageReport>(reportJson, JsonOptions);
		}
		catch (JsonException)
		{
			return false;
		}

		if (report is null || !HasValidReport(report, nowUtc))
		{
			report = null;
			return false;
		}

		string canonicalJson;
		try
		{
			canonicalJson = Serialize(report);
		}
		catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
		{
			report = null;
			return false;
		}

		if (!string.Equals(canonicalJson, reportJson, StringComparison.Ordinal))
		{
			report = null;
			errorCode = "usage_report_payload_noncanonical";
			return false;
		}

		errorCode = string.Empty;
		return true;
	}

	private static void WriteCompany(Utf8JsonWriter writer, CustomerCompanyUsage? company)
	{
		if (company is null)
		{
			writer.WriteNullValue();
			return;
		}

		writer.WriteStartObject();
		writer.WriteString("companyReference", company.CompanyReference);
		writer.WriteNumber("activeUsers", company.ActiveUsers);
		writer.WriteNumber("maxUsers", company.MaxUsers);
		writer.WriteNumber("activeSessions", company.ActiveSessions);
		if (company.MaxConcurrentSessions is { } maxConcurrentSessions)
			writer.WriteNumber("maxConcurrentSessions", maxConcurrentSessions);
		else
			writer.WriteNull("maxConcurrentSessions");
		writer.WritePropertyName("modules");
		writer.WriteStartArray();
		foreach (var module in (company.Modules ?? Array.Empty<string>()).Order(StringComparer.Ordinal))
			writer.WriteStringValue(module);
		writer.WriteEndArray();
		writer.WriteEndObject();
	}

	private static bool HasValidReport(CustomerUsageReport report, DateTimeOffset nowUtc)
	{
		var now = nowUtc.ToUniversalTime();
		if (report.SchemaVersion != CurrentSchemaVersion ||
			!SignedMessageValidation.IsCanonicalGuid(report.ReportId) ||
			report.Sequence < 1 ||
			!SignedMessageValidation.IsBoundedText(report.CustomerReference, 1, 128) ||
			!SignedMessageValidation.IsBoundedText(report.InstallationId, 1, 128) ||
			report.GeneratedAtUtc == default ||
			report.GeneratedAtUtc.Offset != TimeSpan.Zero ||
			(report.GeneratedAtUtc - now).TotalMinutes > ClockSkewMinutes ||
			!SignedMessageValidation.IsBoundedText(report.ProductVersion, 1, 64) ||
			report.DeploymentMode is not (DeploymentCloud or DeploymentDedicated) ||
			report.ConnectionMode is not (ConnectionOnline or ConnectionOffline) ||
			!IsKnownLicenseStatus(report.LicenseStatus) ||
			!CustomerInstallationStates.IsKnown(report.InstallationState) ||
			(report.MaxConcurrentSessions ?? 0) < 0 ||
			report.Companies is null ||
			report.Companies.Count > LicenseInputLimits.MaxCompanyEntitlementCount)
		{
			return false;
		}

		var hasLicenseId = report.LicenseId is not null;
		var hasLicenseSequence = report.LicenseSequence is not null;
		if (hasLicenseId != hasLicenseSequence)
			return false;
		if (hasLicenseId &&
			(!StructuralValidation.IsValidLicenseId(report.LicenseId) || (report.LicenseSequence ?? 0) < 1))
		{
			return false;
		}

		if (report.PreviousReportAtUtc is { } previous &&
			(previous.Offset != TimeSpan.Zero || previous > report.GeneratedAtUtc))
		{
			return false;
		}

		var seenCompanies = new HashSet<string>(StringComparer.Ordinal);
		foreach (var company in report.Companies)
		{
			if (company is null ||
				!StructuralValidation.IsValidCompanyReference(company.CompanyReference) ||
				!seenCompanies.Add(company.CompanyReference) ||
				company.ActiveUsers < 0 ||
				company.MaxUsers < 0 ||
				company.ActiveSessions < 0 ||
				(company.MaxConcurrentSessions ?? 0) < 0 ||
				company.Modules is null ||
				company.Modules.Count > LicenseInputLimits.MaxSubsystemCount ||
				company.Modules.Any(module => module is null || !LicenseSubsystemCodes.IsAllowedCompanyModule(module)) ||
				company.Modules.Distinct(StringComparer.Ordinal).Count() != company.Modules.Count)
			{
				return false;
			}
		}

		return report.Environment is null || HasValidEnvironment(report.Environment);
	}

	private static bool HasValidEnvironment(CustomerEnvironmentSnapshot environment) =>
		SignedMessageValidation.IsSha256Hex(environment.HardwareFingerprintSha256) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.SystemType, MaxTextChars) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.Cpu, MaxTextChars) &&
		(environment.MemoryGigabytes is null ||
			((environment.MemoryGigabytes ?? 0) >= 1 && (environment.MemoryGigabytes ?? 0) <= MaxMemoryGigabytes)) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.Storage, MaxTextChars) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.OperatingSystem, MaxTextChars) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.DotNetRuntime, MaxTextChars) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.DatabaseSchemaVersion, MaxTextChars) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.LicensingContractsVersion, MaxTextChars) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.ProtocolVersion, MaxTextChars) &&
		SignedMessageValidation.IsOptionalEnvironmentText(environment.ServiceState, MaxTextChars);

	private static bool IsKnownLicenseStatus(string? status) =>
		status is "missing" or "valid" or "expiringSoon" or "grace" or "restricted" or "invalid";
}
