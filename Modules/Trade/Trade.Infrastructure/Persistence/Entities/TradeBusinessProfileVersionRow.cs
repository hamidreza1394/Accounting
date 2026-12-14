namespace Faranou.Modules.Trade.Infrastructure.Persistence.Entities;

/// <summary>
/// One immutable published version of a company's foreign-trade activity profile (S3-1; D-086 item 1,
/// D-123 items 8 and 11, D-124). Rows are append-only: there is no update or delete path anywhere, so a
/// published version can never change and earlier cases keep reading the version they were created under.
/// <c>TenantId</c> and <c>CompanyId</c> are independent identifiers written only from the server-validated
/// context; the table takes no foreign key to Core (D-090).
/// </summary>
public sealed class TradeBusinessProfileVersionRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    /// <summary>1, 2, 3, … unique inside the company; the highest version is the active one.</summary>
    public int ProfileVersion { get; internal set; }

    public int MaxItemsPerCase { get; internal set; }

    public int MaxItemsPerProforma { get; internal set; }

    public int MaxCurrentProformasPerCase { get; internal set; }

    public int MaxCurrentOrderRegistrationsPerCase { get; internal set; }

    public bool AllowProformaSellerChange { get; internal set; }

    public Guid CreatedByUserId { get; internal set; }

    public DateTime CreatedAtUtc { get; internal set; }

    /// <summary>SQL Server rowversion; the row is never updated, so it only proves the insert.</summary>
    public byte[] RowVersion { get; internal set; } = [];

    public List<TradeBusinessProfileIncotermRow> AllowedIncoterms { get; internal set; } = [];
}

/// <summary>
/// One allowed ICC Incoterms 2020 rule of one profile version. The list is always a non-empty subset of the
/// reference catalog; storing it per version keeps the published policy immutable like the rest of the version.
/// </summary>
public sealed class TradeBusinessProfileIncotermRow
{
    public Guid Id { get; internal set; }

    public Guid TenantId { get; internal set; }

    public Guid CompanyId { get; internal set; }

    public Guid ProfileVersionId { get; internal set; }

    /// <summary>Canonical catalog code, e.g. FOB, CIF, DAP.</summary>
    public string Code { get; internal set; } = string.Empty;
}
