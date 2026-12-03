using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Faranou.Licensing.Contracts;

/// <summary>
/// Shared fail-closed helpers for the signed Vendor↔Customer message contracts (operational
/// commands, command acknowledgements, usage reports). Every verifier authenticates the exact
/// bounded UTF-8 bytes before any JSON parsing, and never selects an algorithm from untrusted input.
/// </summary>
internal static class SignedMessageValidation
{
	private static readonly Regex CodePattern = new(
		@"^[A-Za-z0-9._-]{1," + LicenseInputLimits.MaxCodeChars + "}$",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex NoncePattern = new(
		@"^[A-Za-z0-9_-]{32,128}$",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	internal static bool IsValidCode(string? value) => value is not null && CodePattern.IsMatch(value);

	internal static bool IsValidNonce(string? value) => value is not null && NoncePattern.IsMatch(value);

	internal static bool IsBoundedText(string? value, int minLength, int maxLength) =>
		!string.IsNullOrWhiteSpace(value) &&
		value.Length >= minLength &&
		value.Length <= maxLength &&
		!value.Any(char.IsControl);

	internal static bool IsOptionalBoundedText(string? value, int maxLength) =>
		value is null || (value.Length <= maxLength && !value.Any(char.IsControl));

	internal static bool IsSha256Hex(string? value) =>
		value is { Length: 64 } && value.All(character =>
			character is >= '0' and <= '9' or >= 'a' and <= 'f');

	internal static bool IsCanonicalGuid(string? value) =>
		Guid.TryParseExact(value, "D", out var parsed) &&
		parsed != Guid.Empty &&
		string.Equals(value, parsed.ToString("D"), StringComparison.OrdinalIgnoreCase);

	internal static bool HasValidEnvelopeShape(
		int formatVersion,
		int expectedFormatVersion,
		string? keyId,
		string? algorithm,
		string? signedJson,
		int maxJsonChars,
		string? signatureBase64) =>
		formatVersion == expectedFormatVersion &&
		IsBoundedText(keyId, 1, 128) &&
		LicenseAlgorithms.IsAllowed(algorithm) &&
		!string.IsNullOrEmpty(signedJson) &&
		signedJson.Length <= maxJsonChars &&
		!string.IsNullOrEmpty(signatureBase64);

	/// <summary>
	/// Verifies an ECDSA P-256/SHA-256 signature in fixed 64-byte IEEE P1363 form over the exact
	/// UTF-8 bytes of <paramref name="signedJson"/>. Any failure is fail-closed.
	/// </summary>
	internal static bool TryVerifySignature(
		string signedJson,
		string signatureBase64,
		ReadOnlySpan<byte> trustedPublicKeySubjectPublicKeyInfo,
		out string errorCode)
	{
		errorCode = "signature_invalid";
		if (string.IsNullOrEmpty(signedJson) ||
			string.IsNullOrEmpty(signatureBase64) ||
			trustedPublicKeySubjectPublicKeyInfo.IsEmpty ||
			trustedPublicKeySubjectPublicKeyInfo.Length > 1024)
		{
			return false;
		}

		byte[] signature;
		try
		{
			signature = Convert.FromBase64String(signatureBase64);
		}
		catch (FormatException)
		{
			return false;
		}

		if (signature.Length != 64)
			return false;

		try
		{
			using var publicKey = ECDsa.Create();
			publicKey.ImportSubjectPublicKeyInfo(trustedPublicKeySubjectPublicKeyInfo, out var bytesRead);
			if (bytesRead != trustedPublicKeySubjectPublicKeyInfo.Length || publicKey.KeySize != 256)
				return false;

			return publicKey.VerifyData(
				Encoding.UTF8.GetBytes(signedJson),
				signature,
				HashAlgorithmName.SHA256,
				DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
		}
		catch (CryptographicException)
		{
			errorCode = "trusted_key_invalid";
			return false;
		}
	}

	/// <summary>Lowercase SHA-256 hex of the exact UTF-8 bytes of a canonical signed JSON document.</summary>
	internal static string ComputeSha256Hex(string json)
	{
		ArgumentNullException.ThrowIfNull(json);
		var hash = SHA256.HashData(Encoding.UTF8.GetBytes(json));
		var builder = new StringBuilder(hash.Length * 2);
		foreach (var value in hash)
			builder.Append(value.ToString("x2", CultureInfo.InvariantCulture));
		return builder.ToString();
	}
}
