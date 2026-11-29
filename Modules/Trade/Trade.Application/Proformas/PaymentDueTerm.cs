namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>The three due-date kinds of a payment stage (D-123 item 9).</summary>
public enum PaymentDueTermKind
{
    FixedDate = 1,
    DaysAfterEvent,
    OnEvent,
}

/// <summary>Machine-readable reason a due term was refused. Never reflects caller input.</summary>
public enum PaymentDueTermIssue
{
    None = 0,
    DateMissing,
    DaysNotPositive,
    DaysTooLarge,
    EventCodeMissing,
    EventCodeInvalid,
}

/// <summary>
/// When a payment stage is due (D-123 item 9): on a fixed date, a number of days after an event, or on a controlled
/// event. The list of controlled events is still undecided, so <see cref="EventCode" /> is only checked for its format
/// (an upper-case ASCII identifier) and is not matched against any business list; that list is added when decided.
/// Pure value with no setters; it exists only through the factories.
/// </summary>
public sealed record PaymentDueTerm
{
    /// <summary>Technical guard against absurd input (about one hundred years), not a business limit.</summary>
    public const int MaxDays = 36_500;

    public const int MaxEventCodeLength = 64;

    private PaymentDueTerm(PaymentDueTermKind kind, DateOnly? fixedDate, int? days, string? eventCode)
    {
        Kind = kind;
        FixedDate = fixedDate;
        Days = days;
        EventCode = eventCode;
    }

    public PaymentDueTermKind Kind { get; }

    /// <summary>Set only for <see cref="PaymentDueTermKind.FixedDate" />.</summary>
    public DateOnly? FixedDate { get; }

    /// <summary>Set only for <see cref="PaymentDueTermKind.DaysAfterEvent" />; always at least one.</summary>
    public int? Days { get; }

    /// <summary>Upper-case identifier; set for the two event kinds.</summary>
    public string? EventCode { get; }

    public static bool TryFixedDate(DateOnly date, out PaymentDueTerm? term, out PaymentDueTermIssue issue)
    {
        term = null;
        if (date == default)
        {
            issue = PaymentDueTermIssue.DateMissing;
            return false;
        }

        issue = PaymentDueTermIssue.None;
        term = new(PaymentDueTermKind.FixedDate, date, null, null);
        return true;
    }

    /// <summary>Zero days is not accepted: a stage due on the event itself uses <see cref="TryOnEvent" />.</summary>
    public static bool TryDaysAfterEvent(int days, string? eventCode, out PaymentDueTerm? term, out PaymentDueTermIssue issue)
    {
        term = null;
        if (days <= 0)
        {
            issue = PaymentDueTermIssue.DaysNotPositive;
            return false;
        }

        if (days > MaxDays)
        {
            issue = PaymentDueTermIssue.DaysTooLarge;
            return false;
        }

        if (!TryNormalizeEventCode(eventCode, out var code, out issue))
        {
            return false;
        }

        term = new(PaymentDueTermKind.DaysAfterEvent, null, days, code);
        return true;
    }

    public static bool TryOnEvent(string? eventCode, out PaymentDueTerm? term, out PaymentDueTermIssue issue)
    {
        term = null;
        if (!TryNormalizeEventCode(eventCode, out var code, out issue))
        {
            return false;
        }

        term = new(PaymentDueTermKind.OnEvent, null, null, code);
        return true;
    }

    private static bool TryNormalizeEventCode(string? eventCode, out string code, out PaymentDueTermIssue issue)
    {
        code = string.Empty;
        if (string.IsNullOrWhiteSpace(eventCode))
        {
            issue = PaymentDueTermIssue.EventCodeMissing;
            return false;
        }

        // The format is checked on the trimmed input before any case change: upper-casing first would turn some
        // non-ASCII letters (for example U+017F or U+0131) into ASCII and silently accept them.
        var candidate = eventCode.Trim();
        if (candidate.Length > MaxEventCodeLength || !char.IsAsciiLetter(candidate[0]) || !candidate.All(IsCodeCharacter))
        {
            issue = PaymentDueTermIssue.EventCodeInvalid;
            return false;
        }

        issue = PaymentDueTermIssue.None;
        code = candidate.ToUpperInvariant();
        return true;
    }

    private static bool IsCodeCharacter(char c) => char.IsAsciiLetterOrDigit(c) || c == '_';
}
