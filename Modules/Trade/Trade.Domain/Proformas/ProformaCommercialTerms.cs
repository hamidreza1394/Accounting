using Faranou.Modules.Trade.Domain.Units;

namespace Faranou.Modules.Trade.Domain.Proformas;

// Moved from Trade.Application (2026-11-29) together with PaymentPlan so the Proforma aggregate can live in the domain layer.

/// <summary>One goods line of the commercial terms. The quantity is the stored snapshot, so unit and factor are part of the comparison.</summary>
public sealed record ProformaLineTerms(string? HsCode, string? ProductName, TradeQuantitySnapshot Quantity, decimal UnitPrice)
{
    /// <summary>The product the line was written from, so a later edit or Revision does not ask for it again.</summary>
    public Guid ProductId { get; init; }
}

/// <summary>The commercial terms of a Proforma. A change in any of these is a new Revision; the validity date is not part of them.</summary>
public sealed record ProformaCommercialTerms(
    string CurrencyCode,
    string? IncotermCode,
    IReadOnlyList<ProformaLineTerms> Lines,
    PaymentPlan PaymentPlan)
{
    /// <summary>
    /// Whether <paramref name="other" /> carries the same commercial terms: currency, Incoterm, every line in order and the
    /// payment plan. Any difference is a new Revision (D-116 item 3); the validity date is not part of the terms.
    /// </summary>
    public bool HasSameTermsAs(ProformaCommercialTerms other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return TermsEqual(this, other);
    }

    private static bool TermsEqual(ProformaCommercialTerms a, ProformaCommercialTerms b)
    {
        if (!string.Equals(a.CurrencyCode, b.CurrencyCode, StringComparison.Ordinal)
            || !string.Equals(a.IncotermCode, b.IncotermCode, StringComparison.Ordinal)
            || a.Lines.Count != b.Lines.Count
            || !PlanEqual(a.PaymentPlan, b.PaymentPlan))
        {
            return false;
        }

        // Line order is part of the document, so a reordering counts as a change.
        for (var i = 0; i < a.Lines.Count; i++)
        {
            if (a.Lines[i] != b.Lines[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool PlanEqual(PaymentPlan a, PaymentPlan b)
    {
        if (!string.Equals(a.CurrencyCode, b.CurrencyCode, StringComparison.Ordinal)
            || a.FinalAmount != b.FinalAmount
            || a.Stages.Length != b.Stages.Length)
        {
            return false;
        }

        for (var i = 0; i < a.Stages.Length; i++)
        {
            if (a.Stages[i] != b.Stages[i])
            {
                return false;
            }
        }

        return true;
    }
}
