namespace Faranou.Modules.Trade.Domain.Proformas;

/// <summary>Machine-readable reason a seller reference was refused. Never carries the rejected value.</summary>
public enum ProformaSellerIssue
{
    None = 0,
    PartyMissing,
    TenantMissing,
    CompanyMissing,
}

/// <summary>
/// The seller of a Proforma as read from the validated server-side Party store: the Party identifier and the tenant and
/// company that own it. Parties are company-owned (D-119), so the Proforma accepts only a seller of its own tenant and
/// company. The owner identifiers must come from the stored Party, never from a client body.
/// </summary>
public sealed record ProformaSeller
{
    private ProformaSeller(Guid partyId, Guid tenantId, Guid companyId)
    {
        PartyId = partyId;
        TenantId = tenantId;
        CompanyId = companyId;
    }

    public Guid PartyId { get; }

    public Guid TenantId { get; }

    public Guid CompanyId { get; }

    public static bool TryCreate(Guid partyId, Guid tenantId, Guid companyId, out ProformaSeller? seller, out ProformaSellerIssue issue)
    {
        seller = null;
        issue = partyId == Guid.Empty ? ProformaSellerIssue.PartyMissing
            : tenantId == Guid.Empty ? ProformaSellerIssue.TenantMissing
            : companyId == Guid.Empty ? ProformaSellerIssue.CompanyMissing
            : ProformaSellerIssue.None;
        if (issue != ProformaSellerIssue.None)
        {
            return false;
        }

        seller = new(partyId, tenantId, companyId);
        return true;
    }
}
