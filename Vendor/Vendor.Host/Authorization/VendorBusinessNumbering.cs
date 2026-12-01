using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>
/// Server-generated display numbers (D-127 §3): <c>CUS-0001</c>, <c>INS-0001</c>, <c>LIC-0001</c>.
/// Next value is MAX(numeric suffix of values matching <c>PREFIX-digits</c>) + 1. Uniqueness is still
/// arbitrated by the unique index; callers retry a bounded number of times on a unique violation,
/// and only for numbers the server generated.
/// </summary>
public static class VendorBusinessNumbering
{
    public const string CustomerPrefix = "CUS";
    public const string InstallationPrefix = "INS";
    public const string LicensePrefix = "LIC";
    public const int MaxGenerationAttempts = 3;
    private const int MaxSuffixDigits = 18;

    public static string Format(string prefix, long sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        ArgumentOutOfRangeException.ThrowIfLessThan(sequence, 1);
        return prefix + "-" + sequence.ToString("D4", CultureInfo.InvariantCulture);
    }

    /// <summary>Parses only exact <c>PREFIX-digits</c> values; anything else is ignored for numbering.</summary>
    public static bool TryParseSequence(string prefix, string? value, out long sequence)
    {
        sequence = 0;
        if (value is null || value.Length <= prefix.Length + 1 ||
            !value.StartsWith(prefix + "-", StringComparison.Ordinal))
            return false;
        var suffix = value.AsSpan(prefix.Length + 1);
        if (suffix.Length > MaxSuffixDigits) return false;
        foreach (var ch in suffix)
        {
            if (!char.IsAsciiDigit(ch)) return false;
        }

        return long.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out sequence);
    }

    public static string Next(string prefix, IEnumerable<string> existingValues)
    {
        long max = 0;
        foreach (var value in existingValues)
        {
            if (TryParseSequence(prefix, value, out var sequence) && sequence > max) max = sequence;
        }

        return Format(prefix, checked(max + 1));
    }

    /// <summary>
    /// Loads only candidate values (<c>LIKE 'PREFIX-[0-9]%'</c>, parameterized by EF) and returns the next number.
    /// <paramref name="attempt"/> &gt; 0 skips ahead so a retry after a concurrent insert does not reuse a value.
    /// </summary>
    public static async Task<string> NextAsync(
        IQueryable<string> values, string prefix, int attempt, CancellationToken cancellationToken)
    {
        var pattern = prefix + "-[0-9]%";
        var candidates = await values.Where(value => EF.Functions.Like(value, pattern)).ToListAsync(cancellationToken);
        long max = 0;
        foreach (var value in candidates)
        {
            if (TryParseSequence(prefix, value, out var sequence) && sequence > max) max = sequence;
        }

        return Format(prefix, checked(max + 1 + attempt));
    }
}
