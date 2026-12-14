using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Faranou.Vendor.Host.Authentication;

public static partial class VendorSecurityCredentialsPolicy
{
	public const string FullNameClaimType = "faranou.vendor.full_name";
	public const string RecoveryCodeLoginProvider = "Faranou.Vendor.MfaRecovery";
	public const string PendingRecoveryCodesTokenName = "PendingCodeHashesV1";
	public const string ActiveRecoveryCodesTokenName = "ActiveCodeHashesV1";
	public const string PasswordRecoveryLoginProvider = "Faranou.Vendor.PasswordRecovery";
	public const string PasswordRecoveryTokenName = "ChallengeV1";
	public const int DefaultRecoveryCodeCount = 8;
	public const int MinimumPasswordLength = 14;
	public const int MaximumPasswordLength = 1024;

	private const string RecoveryAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

	private static readonly HashSet<string> ReservedUserNames = new(StringComparer.OrdinalIgnoreCase)
	{
		"root",
		"system",
		"null",
		"undefined",
		"anonymous",
		"guest",
		"localhost",
		"support-bot",
		"api",
		"auth",
		"bootstrap"
	};

	private static readonly string[] DisallowedPasswordSubstrings =
	[
		"password",
		"passw0rd",
		"qwertyui",
		"12345678",
		"87654321",
		"abcdef12",
		"faranou123",
		"admin1234",
		"letmein"
	];

