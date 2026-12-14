using Faranou.Modules.Trade.Domain.Common;

namespace Faranou.Modules.Trade.Domain.Parties;

/// <summary>Company-scoped assignment of one business role to a counterparty (D-119, D-120).</summary>
public sealed class PartyRoleAssignment : TradeEntity
{
    private PartyRoleAssignment()
    {
    }

    internal PartyRoleAssignment(
        Guid tenantId,
        Guid companyId,
        Guid partyId,
        PartyRole role,
        Guid createdByUserId,
        DateTime createdAtUtc)
        : base(tenantId, companyId, createdByUserId, createdAtUtc)
    {
        PartyId = RequireIdentifier(partyId, nameof(partyId));
        if (!Enum.IsDefined(role))
        {
            throw new ArgumentOutOfRangeException(nameof(role));
        }

        Role = role;
    }

    public Guid PartyId { get; private set; }

    public PartyRole Role { get; private set; }
}
