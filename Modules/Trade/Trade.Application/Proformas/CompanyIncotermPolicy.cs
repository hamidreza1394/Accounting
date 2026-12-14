using System.Collections.Immutable;
using Faranou.Modules.Trade.Application.ReferenceData;
using Faranou.Modules.Trade.Domain.Proformas;

namespace Faranou.Modules.Trade.Application.Proformas;

/// <summary>Machine-readable reason a company Incoterm list was refused. Never reflects caller input.</summary>
public enum CompanyIncotermPolicyIssue
{
    None = 0,

    /// <summary>No code was given. "No restriction" is <see cref="CompanyIncotermPolicy.CatalogDefault" />, not an empty list.</summary>
    Empty,

    /// <summary>A code is blank or not an ICC Incoterms 2020 rule in the reference catalog.</summary>
    UnknownCode,

    /// <summary>The same rule appears twice (case-insensitive); it is refused rather than silently merged.</summary>
    DuplicateCode,
}

/// <summary>
/// The Incoterm rules a company allows (D-123 item 8): always a subset of the ICC Incoterms 2020 catalog in
/// <see cref="TradeReferenceData.Incoterms" />. Pure value: where the list is stored (the business profile) and who may
/// change it are decided later.
/// </summary>
public sealed class CompanyIncotermPolicy : IIncotermAllowList
{
    private readonly HashSet<string> allowed;

    private CompanyIncotermPolicy(ImmutableArray<string> codes)
    {
        AllowedCodes = codes;
        allowed = new HashSet<string>(codes, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Every rule of the catalog: the policy of a company that has not restricted the list.</summary>
    public static CompanyIncotermPolicy CatalogDefault { get; } =
        new([.. TradeReferenceData.Incoterms.Select(incoterm => incoterm.Code)]);

    /// <summary>Canonical codes in catalog order.</summary>
    public ImmutableArray<string> AllowedCodes { get; }

    public bool IsAllowed(string? code) =>
        !string.IsNullOrWhiteSpace(code) && allowed.Contains(code.Trim());

    /// <summary>Builds a restricted list. The caller's collection is read once and not kept.</summary>
    public static bool TryCreate(
        IEnumerable<string?>? codes,
        out CompanyIncotermPolicy? policy,
        out CompanyIncotermPolicyIssue issue)
    {
        policy = null;
        issue = CompanyIncotermPolicyIssue.None;

        var chosen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var code in codes ?? [])
        {
            if (!TradeReferenceData.TryFindIncoterm(code?.Trim(), out var incoterm))
            {
                issue = CompanyIncotermPolicyIssue.UnknownCode;
                return false;
            }

            if (!chosen.Add(incoterm.Code))
            {
                issue = CompanyIncotermPolicyIssue.DuplicateCode;
                return false;
            }
        }

        if (chosen.Count == 0)
        {
            issue = CompanyIncotermPolicyIssue.Empty;
            return false;
        }

        policy = new([.. TradeReferenceData.Incoterms.Select(incoterm => incoterm.Code).Where(chosen.Contains)]);
        return true;
    }
}