	[GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9._-]{1,62}[A-Za-z0-9])$", RegexOptions.CultureInvariant)]
	private static partial Regex UserNameRegex();

	[GeneratedRegex("^[^\\s@]+@[^\\s@]+\\.[^\\s@]{2,}$", RegexOptions.CultureInvariant)]
	private static partial Regex EmailShapeRegex();

	public sealed record UserNameValidationResult(
		bool IsValid,
		string NormalizedValue,
		string? ErrorCode);

	public sealed record PasswordValidationResult(
		bool IsValid,
		IReadOnlyList<string> FailedRules);

	public sealed record PasswordRecoveryTokenRecord(
		string TokenSha256,
		DateTimeOffset IssuedAtUtc,
		DateTimeOffset ExpiresAtUtc);

	public static UserNameValidationResult ValidateUserName(string? userName)
	{
		var trimmed = userName?.Trim() ?? string.Empty;
		if (trimmed.Length < 3)
		{
			return new UserNameValidationResult(false, trimmed, "too_short");
		}

		if (trimmed.Length > 64)
		{
			return new UserNameValidationResult(false, trimmed, "too_long");
		}

		if (!UserNameRegex().IsMatch(trimmed) ||
			trimmed.Contains("..", StringComparison.Ordinal) ||
			trimmed.Contains("--", StringComparison.Ordinal) ||
			trimmed.Contains("__", StringComparison.Ordinal))
		{
			return new UserNameValidationResult(false, trimmed, "invalid_characters");
		}

		if (ReservedUserNames.Contains(trimmed))
		{
			return new UserNameValidationResult(false, trimmed, "reserved_username");
		}

		return new UserNameValidationResult(true, trimmed, null);
	}

	public static bool IsValidEmail(string? email)
	{
		var trimmed = email?.Trim() ?? string.Empty;
		if (trimmed.Length is < 5 or > 256)
		{
			return false;
		}

		return EmailShapeRegex().IsMatch(trimmed);
	}

	public static bool IsValidFullName(string? fullName)
	{
		var trimmed = fullName?.Trim() ?? string.Empty;
		if (trimmed.Length is < 2 or > 120)
		{
			return false;
		}

		foreach (var ch in trimmed)
		{
			if (char.IsControl(ch))
			{
				return false;
			}
		}

		return true;
	}

	public static string SuggestUserName(string? fullName, string? email)
	{
		var candidateSource = string.Empty;
		if (!string.IsNullOrWhiteSpace(email))
		{
			var atIndex = email.IndexOf('@', StringComparison.Ordinal);
			candidateSource = atIndex > 0 ? email[..atIndex] : email;
		}

		if (string.IsNullOrWhiteSpace(candidateSource) && !string.IsNullOrWhiteSpace(fullName))
		{
			candidateSource = fullName;
		}

		var builder = new StringBuilder(candidateSource.Length);
		var previousSeparator = false;
		foreach (var raw in candidateSource.Trim())
		{
			var lower = char.ToLowerInvariant(raw);
			if (lower is (>= 'a' and <= 'z') or (>= '0' and <= '9'))
			{
				builder.Append(lower);
				previousSeparator = false;
			}
			else if ((lower is '.' or '_' or '-' or ' ') && builder.Length > 0 && !previousSeparator)
			{
				builder.Append(lower == ' ' ? '.' : lower);
				previousSeparator = true;
			}
		}

		var cleaned = builder.ToString().Trim('.', '_', '-');
		if (cleaned.Length > 48)
		{
			cleaned = cleaned[..48].TrimEnd('.', '_', '-');
		}

		if (cleaned.Length < 3 || ReservedUserNames.Contains(cleaned))
		{
			return "central.admin";
		}

		return cleaned;
	}

	public static PasswordValidationResult EvaluatePassword(
		string? password,
		string? userName = null,
		string? email = null)
	{
		var failures = new List<string>();
		if (string.IsNullOrEmpty(password))
		{
			failures.Add("min_length");
			failures.Add("uppercase");
			failures.Add("lowercase");
			failures.Add("digit");
			failures.Add("symbol");
			failures.Add("unique_chars");
			return new PasswordValidationResult(false, failures);
		}

		if (password.Length < MinimumPasswordLength)
		{
			failures.Add("min_length");
		}

		if (password.Length > MaximumPasswordLength)
		{
			failures.Add("max_length");
		}

		var hasUpper = false;
		var hasLower = false;
		var hasDigit = false;
		var hasSymbol = false;
		var uniqueChars = new HashSet<char>();

		foreach (var ch in password)
		{
			uniqueChars.Add(ch);
			if (char.IsUpper(ch))
			{
				hasUpper = true;
			}
			else if (char.IsLower(ch))
			{
				hasLower = true;
			}
			else if (char.IsDigit(ch))
			{
				hasDigit = true;
			}
			else
			{
				hasSymbol = true;
			}
		}

		if (!hasUpper)
		{
			failures.Add("uppercase");
		}

		if (!hasLower)
		{
			failures.Add("lowercase");
		}

		if (!hasDigit)
		{
			failures.Add("digit");
		}

		if (!hasSymbol)
		{
			failures.Add("symbol");
		}

		if (uniqueChars.Count < 4)
		{
			failures.Add("unique_chars");
		}

		if (IsWeakOrPredictablePassword(password, userName, email))
		{
			failures.Add("compromised_or_predictable");
		}

		return new PasswordValidationResult(failures.Count == 0, failures);
	}

	public static (string[] PlaintextCodes, string SerializedHashesJson) GenerateRecoveryCodes(
		int count = DefaultRecoveryCodeCount)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(count, 4);
		ArgumentOutOfRangeException.ThrowIfGreaterThan(count, 16);

		var codes = new string[count];
		var hashes = new string[count];
		var seen = new HashSet<string>(StringComparer.Ordinal);

		var index = 0;
		while (index < count)
		{
			var raw = GenerateSingleRecoveryCode();
			if (!seen.Add(raw))
			{
				continue;
			}

			codes[index] = raw;
			hashes[index] = HashRecoveryCode(raw);
			index++;
		}

		return (codes, JsonSerializer.Serialize(hashes));
	}

	public static string[] ParseRecoveryCodeHashes(string? serializedJson)
	{
		if (string.IsNullOrWhiteSpace(serializedJson))
		{
			return [];
		}

		try
		{
			var parsed = JsonSerializer.Deserialize<string[]>(serializedJson);
			return parsed?.Where(entry => entry is { Length: 64 }).ToArray() ?? [];
		}
		catch (JsonException)
		{
			return [];
		}
	}

	public static string NormalizeRecoveryCode(string? code)
	{
		if (string.IsNullOrWhiteSpace(code))
		{
			return string.Empty;
		}

		var builder = new StringBuilder(code.Length);
		foreach (var ch in code)
		{
			if (char.IsLetterOrDigit(ch))
			{
				builder.Append(char.ToUpperInvariant(ch));
			}
		}

		return builder.ToString();
	}

	public static string HashRecoveryCode(string normalizedOrFormattedCode)
	{
		var normalized = NormalizeRecoveryCode(normalizedOrFormattedCode);
		var bytes = Encoding.UTF8.GetBytes($"faranou-vendor-recovery-v1:{normalized}");
		return Convert.ToHexString(SHA256.HashData(bytes));
	}

	public static bool TryConsumeRecoveryCodeHash(
		IReadOnlyList<string> storedHashes,
		string? candidateCode,
		out string[] remainingHashes)
	{
		var normalized = NormalizeRecoveryCode(candidateCode);
		if (storedHashes.Count == 0 || normalized.Length is < 8 or > 24)
		{
			remainingHashes = [.. storedHashes];
			return false;
		}

		var candidateBytes = Encoding.ASCII.GetBytes(HashRecoveryCode(normalized));
		var matchedIndex = -1;

		for (var i = 0; i < storedHashes.Count; i++)
		{
			var stored = storedHashes[i];
			if (stored.Length != 64)
			{
				continue;
			}

			var storedBytes = Encoding.ASCII.GetBytes(stored);
			if (CryptographicOperations.FixedTimeEquals(storedBytes, candidateBytes) && matchedIndex < 0)
			{
				matchedIndex = i;
			}
		}

		if (matchedIndex < 0)
		{
			remainingHashes = [.. storedHashes];
			return false;
		}

		var updated = new List<string>(storedHashes.Count - 1);
		for (var i = 0; i < storedHashes.Count; i++)
		{
			if (i != matchedIndex)
			{
				updated.Add(storedHashes[i]);
			}
		}

		remainingHashes = [.. updated];
		return true;
	}

	public static (string RawToken, string SerializedRecordJson, DateTimeOffset ExpiresAtUtc) CreatePasswordRecoveryChallenge(
		TimeProvider timeProvider,
		TimeSpan lifetime)
	{
		ArgumentNullException.ThrowIfNull(timeProvider);
		var now = timeProvider.GetUtcNow().ToUniversalTime();
		var expiresAt = now.Add(lifetime);
		var rawBytes = RandomNumberGenerator.GetBytes(32);
		var rawToken = Base64UrlEncode(rawBytes);
		var record = new PasswordRecoveryTokenRecord(
			HashPasswordRecoveryToken(rawToken),
			now,
			expiresAt);
		return (rawToken, JsonSerializer.Serialize(record), expiresAt);
	}

	public static bool VerifyPasswordRecoveryChallenge(
		string? serializedRecordJson,
		string? candidateToken,
		DateTimeOffset nowUtc)
	{
		if (string.IsNullOrWhiteSpace(serializedRecordJson) ||
			string.IsNullOrWhiteSpace(candidateToken) ||
			candidateToken.Length is < 32 or > 128)
		{
			return false;
		}

		PasswordRecoveryTokenRecord? record;
		try
		{
			record = JsonSerializer.Deserialize<PasswordRecoveryTokenRecord>(serializedRecordJson);
		}
		catch (JsonException)
		{
			return false;
		}

		if (record is null || record.TokenSha256.Length != 64 || nowUtc > record.ExpiresAtUtc)
		{
			return false;
		}

		var expectedBytes = Encoding.ASCII.GetBytes(record.TokenSha256);
		var candidateBytes = Encoding.ASCII.GetBytes(HashPasswordRecoveryToken(candidateToken.Trim()));
		return CryptographicOperations.FixedTimeEquals(expectedBytes, candidateBytes);
	}

	private static string HashPasswordRecoveryToken(string rawToken)
	{
		var bytes = Encoding.UTF8.GetBytes($"faranou-vendor-pwreset-v1:{rawToken}");
		return Convert.ToHexString(SHA256.HashData(bytes));
	}

	private static string Base64UrlEncode(ReadOnlySpan<byte> bytes) =>
		Convert.ToBase64String(bytes)
			.TrimEnd('=')
			.Replace('+', '-')
			.Replace('/', '_');

	private static string GenerateSingleRecoveryCode()
	{
		Span<char> chars = stackalloc char[10];
		for (var i = 0; i < chars.Length; i++)
		{
			chars[i] = RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)];
		}

		return $"{new string(chars[..4])}-{new string(chars.Slice(4, 4))}-{new string(chars.Slice(8, 2))}";
	}

	private static bool IsWeakOrPredictablePassword(string password, string? userName, string? email)
	{
		var lower = password.ToLowerInvariant();
		foreach (var banned in DisallowedPasswordSubstrings)
		{
			if (lower.Contains(banned, StringComparison.Ordinal))
			{
				return true;
			}
		}

		if (HasRepeatedCharacterRun(lower, 5))
		{
			return true;
		}

		if (!string.IsNullOrWhiteSpace(userName))
		{
			var normalizedUser = userName.Trim().ToLowerInvariant();
			if (normalizedUser.Length >= 4 && lower.Contains(normalizedUser, StringComparison.Ordinal))
			{
				return true;
			}
		}

		if (!string.IsNullOrWhiteSpace(email))
		{
			var atIndex = email.IndexOf('@', StringComparison.Ordinal);
			var localPart = (atIndex > 0 ? email[..atIndex] : email).Trim().ToLowerInvariant();
			if (localPart.Length >= 4 && lower.Contains(localPart, StringComparison.Ordinal))
			{
				return true;
			}
		}

		return false;
	}

	private static bool HasRepeatedCharacterRun(string value, int threshold)
	{
		var streak = 1;
		for (var i = 1; i < value.Length; i++)
		{
			if (value[i] == value[i - 1])
			{
				streak++;
				if (streak >= threshold)
				{
					return true;
				}
			}
			else
			{
				streak = 1;
			}
		}

		return false;
	}
}
