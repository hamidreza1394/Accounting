namespace Faranou.Modules.Trade.Domain.Common;

/// <summary>Outcome of admitting one more current item under a per-case cap.</summary>
public enum CurrentCountCapDecision
{
    Admitted = 0,

    /// <summary>The cap is unknown or negative (for example a missing profile version): fail closed, never guess a default.</summary>
    CapUnavailable,

    /// <summary>The current count is unknown or negative: fail closed.</summary>
    CountUnavailable,

    /// <summary>The count already equals or exceeds the cap (also when a lowered profile left it above): never admit more.</summary>
    CapReached,
}

/// <summary>
/// The one pure rule behind every "maximum current X per ImportCase" setting of the company profile (D-086 items 1, 3.1 and
/// 4.1, D-123 items 11 and 12): admit one more only when the cap and the count are both known and the count is below the cap.
/// A cap of 0 admits nothing. The policies for Proformas and order registrations map this decision to their own issue enums.
/// </summary>
public static class CurrentCountCap
{
    public static CurrentCountCapDecision EvaluateOneMore(int? cap, int? current)
    {
        if (cap is not { } maximum || maximum < 0)
        {
            return CurrentCountCapDecision.CapUnavailable;
        }

        if (current is not { } count || count < 0)
        {
            return CurrentCountCapDecision.CountUnavailable;
        }

        return count < maximum ? CurrentCountCapDecision.Admitted : CurrentCountCapDecision.CapReached;
    }
}
