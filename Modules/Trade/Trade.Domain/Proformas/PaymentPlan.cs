using System.Collections.Immutable;

namespace Faranou.Modules.Trade.Domain.Proformas;

// Moved from Trade.Application (2026-11-29) so the Proforma aggregate can live in the domain layer.
// Construction stays restricted to PaymentPlanCalculator through InternalsVisibleTo(Trade.Application).

/// <summary>
/// Resolved stage. <see cref="Percent" /> is set only for plans defined by percentage. It has no public constructor and
/// no <c>init</c> accessor: a stage exists only inside a plan produced by <c>PaymentPlanCalculator.TryBuild</c> (Trade.Application).
/// </summary>
public sealed record PaymentPlanStage
{
    internal PaymentPlanStage(int sequence, string methodCode, decimal? percent, decimal amount)
    {
        Sequence = sequence;
        MethodCode = methodCode;
        Percent = percent;
        Amount = amount;
    }

    public int Sequence { get; }

    public string MethodCode { get; }

    public decimal? Percent { get; }

    public decimal Amount { get; }
}

/// <summary>
/// Validated, immutable payment plan whose stage amounts sum exactly to <see cref="FinalAmount" />.
/// </summary>
/// <remarks>
/// <see cref="Stages" /> is an <see cref="ImmutableArray{T}" /> built from a private copy: unlike a read-only wrapper around an array, no
/// cast (for example to <c>ICollection</c> and its <c>SyncRoot</c>) gives access to writable storage.
/// There is no public constructor and no <c>init</c> accessor, so an invalid plan cannot be built by hand or changed
/// with a <c>with</c> expression. The only way to obtain a plan is <c>PaymentPlanCalculator.TryBuild</c> (Trade.Application).
/// A stored plan is restored the same way, by calling <c>PaymentPlanCalculator.TryBuild</c> (Trade.Application) again with the stored
/// currency, final amount and stage inputs (percent for a percentage plan, amount for an amount plan); the stored stage
/// amounts must then be compared with the rebuilt ones by the code that reads them. No separate restore type exists yet
/// because nothing is stored yet.
/// </remarks>
public sealed record PaymentPlan
{
    internal PaymentPlan(string currencyCode, decimal finalAmount, ImmutableArray<PaymentPlanStage> stages)
    {
        CurrencyCode = currencyCode;
        FinalAmount = finalAmount;
        Stages = stages;
    }

    public string CurrencyCode { get; }

    public decimal FinalAmount { get; }

    public ImmutableArray<PaymentPlanStage> Stages { get; }
}
