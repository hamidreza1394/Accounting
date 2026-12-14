using Faranou.Modules.Trade.Domain.Proformas;

namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>How a Proforma validity date moves between two states.</summary>
public enum ProformaValidityChange
{
    None = 0,
    Extended = 1,

    /// <summary>The new date is earlier than the old one. Whether this is allowed, and as which event, is not decided (owner decision).</summary>
    Shortened = 2,
}

/// <summary>Result of <see cref="ProformaChangeClassifier.Classify" />. A terms change and a validity change are reported independently.</summary>
public sealed record ProformaChangeResult(bool RequiresNewRevision, ProformaValidityChange Validity)
{
    public bool IsNoChange => !RequiresNewRevision && Validity == ProformaValidityChange.None;
}

/// <summary>
/// Pure, schema-free rule from the owner's Proforma decisions: a change of commercial terms creates a new Revision,
/// while extending only the validity date is a separate history event and creates none. Where the validity date is
/// stored (Header or Revision) is not decided here and this type does not need it.
/// </summary>
public static class ProformaChangeClassifier
{
    public static ProformaChangeResult Classify(
        ProformaCommercialTerms previous,
        DateOnly previousValidUntil,
        ProformaCommercialTerms proposed,
        DateOnly proposedValidUntil)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(proposed);

        var validity = proposedValidUntil.CompareTo(previousValidUntil) switch
        {
            > 0 => ProformaValidityChange.Extended,
            < 0 => ProformaValidityChange.Shortened,
            _ => ProformaValidityChange.None,
        };

        return new(!previous.HasSameTermsAs(proposed), validity);
    }
}
