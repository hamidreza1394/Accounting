using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Signed operational control command (lock/unlock) issued by the Vendor for exactly one
/// Installation. It is neither an activation license nor an offline revocation snapshot.
/// A command only changes the installation control state; it never deletes accounting data.
/// The Vendor private key never appears here or in the customer application.
/// </summary>
/// <param name="SchemaVersion">Payload schema version (currently 1).</param>
/// <param name="CommandId">Unique command identifier; also the idempotency key.</param>
/// <param name="Sequence">Monotonically increasing command sequence per Installation.</param>
/// <param name="CustomerReference">Vendor-issued customer reference (the tenant view, D-103).</param>
/// <param name="InstallationId">Stable installation identifier; never derived from IP/MAC/domain.</param>
/// <param name="Action">"lock" or "unlock".</param>
/// <param name="ReasonCode">Stable machine-readable reason code.</param>
/// <param name="ReasonNote">Optional operator note (no secrets, no customer accounting data).</param>
/// <param name="ReferenceDocument">Optional document/case reference for the decision.</param>
/// <param name="IssuedAtUtc">Issuance time (UTC).</param>
/// <param name="ExpiresAtUtc">Command expiry; an expired command must never be applied.</param>
/// <param name="Nonce">Replay nonce; the consumer must claim it atomically.</param>
/// <param name="CompanyReference">Optional company scope; null means the whole installation.</param>
/// <param name="LicenseId">Optional license the command was decided against.</param>
/// <param name="LicenseSequence">Optional sequence of that license; set together with <paramref name="LicenseId"/>.</param>
public sealed record VendorOperationalCommandPayload(
	int SchemaVersion,
	string CommandId,
	int Sequence,
	string CustomerReference,
	string InstallationId,
	string Action,
	string ReasonCode,
	string? ReasonNote,
	string? ReferenceDocument,
	DateTimeOffset IssuedAtUtc,
	DateTimeOffset ExpiresAtUtc,
	string Nonce,
	string? CompanyReference = null,
	string? LicenseId = null,
	int? LicenseSequence = null);

/// <summary>
/// Signed command envelope. KeyId is a lookup hint only; the consumer must resolve it against an
/// independently configured trusted Vendor key set.
/// </summary>
public sealed record VendorOperationalCommandEnvelope(
	int FormatVersion,
	string KeyId,
	string Algorithm,
	string PayloadJson,
	string SignatureBase64);

/// <summary>
/// Canonical v1 representation and strict verifier for signed operational commands.
/// Online and offline transports carry the same envelope; only the delivery channel differs.
/// </summary>
public static class VendorOperationalCommandValidator
{
	public const int CurrentSchemaVersion = 1;
	public const int CurrentFormatVersion = 1;
	public const int MaxPayloadJsonChars = 16 * 1024;
	public const int MaxCommandLifetimeHours = 72;
	public const int ClockSkewMinutes = 2;
	public const int MaxReasonNoteChars = 500;
	public const int MaxReferenceDocumentChars = 200;

	public const string ActionLock = "lock";
	public const string ActionUnlock = "unlock";

