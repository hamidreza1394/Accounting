using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.Proformas;

namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>Machine-readable reason the current-Proforma cap refused a change. Never reflects caller input.</summary>
public enum CurrentProformaCapIssue
{
    None = 0,

    /// <summary>The cap of the case's recorded profile version is unknown or invalid; refused, never assumed (D-123 item 12).</summary>
    CapUnavailable,

    /// <summary>The number of current Proformas of the case could not be read reliably; refused, never assumed (D-123 item 12).</summary>
    CountUnavailable,

    /// <summary>One more current Proforma would exceed the cap of the case.</summary>
    CapReached,
}

/// <summary>How a change of a Proforma validity date affects the current count of its ImportCase.</summary>
public enum ProformaValidityChangeCapEffect
{
    None = 0,

    /// <summary>The Proforma was current or stays expired: the count of current Proformas does not grow.</summary>
    CountDoesNotGrow,

    /// <summary>An expired Proforma becomes current again: it needs one free place under the cap.</summary>
    BecomesCurrent,
}

/// <summary>
/// The cap on current Proformas of one ImportCase (D-086 items 1 and 3.1; owner's working name
/// <c>MaxCurrentProformasPerCase</c>) and its rule for expired Proformas (D-123 items 5 and 12):
/// an expired Proforma is not counted; making it current again (by a validity extension, by a Revision that also moves
/// <c>ValidUntil</c>, or by any other path) is allowed only when one more current Proforma stays within the cap. The
/// decision takes only the dates, the cap and the count, so a second approval or a recorded reason cannot bypass it;
/// those are separate conditions checked by their own owners (<see cref="ProformaValidityExtendedEvent" />).
/// Fail-closed: an unknown cap or an unreliable count refuses the change.
/// <para>
/// Pure decision only. The caller reads the cap from the profile version recorded on the case, counts the current
/// Proformas of the same case and records the change inside one transaction with concurrency control, so that two
/// extensions, or an extension and a new Proforma, cannot both pass (D-123 item 12, acceptance criterion 9). That
/// Persistence mechanism is not decided yet and is not modelled here.
/// </para>
/// </summary>
public static class ImportCaseCurrentProformaCap
{
    /// <summary>Whether one more Proforma may become current in the case.</summary>
    /// <param name="maxCurrentProformasPerCase">The cap from the case's recorded profile version; <see langword="null" /> when unknown.</param>
    /// <param name="currentProformasInCase">Current (not expired, not withdrawn) Proformas of the same case; <see langword="null" /> when not reliably known.</param>
    public static bool TryAdmitOneMore(int? maxCurrentProformasPerCase, int? currentProformasInCase, out CurrentProformaCapIssue issue)
    {
        issue = CurrentCountCap.EvaluateOneMore(maxCurrentProformasPerCase, currentProformasInCase) switch
        {
            CurrentCountCapDecision.CapUnavailable => CurrentProformaCapIssue.CapUnavailable,
            CurrentCountCapDecision.CountUnavailable => CurrentProformaCapIssue.CountUnavailable,
            CurrentCountCapDecision.CapReached => CurrentProformaCapIssue.CapReached,
            _ => CurrentProformaCapIssue.None,
        };
        return issue == CurrentProformaCapIssue.None;
    }

    /// <summary>
    /// Whether moving a Proforma validity date from <paramref name="previousValidUntil" /> to <paramref name="newValidUntil" />
    /// respects the cap of its case at server time <paramref name="utcNow" /> (Tehran business date, D-123 item 1).
    /// Only a change that makes an expired Proforma current again needs a free place; no other change makes the count grow. Whether a date may be
    /// shortened at all is a separate, undecided owner question (A-2) and is not decided here.
    /// </summary>
    /// <param name="currentProformasInCase">Current Proformas of the same case before the change; the expired Proforma itself is not among them.</param>
    /// <exception cref="ArgumentException"><paramref name="utcNow" /> is not UTC.</exception>
    public static bool TryAllowValidityChange(
        DateOnly previousValidUntil,
        DateOnly newValidUntil,
        DateTime utcNow,
        int? maxCurrentProformasPerCase,
        int? currentProformasInCase,
        out ProformaValidityChangeCapEffect effect,
        out CurrentProformaCapIssue issue)
    {
        var wasCurrent = ProformaValidity.IsCurrentByValidity(previousValidUntil, utcNow);
        var willBeCurrent = ProformaValidity.IsCurrentByValidity(newValidUntil, utcNow);

        if (wasCurrent || !willBeCurrent)
        {
            effect = ProformaValidityChangeCapEffect.CountDoesNotGrow;
            issue = CurrentProformaCapIssue.None;
            return true;
        }

        effect = ProformaValidityChangeCapEffect.BecomesCurrent;
        return TryAdmitOneMore(maxCurrentProformasPerCase, currentProformasInCase, out issue);
    }
}
