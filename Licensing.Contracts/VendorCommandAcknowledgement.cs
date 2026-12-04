using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Signed outcome returned by a customer installation after it processed an operational command.
/// It contains identifiers and an outcome only, never credentials or customer accounting data.
/// </summary>
public sealed record VendorCommandAcknowledgement(
	int SchemaVersion,
	string CommandId,
	int CommandSequence,
	string CommandNonce,
	string CommandPayloadSha256,
	string CustomerReference,
	string InstallationId,
	string Result,
	DateTimeOffset ProcessedAtUtc,
	string? ErrorCode);

/// <summary>
/// Schema v2 signed operational receipt returned by a customer installation after processing an
/// operational command (D-131). Adds unique AcknowledgementId, resolved TenantId, optional
/// LicenseId/CompanyReference, Action, and real processing timing metrics while preserving full
/// backward compatibility with v1 receipts.
/// </summary>
public sealed record VendorCommandAcknowledgementV2(
	int SchemaVersion,
	string AcknowledgementId,
	string CommandId,
	string? TenantId,
	string CustomerReference,
	string InstallationId,
	string? LicenseId,
	string? CompanyReference,
	string Action,
	int Sequence,
	string CommandNonce,
	string CommandHash,
	string Result,
	DateTimeOffset ProcessingStartedAtUtc,
	DateTimeOffset ProcessingCompletedAtUtc,
	long ProcessingMilliseconds,
	string? ErrorCode);

/// <summary>
/// Unified verified acknowledgement outcome returned by <see cref="VendorCommandAcknowledgementValidator.TryValidateAndVerifyAnyVersion"/>
/// for both v1 and v2 receipts so Vendor processing handles both versions through one strict path.
/// </summary>
public sealed record VerifiedVendorCommandAcknowledgement(
	int SchemaVersion,
	string? AcknowledgementId,
	string CommandId,
	string? TenantId,
	string CustomerReference,
	string InstallationId,
	string? LicenseId,
	string? CompanyReference,
	string? Action,
	int CommandSequence,
	string CommandNonce,
	string CommandHash,
	string Result,
	DateTimeOffset ProcessingStartedAtUtc,
	DateTimeOffset ProcessingCompletedAtUtc,
	long? ProcessingMilliseconds,
	string? ErrorCode);

/// <summary>
/// Signed acknowledgement envelope. KeyId is a lookup hint only; the Vendor must resolve it
/// against an independently configured trusted customer key set.
/// </summary>
public sealed record VendorCommandAcknowledgementEnvelope(
	int FormatVersion,
	string KeyId,
	string Algorithm,
	string AcknowledgementJson,
	string SignatureBase64);

/// <summary>Canonical v1 and v2 representation and strict verifier for signed command acknowledgements.</summary>
public static class VendorCommandAcknowledgementValidator
{
	public const int CurrentSchemaVersion = 1;
	public const int CurrentFormatVersion = 1;
	public const int SchemaVersionV2 = 2;
	public const int FormatVersionV2 = 2;
	public const int MaxAcknowledgementJsonChars = 8 * 1024;
	public const int ClockSkewMinutes = 2;
	public const long MaxProcessingMilliseconds = 24L * 60 * 60 * 1000;

	public const string ResultApplied = "Applied";
	public const string ResultAlreadyApplied = "AlreadyApplied";
	public const string ResultRejected = "Rejected";
	public const string ResultFailed = "Failed";
	public const string ResultExpired = "Expired";

