namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>
/// Derived validity of a Proforma (D-123 items 1, 2 and 5). <c>ValidUntil</c> is a calendar date and the Proforma is
/// valid until the end of that day in <see cref="TradeBusinessCalendar" />. "Expired" is never stored: it is computed
/// from the date and server time on every read, so an extension (a later date) needs no status change.
/// Where <c>ValidUntil</c> is stored (A-1) is undecided and not modelled here.
/// </summary>
public static class ProformaValidity
{
    /// <exception cref="ArgumentException"><paramref name="utcNow" /> is not UTC.</exception>
    public static bool IsExpired(DateOnly validUntil, DateTime utcNow) =>
        TradeBusinessCalendar.GetBusinessDate(utcNow) > validUntil;

    /// <summary>
    /// Whether the validity date lets the Proforma count toward its import case's current-Proforma limit (D-086 3.1, D-123 items 5 and 12). The limit itself is not checked here.
    /// Only the validity dimension: other lifecycle states (for example cancellation) are decided by the aggregate.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="utcNow" /> is not UTC.</exception>
    public static bool IsCurrentByValidity(DateOnly validUntil, DateTime utcNow) => !IsExpired(validUntil, utcNow);
}
