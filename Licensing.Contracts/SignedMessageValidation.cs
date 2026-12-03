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
	/// <summary>Base64 length of a fixed 64-byte IEEE P1363 P-256 signature (88 characters).</summary>
	internal const int EcdsaP256SignatureBytes = 64;

	internal const int EcdsaP256SignatureBase64Chars = 88;

	// \z (not $) so a trailing line feed is rejected instead of silently accepted.
	private static readonly Regex CodePattern = new(
		@"^[A-Za-z0-9._-]{1," + LicenseInputLimits.MaxCodeChars + @"}\z",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex NoncePattern = new(
		@"^[A-Za-z0-9_-]{32,128}\z",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	// Network addresses are never part of an environment snapshot (D-127): IP and MAC values are
	// auxiliary identifiers at best and must not travel inside a signed usage report.
	private static readonly Regex Ipv4Pattern = new(
		@"(?<![0-9.])(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])(?:\.(?:25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])){3}(?![0-9.])",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex Ipv6Pattern = new(
		@"(?:[0-9A-Fa-f]{1,4}:){7}[0-9A-Fa-f]{1,4}|(?:[0-9A-Fa-f]{1,4}:){1,7}:(?![0-9A-Fa-f])|::(?:[0-9A-Fa-f]{1,4}:){0,6}[0-9A-Fa-f]{1,4}",
		RegexOptions.Compiled | RegexOptions.CultureInvariant);

	private static readonly Regex MacPattern = new(
		@"(?<![0-9A-Fa-f:-])(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}(?![0-9A-Fa-f:-])",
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

	/// <summary>
	/// Bounded free text of an environment snapshot. In addition to the size and control-character
	/// rules it rejects anything that looks like an IPv4, IPv6 or MAC address.
	/// </summary>
	internal static bool IsOptionalEnvironmentText(string? value, int maxLength) =>
		IsOptionalBoundedText(value, maxLength) &&
		(value is null ||
			(!Ipv4Pattern.IsMatch(value) && !Ipv6Pattern.IsMatch(value) && !MacPattern.IsMatch(value)));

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
		// Exactly the encoded length of a 64-byte P-256 signature: nothing is decoded before this
		// check, so an oversized signature can never drive an allocation proportional to its size.
		signatureBase64 is { Length: EcdsaP256SignatureBase64Chars };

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
			signatureBase64 is not { Length: EcdsaP256SignatureBase64Chars } ||
			trustedPublicKeySubjectPublicKeyInfo.IsEmpty ||
			trustedPublicKeySubjectPublicKeyInfo.Length > LicenseInputLimits.MaxPublicKeyBytes)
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

		if (signature.Length != EcdsaP256SignatureBytes)
			return false;

		try
		{
			using var publicKey = ECDsa.Create();
			publicKey.ImportSubjectPublicKeyInfo(trustedPublicKeySubjectPublicKeyInfo, out var bytesRead);
			var parameters = publicKey.ExportParameters(includePrivateParameters: false);
			// Key size alone does not prove the curve: require NIST P-256 explicitly.
			if (bytesRead != trustedPublicKeySubjectPublicKeyInfo.Length ||
				publicKey.KeySize != 256 ||
				!string.Equals(
					parameters.Curve.Oid?.Value,
					ECCurve.NamedCurves.nistP256.Oid.Value,
					StringComparison.Ordinal))
			{
				errorCode = "trusted_key_invalid";
				return false;
			}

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