	/// <summary>
	/// Versioned allow-list of stable rejection codes a customer may return (schema v1). Free
	/// diagnostic text is never accepted: the Vendor must not render untrusted text from an
	/// acknowledgement, and a new code requires a schema-version bump.
	/// </summary>
	public static readonly IReadOnlySet<string> AllowedRejectionErrorCodes = new HashSet<string>(StringComparer.Ordinal)
	{
		"vendor_command_envelope_invalid",
		"vendor_command_signature_invalid",
		"vendor_command_trusted_key_invalid",
		"vendor_command_payload_invalid",
		"vendor_command_payload_noncanonical",
		"vendor_command_expired",
		"vendor_command_sequence_invalid",
		"vendor_command_replay_detected",
		"vendor_command_binding_mismatch",
		"vendor_command_apply_failed",
		"vendor_command_internal_error",
	};

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
	};

	public static string Serialize(VendorCommandAcknowledgement acknowledgement)
	{
		ArgumentNullException.ThrowIfNull(acknowledgement);
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteNumber("schemaVersion", acknowledgement.SchemaVersion);
			writer.WriteString("commandId", acknowledgement.CommandId);
			writer.WriteNumber("commandSequence", acknowledgement.CommandSequence);
			writer.WriteString("commandNonce", acknowledgement.CommandNonce);
			writer.WriteString("commandPayloadSha256", acknowledgement.CommandPayloadSha256);
			writer.WriteString("customerReference", acknowledgement.CustomerReference);
			writer.WriteString("installationId", acknowledgement.InstallationId);
			writer.WriteString("result", acknowledgement.Result);
			writer.WriteString("processedAtUtc", acknowledgement.ProcessedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
			if (acknowledgement.ErrorCode is null)
				writer.WriteNull("errorCode");
			else
				writer.WriteString("errorCode", acknowledgement.ErrorCode);
			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	/// <summary>
	/// Verifies the exact bounded UTF-8 bytes before JSON parsing, then validates canonical form
	/// and every binding against the originally issued command. The public key must come from a
	/// trust store independent of this envelope.
	/// </summary>
	public static bool TryValidateAndVerify(
		VendorCommandAcknowledgementEnvelope? envelope,
		ReadOnlySpan<byte> trustedPublicKeySubjectPublicKeyInfo,
		string expectedCommandId,
		int expectedCommandSequence,
		string expectedCommandNonce,
		string expectedCommandPayloadSha256,
		string expectedCustomerReference,
		string expectedInstallationId,
		DateTimeOffset nowUtc,
		out VendorCommandAcknowledgement? acknowledgement,
		out string errorCode)
	{
		acknowledgement = null;
		errorCode = "vendor_command_acknowledgement_invalid";

		if (envelope is null ||
			!SignedMessageValidation.HasValidEnvelopeShape(
				envelope.FormatVersion,
				CurrentFormatVersion,
				envelope.KeyId,
				envelope.Algorithm,
				envelope.AcknowledgementJson,
				MaxAcknowledgementJsonChars,
				envelope.SignatureBase64))
		{
			errorCode = "vendor_command_acknowledgement_envelope_invalid";
			return false;
		}

		if (!SignedMessageValidation.TryVerifySignature(
				envelope.AcknowledgementJson,
				envelope.SignatureBase64,
				trustedPublicKeySubjectPublicKeyInfo,
				out var signatureError))
		{
			errorCode = signatureError == "trusted_key_invalid"
				? "vendor_command_acknowledgement_trusted_key_invalid"
				: "vendor_command_acknowledgement_signature_invalid";
			return false;
		}

		try
		{
			acknowledgement = JsonSerializer.Deserialize<VendorCommandAcknowledgement>(
				envelope.AcknowledgementJson, JsonOptions);
		}
		catch (JsonException)
		{
			errorCode = "vendor_command_acknowledgement_payload_invalid";
			return false;
		}

		if (acknowledgement is null ||
			!string.Equals(Serialize(acknowledgement), envelope.AcknowledgementJson, StringComparison.Ordinal) ||
			acknowledgement.SchemaVersion != CurrentSchemaVersion ||
			!SignedMessageValidation.IsCanonicalGuid(acknowledgement.CommandId) ||
			acknowledgement.CommandSequence < 1 ||
			!SignedMessageValidation.IsValidNonce(acknowledgement.CommandNonce) ||
			!SignedMessageValidation.IsSha256Hex(acknowledgement.CommandPayloadSha256) ||
			!SignedMessageValidation.IsBoundedText(acknowledgement.CustomerReference, 1, 128) ||
			!SignedMessageValidation.IsBoundedText(acknowledgement.InstallationId, 1, 128) ||
			acknowledgement.ProcessedAtUtc == default ||
			acknowledgement.ProcessedAtUtc.Offset != TimeSpan.Zero ||
			(acknowledgement.ProcessedAtUtc - nowUtc.ToUniversalTime()).TotalMinutes > ClockSkewMinutes ||
			(acknowledgement.ErrorCode is not null && !AllowedRejectionErrorCodes.Contains(acknowledgement.ErrorCode)) ||
			acknowledgement.Result is not (ResultApplied or ResultAlreadyApplied or ResultRejected) ||
			(acknowledgement.Result == ResultRejected && string.IsNullOrWhiteSpace(acknowledgement.ErrorCode)) ||
			(acknowledgement.Result != ResultRejected && acknowledgement.ErrorCode is not null))
		{
			acknowledgement = null;
			errorCode = "vendor_command_acknowledgement_payload_invalid";
			return false;
		}

		if (!string.Equals(acknowledgement.CommandId, expectedCommandId, StringComparison.Ordinal) ||
			acknowledgement.CommandSequence != expectedCommandSequence ||
			!string.Equals(acknowledgement.CommandNonce, expectedCommandNonce, StringComparison.Ordinal) ||
			!string.Equals(acknowledgement.CommandPayloadSha256, expectedCommandPayloadSha256, StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(acknowledgement.CustomerReference, expectedCustomerReference, StringComparison.Ordinal) ||
			!string.Equals(acknowledgement.InstallationId, expectedInstallationId, StringComparison.Ordinal))
		{
			acknowledgement = null;
			errorCode = "vendor_command_acknowledgement_binding_mismatch";
			return false;
		}

		errorCode = string.Empty;
		return true;
	}

	/// <summary>Stable canonical UTF-8 JSON for ACK schema v2 used as the exact signature input.</summary>
	public static string SerializeV2(VendorCommandAcknowledgementV2 acknowledgement)
	{
		ArgumentNullException.ThrowIfNull(acknowledgement);
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteNumber("schemaVersion", acknowledgement.SchemaVersion);
			writer.WriteString("acknowledgementId", acknowledgement.AcknowledgementId);
			writer.WriteString("commandId", acknowledgement.CommandId);
			if (acknowledgement.TenantId is null)
			{
				writer.WriteNull("tenantId");
			}
			else
			{
				writer.WriteString("tenantId", acknowledgement.TenantId);
			}

			writer.WriteString("customerReference", acknowledgement.CustomerReference);
			writer.WriteString("installationId", acknowledgement.InstallationId);
			if (acknowledgement.LicenseId is null)
			{
				writer.WriteNull("licenseId");
			}
			else
			{
				writer.WriteString("licenseId", acknowledgement.LicenseId);
			}

			if (acknowledgement.CompanyReference is null)
			{
				writer.WriteNull("companyReference");
			}
			else
			{
				writer.WriteString("companyReference", acknowledgement.CompanyReference);
			}

			writer.WriteString("action", acknowledgement.Action);
			writer.WriteNumber("sequence", acknowledgement.Sequence);
			writer.WriteString("commandNonce", acknowledgement.CommandNonce);
			writer.WriteString("commandHash", acknowledgement.CommandHash);
			writer.WriteString("result", acknowledgement.Result);
			writer.WriteString(
				"processingStartedAtUtc",
				acknowledgement.ProcessingStartedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
			writer.WriteString(
				"processingCompletedAtUtc",
				acknowledgement.ProcessingCompletedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
			writer.WriteNumber("processingMilliseconds", acknowledgement.ProcessingMilliseconds);
			if (acknowledgement.ErrorCode is null)
			{
				writer.WriteNull("errorCode");
			}
			else
			{
				writer.WriteString("errorCode", acknowledgement.ErrorCode);
			}

			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	/// <summary>
	/// Strict verifier for schema v2 signed acknowledgements. Verifies signature over exact UTF-8
	/// bytes before JSON parsing, validates canonical form, timing consistency, result/errorCode
	/// invariants, and every binding against the originally issued command.
	/// </summary>
	public static bool TryValidateAndVerifyV2(
		VendorCommandAcknowledgementEnvelope? envelope,
		ReadOnlySpan<byte> trustedPublicKeySubjectPublicKeyInfo,
		string expectedCommandId,
		int expectedCommandSequence,
		string expectedCommandNonce,
		string expectedCommandPayloadSha256,
		string expectedCustomerReference,
		string expectedInstallationId,
		string? expectedCompanyReference,
		string? expectedLicenseId,
		string expectedAction,
		DateTimeOffset nowUtc,
		out VendorCommandAcknowledgementV2? acknowledgement,
		out string errorCode)
	{
		acknowledgement = null;
		errorCode = "vendor_command_acknowledgement_invalid";

		if (envelope is null ||
			!SignedMessageValidation.HasValidEnvelopeShape(
				envelope.FormatVersion,
				FormatVersionV2,
				envelope.KeyId,
				envelope.Algorithm,
				envelope.AcknowledgementJson,
				MaxAcknowledgementJsonChars,
				envelope.SignatureBase64))
		{
			errorCode = "vendor_command_acknowledgement_envelope_invalid";
			return false;
		}

		if (!SignedMessageValidation.TryVerifySignature(
				envelope.AcknowledgementJson,
				envelope.SignatureBase64,
				trustedPublicKeySubjectPublicKeyInfo,
				out var signatureError))
		{
			errorCode = signatureError == "trusted_key_invalid"
				? "vendor_command_acknowledgement_trusted_key_invalid"
				: "vendor_command_acknowledgement_signature_invalid";
			return false;
		}

		try
		{
			acknowledgement = JsonSerializer.Deserialize<VendorCommandAcknowledgementV2>(
				envelope.AcknowledgementJson, JsonOptions);
		}
		catch (JsonException)
		{
			errorCode = "vendor_command_acknowledgement_payload_invalid";
			return false;
		}

		var utcNow = nowUtc.ToUniversalTime();
		if (acknowledgement is null ||
			!string.Equals(SerializeV2(acknowledgement), envelope.AcknowledgementJson, StringComparison.Ordinal) ||
			acknowledgement.SchemaVersion != SchemaVersionV2 ||
			!SignedMessageValidation.IsCanonicalGuid(acknowledgement.AcknowledgementId) ||
			!SignedMessageValidation.IsCanonicalGuid(acknowledgement.CommandId) ||
			(acknowledgement.TenantId is not null && !SignedMessageValidation.IsCanonicalGuid(acknowledgement.TenantId)) ||
			!SignedMessageValidation.IsBoundedText(acknowledgement.CustomerReference, 1, 128) ||
			!SignedMessageValidation.IsBoundedText(acknowledgement.InstallationId, 1, 128) ||
			(acknowledgement.LicenseId is not null && !SignedMessageValidation.IsBoundedText(acknowledgement.LicenseId, 1, 128)) ||
			(acknowledgement.CompanyReference is not null && !StructuralValidation.IsValidCompanyReference(acknowledgement.CompanyReference)) ||
			acknowledgement.Action is not (VendorOperationalCommandValidator.ActionLock or VendorOperationalCommandValidator.ActionUnlock) ||
			acknowledgement.Sequence < 1 ||
			!SignedMessageValidation.IsValidNonce(acknowledgement.CommandNonce) ||
			!SignedMessageValidation.IsSha256Hex(acknowledgement.CommandHash) ||
			acknowledgement.ProcessingStartedAtUtc == default ||
			acknowledgement.ProcessingStartedAtUtc.Offset != TimeSpan.Zero ||
			acknowledgement.ProcessingCompletedAtUtc == default ||
			acknowledgement.ProcessingCompletedAtUtc.Offset != TimeSpan.Zero ||
			acknowledgement.ProcessingCompletedAtUtc < acknowledgement.ProcessingStartedAtUtc ||
			(acknowledgement.ProcessingCompletedAtUtc - utcNow).TotalMinutes > ClockSkewMinutes ||
			(acknowledgement.ProcessingStartedAtUtc - utcNow).TotalMinutes > ClockSkewMinutes ||
			acknowledgement.ProcessingMilliseconds < 0 ||
			acknowledgement.ProcessingMilliseconds > MaxProcessingMilliseconds ||
			Math.Abs((acknowledgement.ProcessingCompletedAtUtc - acknowledgement.ProcessingStartedAtUtc).TotalMilliseconds - acknowledgement.ProcessingMilliseconds) > 1000 ||
			acknowledgement.Result is not (ResultApplied or ResultAlreadyApplied or ResultRejected or ResultFailed or ResultExpired) ||
			(acknowledgement.ErrorCode is not null && !AllowedRejectionErrorCodes.Contains(acknowledgement.ErrorCode)))
		{
			acknowledgement = null;
			errorCode = "vendor_command_acknowledgement_payload_invalid";
			return false;
		}

		var isSuccessOutcome = acknowledgement.Result is ResultApplied or ResultAlreadyApplied;
		if (isSuccessOutcome)
		{
			if (acknowledgement.ErrorCode is not null || string.IsNullOrWhiteSpace(acknowledgement.TenantId))
			{
				acknowledgement = null;
				errorCode = "vendor_command_acknowledgement_payload_invalid";
				return false;
			}
		}
		else
		{
			if (string.IsNullOrWhiteSpace(acknowledgement.ErrorCode))
			{
				acknowledgement = null;
				errorCode = "vendor_command_acknowledgement_payload_invalid";
				return false;
			}

			if (acknowledgement.Result == ResultExpired &&
				!string.Equals(acknowledgement.ErrorCode, "vendor_command_expired", StringComparison.Ordinal))
			{
				acknowledgement = null;
				errorCode = "vendor_command_acknowledgement_payload_invalid";
				return false;
			}
		}

		if (!string.Equals(acknowledgement.CommandId, expectedCommandId, StringComparison.Ordinal) ||
			acknowledgement.Sequence != expectedCommandSequence ||
			!string.Equals(acknowledgement.CommandNonce, expectedCommandNonce, StringComparison.Ordinal) ||
			!string.Equals(acknowledgement.CommandHash, expectedCommandPayloadSha256, StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(acknowledgement.CustomerReference, expectedCustomerReference, StringComparison.Ordinal) ||
			!string.Equals(acknowledgement.InstallationId, expectedInstallationId, StringComparison.Ordinal) ||
			!string.Equals(acknowledgement.CompanyReference, expectedCompanyReference, StringComparison.Ordinal) ||
			!string.Equals(acknowledgement.LicenseId, expectedLicenseId, StringComparison.Ordinal) ||
			!string.Equals(acknowledgement.Action, expectedAction, StringComparison.Ordinal))
		{
			acknowledgement = null;
			errorCode = "vendor_command_acknowledgement_binding_mismatch";
			return false;
		}

		errorCode = string.Empty;
		return true;
	}

	/// <summary>
	/// Verifies either a v1 or v2 signed operational command acknowledgement envelope and returns
	/// a unified verified outcome. Backward compatibility with v1 is preserved without weakening
	/// any binding or cryptographic check.
	/// </summary>
	public static bool TryValidateAndVerifyAnyVersion(
		VendorCommandAcknowledgementEnvelope? envelope,
		ReadOnlySpan<byte> trustedPublicKeySubjectPublicKeyInfo,
		string expectedCommandId,
		int expectedCommandSequence,
		string expectedCommandNonce,
		string expectedCommandPayloadSha256,
		string expectedCustomerReference,
		string expectedInstallationId,
		string? expectedCompanyReference,
		string? expectedLicenseId,
		string expectedAction,
		DateTimeOffset nowUtc,
		out VerifiedVendorCommandAcknowledgement? verified,
		out string errorCode)
	{
		verified = null;
		if (envelope is null)
		{
			errorCode = "vendor_command_acknowledgement_envelope_invalid";
			return false;
		}

		if (envelope.FormatVersion == FormatVersionV2)
		{
			if (!TryValidateAndVerifyV2(
				envelope,
				trustedPublicKeySubjectPublicKeyInfo,
				expectedCommandId,
				expectedCommandSequence,
				expectedCommandNonce,
				expectedCommandPayloadSha256,
				expectedCustomerReference,
				expectedInstallationId,
				expectedCompanyReference,
				expectedLicenseId,
				expectedAction,
				nowUtc,
				out var v2,
				out errorCode) || v2 is null)
			{
				return false;
			}

			verified = new VerifiedVendorCommandAcknowledgement(
				SchemaVersion: v2.SchemaVersion,
				AcknowledgementId: v2.AcknowledgementId,
				CommandId: v2.CommandId,
				TenantId: v2.TenantId,
				CustomerReference: v2.CustomerReference,
				InstallationId: v2.InstallationId,
				LicenseId: v2.LicenseId,
				CompanyReference: v2.CompanyReference,
				Action: v2.Action,
				CommandSequence: v2.Sequence,
				CommandNonce: v2.CommandNonce,
				CommandHash: v2.CommandHash,
				Result: v2.Result,
				ProcessingStartedAtUtc: v2.ProcessingStartedAtUtc,
				ProcessingCompletedAtUtc: v2.ProcessingCompletedAtUtc,
				ProcessingMilliseconds: v2.ProcessingMilliseconds,
				ErrorCode: v2.ErrorCode);
			return true;
		}

		if (envelope.FormatVersion == CurrentFormatVersion)
		{
			if (!TryValidateAndVerify(
				envelope,
				trustedPublicKeySubjectPublicKeyInfo,
				expectedCommandId,
				expectedCommandSequence,
				expectedCommandNonce,
				expectedCommandPayloadSha256,
				expectedCustomerReference,
				expectedInstallationId,
				nowUtc,
				out var v1,
				out errorCode) || v1 is null)
			{
				return false;
			}

			verified = new VerifiedVendorCommandAcknowledgement(
				SchemaVersion: v1.SchemaVersion,
				AcknowledgementId: null,
				CommandId: v1.CommandId,
				TenantId: null,
				CustomerReference: v1.CustomerReference,
				InstallationId: v1.InstallationId,
				LicenseId: expectedLicenseId,
				CompanyReference: expectedCompanyReference,
				Action: expectedAction,
				CommandSequence: v1.CommandSequence,
				CommandNonce: v1.CommandNonce,
				CommandHash: v1.CommandPayloadSha256,
				Result: v1.Result,
				ProcessingStartedAtUtc: v1.ProcessedAtUtc,
				ProcessingCompletedAtUtc: v1.ProcessedAtUtc,
				ProcessingMilliseconds: null,
				ErrorCode: v1.ErrorCode);
			return true;
		}

		errorCode = "vendor_command_acknowledgement_envelope_invalid";
		return false;
	}
}
