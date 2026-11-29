namespace Faranou.Modules.Trade.Domain.ImportCases;

/// <summary>Machine-readable reason a product snapshot was refused. Never carries the rejected value.</summary>
public enum ImportCaseProductIssue
{
    None = 0,
    ProductMissing,
    CompanyMissing,
    CodeMissing,
    CodeTooLong,
    NameMissing,
    NameTooLong,
    HsCodeTooLong,
}

/// <summary>
/// The product of an ImportCase line as it was when it was put on the case: its identifier, owning company and a copy
/// of code, name and HS code. A later edit of the product master data never changes the case line or its history
/// (the case keeps what was agreed; TRADE_S3_ARCHITECTURE section 4). Lengths follow <c>Product</c>.
/// </summary>
public sealed record ImportCaseProduct
{
    public const int MaxCodeLength = 64;
    public const int MaxNameLength = 200;
    public const int MaxHsCodeLength = 16;

    private ImportCaseProduct(Guid productId, Guid companyId, string code, string name, string? hsCode)
    {
        ProductId = productId;
        CompanyId = companyId;
        Code = code;
        Name = name;
        HsCode = hsCode;
    }

    public Guid ProductId { get; }

    /// <summary>The company that owns the product, from the validated server-side store, never from a client body.</summary>
    public Guid CompanyId { get; }

    public string Code { get; }

    public string Name { get; }

    /// <summary>Kept as text to preserve formatting and leading zeroes, like <c>Product.HsCode</c>.</summary>
    public string? HsCode { get; }

    public static bool TryCreate(
        Guid productId,
        Guid companyId,
        string? code,
        string? name,
        string? hsCode,
        out ImportCaseProduct? product,
        out ImportCaseProductIssue issue)
    {
        product = null;
        var trimmedCode = code?.Trim();
        var trimmedName = name?.Trim();
        var trimmedHs = string.IsNullOrWhiteSpace(hsCode) ? null : hsCode.Trim();

        issue = productId == Guid.Empty ? ImportCaseProductIssue.ProductMissing
            : companyId == Guid.Empty ? ImportCaseProductIssue.CompanyMissing
            : string.IsNullOrEmpty(trimmedCode) ? ImportCaseProductIssue.CodeMissing
            : trimmedCode.Length > MaxCodeLength ? ImportCaseProductIssue.CodeTooLong
            : string.IsNullOrEmpty(trimmedName) ? ImportCaseProductIssue.NameMissing
            : trimmedName.Length > MaxNameLength ? ImportCaseProductIssue.NameTooLong
            : trimmedHs is { Length: > MaxHsCodeLength } ? ImportCaseProductIssue.HsCodeTooLong
            : ImportCaseProductIssue.None;

        if (issue != ImportCaseProductIssue.None)
        {
            return false;
        }

        product = new(productId, companyId, trimmedCode!, trimmedName!, trimmedHs);
        return true;
    }
}
