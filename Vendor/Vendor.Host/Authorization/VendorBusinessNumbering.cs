using System.Globalization;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Server-generated display numbers (D-127 §3): <c>CUS-0001</c>, <c>LIC-0001</c> and, with a random part
/// (<see cref="WithRandomSuffix"/>), <c>INS-0001-K7Q2M9XB</c>.
/// Next value is MAX(numeric suffix of values matching <c>PREFIX-digits</c>) + 1. Uniqueness is still
/// arbitrated by the unique index; callers retry a bounded number of times on a unique violation,
/// and only for numbers the server generated. For installations the whole code is unique, not the number in it:
/// two concurrent creates may share a number.
/// </summary>
/// <remarks>
/// Generation and parsing share one cap (<see cref="MaxSuffixDigits"/> = 9 digits). An EXPLICIT client value
/// in the server pattern is accepted only with at most <see cref="MaxExplicitSuffixDigits"/> (6) digits
/// (<see cref="IsReservedExplicitNumber"/>), so explicit values can never come near the generation ceiling
/// and poison it (e.g. an explicit <c>CUS-999999999</c> would otherwise exhaust auto-numbering). The prefix
/// is matched case-insensitively to mirror SQL Server's default collation on the unique index.
/// </remarks>
public static class VendorBusinessNumbering
{
    public const string CustomerPrefix = "CUS";
    public const string InstallationPrefix = "INS";
    public const string LicensePrefix = "LIC";
    public const int MaxGenerationAttempts = 3;
    public const int MaxSuffixDigits = 9;
    public const int MaxExplicitSuffixDigits = 6;
    public const long MaxSequence = 999_999_999;
    /// <summary>No 0/O, 1/I/L or U: the code is read aloud and typed into the customer installer.</summary>
    private const string SuffixAlphabet = "ABCDEFGHJKMNPQRSTVWXYZ23456789";
    private const int RandomSuffixLength = 8;

    /// <summary>
    /// <c>INS-0001-K7Q2M9XB</c>. The installation code is the identity every signed file carries (D-161). A plain
    /// counter starts again when the Vendor database is rebuilt, and a file signed for a new customer would then
    /// be accepted by an earlier customer's installation; the random part prevents that.
    /// </summary>
    public static string WithRandomSuffix(string installationNumber) =>
        installationNumber + "-" + RandomNumberGenerator.GetString(SuffixAlphabet, RandomSuffixLength);

    public static string Format(string prefix, long sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sequence, MaxSequence);
        return prefix + "-" + sequence.ToString("D4", CultureInfo.InvariantCulture);
    }

    private static bool TrySplitDigits(string prefix, string? value, out ReadOnlySpan<char> suffix)
    {
        suffix = default;
        if (value is null || value.Length <= prefix.Length + 1 ||
            !value.StartsWith(prefix + "-", StringComparison.OrdinalIgnoreCase))
            return false;
        suffix = value.AsSpan(prefix.Length + 1);
        var separator = suffix.Length - RandomSuffixLength - 1;
        if (separator > 0 && prefix == InstallationPrefix && suffix[separator] == '-' &&
            suffix[(separator + 1)..].IndexOfAnyExcept(SuffixAlphabet) < 0)
            suffix = suffix[..separator];
        foreach (var ch in suffix)
        {
            if (!char.IsAsciiDigit(ch)) return false;
        }

        return true;
    }

    /// <summary>Parses only <c>PREFIX-digits</c> values with at most <see cref="MaxSuffixDigits"/> digits.</summary>
    public static bool TryParseSequence(string prefix, string? value, out long sequence)
    {
        sequence = 0;
        if (!TrySplitDigits(prefix, value, out var suffix) || suffix.Length > MaxSuffixDigits) return false;
        return long.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out sequence);
    }

    /// <summary>
    /// True when an explicit (client-supplied) value uses the server pattern <c>PREFIX-digits</c> with more than
    /// <see cref="MaxExplicitSuffixDigits"/> digits; such values are reserved for server generation.
    /// </summary>
    public static bool IsReservedExplicitNumber(string prefix, string? value) =>
        TrySplitDigits(prefix, value, out var suffix) && suffix.Length > MaxExplicitSuffixDigits;

    /// <summary>Next number after the given values; NULL when the sequence is exhausted.</summary>
    public static string? Next(string prefix, IEnumerable<string> existingValues, int attempt = 0)
    {
        long max = 0;
        foreach (var value in existingValues)
        {
            if (TryParseSequence(prefix, value, out var sequence) && sequence > max) max = sequence;
        }

        var next = max + 1 + attempt;
        return next > MaxSequence ? null : Format(prefix, next);
    }

    /// <summary>
    /// Loads only candidate values (<c>LIKE 'PREFIX-[0-9]%'</c>, parameterized by EF) and returns the next number,
    /// or NULL when the sequence is exhausted. <paramref name="attempt"/> &gt; 0 skips ahead so a retry after a
    /// concurrent insert does not reuse a value even under snapshot isolation.
    /// </summary>
    public static async Task<string?> NextAsync(
        IQueryable<string> values, string prefix, int attempt, CancellationToken cancellationToken)
    {
        var pattern = prefix + "-[0-9]%";
        var candidates = await values.Where(value => EF.Functions.Like(value, pattern)).ToListAsync(cancellationToken);
        return Next(prefix, candidates, attempt);
    }
}