	private static readonly JsonSerializerOptions JsonOptions = new()
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
	};

	/// <summary>Stable UTF-8 JSON used as the exact signature input.</summary>
	public static string Serialize(VendorOperationalCommandPayload payload)
	{
		ArgumentNullException.ThrowIfNull(payload);
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteNumber("schemaVersion", payload.SchemaVersion);
			writer.WriteString("commandId", payload.CommandId);
			writer.WriteNumber("sequence", payload.Sequence);
			writer.WriteString("customerReference", payload.CustomerReference);
			writer.WriteString("installationId", payload.InstallationId);
			writer.WriteString("action", payload.Action);
			writer.WriteString("reasonCode", payload.ReasonCode);
			writer.WriteString("reasonNote", payload.ReasonNote);
			writer.WriteString("referenceDocument", payload.ReferenceDocument);
			writer.WriteString("issuedAtUtc", payload.IssuedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
			writer.WriteString("expiresAtUtc", payload.ExpiresAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
			writer.WriteString("nonce", payload.Nonce);
			writer.WriteString("companyReference", payload.CompanyReference);
			writer.WriteString("licenseId", payload.LicenseId);
			if (payload.LicenseSequence is { } licenseSequence)
				writer.WriteNumber("licenseSequence", licenseSequence);
			else
				writer.WriteNull("licenseSequence");
			writer.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	/// <summary>Lowercase SHA-256 hex of the exact canonical command payload bytes.</summary>
	public static string ComputePayloadSha256(string payloadJson) =>
		SignedMessageValidation.ComputeSha256Hex(payloadJson);

	/// <summary>
	/// Verifies the exact bounded UTF-8 bytes before parsing, then applies schema, canonical-form,
	/// binding-shape and time rules. The public key must come from a trust store independent of
	/// this envelope. Sequence/replay protection still requires the consumer to persist the last
	/// applied sequence and to claim each nonce atomically.
	/// </summary>
	public static bool TryValidateAndVerify(
		VendorOperationalCommandEnvelope? envelope,
		ReadOnlySpan<byte> trustedPublicKeySubjectPublicKeyInfo,
		DateTimeOffset nowUtc,
		out VendorOperationalCommandPayload? payload,
		out string errorCode)
	{
		payload = null;
		errorCode = "vendor_command_invalid";

		if (envelope is null ||
			!SignedMessageValidation.HasValidEnvelopeShape(
				envelope.FormatVersion,
				CurrentFormatVersion,
				envelope.KeyId,
				envelope.Algorithm,
				envelope.PayloadJson,
				MaxPayloadJsonChars,
				envelope.SignatureBase64))
		{
			errorCode = "vendor_command_envelope_invalid";
			return false;
		}

		if (!SignedMessageValidation.TryVerifySignature(
				envelope.PayloadJson,
				envelope.SignatureBase64,
				trustedPublicKeySubjectPublicKeyInfo,
				out var signatureError))
		{
			errorCode = signatureError == "trusted_key_invalid"
				? "vendor_command_trusted_key_invalid"
				: "vendor_command_signature_invalid";
			return false;
		}

		if (!TryValidatePayload(envelope.PayloadJson, nowUtc, out payload, out errorCode))
			return false;

		errorCode = string.Empty;
		return true;
	}

	/// <summary>
	/// Validates the canonical payload independently of a signature. Issuers must apply the same
	/// rules before requesting a signature.
	/// </summary>
	public static bool TryValidatePayload(
		string? payloadJson,
		DateTimeOffset nowUtc,
		out VendorOperationalCommandPayload? payload,
		out string errorCode)
	{
		payload = null;
		errorCode = "vendor_command_payload_invalid";

		if (string.IsNullOrEmpty(payloadJson) || payloadJson.Length > MaxPayloadJsonChars)
			return false;

		try
		{
			payload = JsonSerializer.Deserialize<VendorOperationalCommandPayload>(payloadJson, JsonOptions);
		}
		catch (JsonException)
		{
			return false;
		}

		if (payload is null || !HasValidPayload(payload, nowUtc))
		{
			payload = null;
			return false;
		}

		string canonicalJson;
		try
		{
			canonicalJson = Serialize(payload);
		}
		catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
		{
			payload = null;
			return false;
		}

		if (!string.Equals(canonicalJson, payloadJson, StringComparison.Ordinal))
		{
			payload = null;
			errorCode = "vendor_command_payload_noncanonical";
			return false;
		}

		errorCode = string.Empty;
		return true;
	}

	private static bool HasValidPayload(VendorOperationalCommandPayload payload, DateTimeOffset nowUtc)
	{
		var now = nowUtc.ToUniversalTime();
		if (payload.SchemaVersion != CurrentSchemaVersion ||
			!SignedMessageValidation.IsCanonicalGuid(payload.CommandId) ||
			payload.Sequence < 1 ||
			!SignedMessageValidation.IsBoundedText(payload.CustomerReference, 1, 128) ||
			!SignedMessageValidation.IsBoundedText(payload.InstallationId, 1, 128) ||
			payload.Action is not (ActionLock or ActionUnlock) ||
			!SignedMessageValidation.IsValidCode(payload.ReasonCode) ||
			!SignedMessageValidation.IsOptionalBoundedText(payload.ReasonNote, MaxReasonNoteChars) ||
			!SignedMessageValidation.IsOptionalBoundedText(payload.ReferenceDocument, MaxReferenceDocumentChars) ||
			!SignedMessageValidation.IsValidNonce(payload.Nonce) ||
			payload.IssuedAtUtc.Offset != TimeSpan.Zero ||
			payload.ExpiresAtUtc.Offset != TimeSpan.Zero ||
			// Differences are compared instead of adding intervals to timestamps, so a caller-supplied
			// timestamp near DateTimeOffset.MaxValue can never overflow into an exception.
			(payload.IssuedAtUtc - now).TotalMinutes > ClockSkewMinutes ||
			payload.ExpiresAtUtc <= now ||
			payload.ExpiresAtUtc <= payload.IssuedAtUtc ||
			(payload.ExpiresAtUtc - payload.IssuedAtUtc).TotalHours > MaxCommandLifetimeHours)
		{
			return false;
		}

		if (payload.CompanyReference is not null &&
			!StructuralValidation.IsValidCompanyReference(payload.CompanyReference))
		{
			return false;
		}

		var hasLicenseId = payload.LicenseId is not null;
		var hasLicenseSequence = payload.LicenseSequence is not null;
		if (hasLicenseId != hasLicenseSequence)
			return false;

		return !hasLicenseId ||
			(StructuralValidation.IsValidLicenseId(payload.LicenseId) && (payload.LicenseSequence ?? 0) >= 1);
	}
}
