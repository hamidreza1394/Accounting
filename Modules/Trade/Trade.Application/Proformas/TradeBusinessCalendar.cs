namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>
/// The calendar that decides which business day a server instant belongs to (D-123 item 1): Asia/Tehran for every
/// company. The user's or browser's clock is never the basis. The zone rules come from the operating system time zone
/// database, so past daylight saving time is applied correctly; a missing database fails closed with an exception
/// instead of falling back to a fixed offset.
/// </summary>
public static class TradeBusinessCalendar
{
    public const string TimeZoneId = "Asia/Tehran";

    private static readonly Lazy<TimeZoneInfo> Zone = new(() => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId));

    /// <summary>The Tehran calendar date of a server UTC instant.</summary>
    /// <exception cref="ArgumentException">The instant is not <see cref="DateTimeKind.Utc" />; it is refused, not guessed.</exception>
    public static DateOnly GetBusinessDate(DateTime utcNow)
    {
        if (utcNow.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("The server time must be UTC.", nameof(utcNow));
        }

        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(utcNow, Zone.Value));
    }
}
