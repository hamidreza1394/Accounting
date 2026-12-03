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
/// Signed acknowledgement envelope. KeyId is a lookup hint only; the Vendor must resolve it
/// against an independently configured trusted customer key set.
/// </summary>
public sealed record VendorCommandAcknowledgementEnvelope(
	int FormatVersion,
	string KeyId,
	string Algorithm,
	string AcknowledgementJson,
	string SignatureBase64);

/// <summary>Canonical v1 representation and strict verifier for signed command acknowledgements.</summary>
public static class VendorCommandAcknowledgementValidator
{
	public const int CurrentSchemaVersion = 1;
	public const int CurrentFormatVersion = 1;
	public const int MaxAcknowledgementJsonChars = 8 * 1024;
	public const int ClockSkewMinutes = 2;

	public const string ResultApplied = "Applied";
	public const string ResultAlreadyApplied = "AlreadyApplied";
	public const string ResultRejected = "Rejected";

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
}
