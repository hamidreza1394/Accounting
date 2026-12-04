namespace Faranou.Modules.Trade.Domain.ImportCases;

/// <summary>What happened to a line of an ImportCase.</summary>
public enum ImportCaseItemChangeKind
{
    None = 0,

    /// <summary>The line was put on the case, at creation or later.</summary>
    Added,

    /// <summary>The product of an existing line was exchanged for another product.</summary>
    Replaced,

    /// <summary>The line was taken off the case.</summary>
    Removed,
}

/// <summary>
/// One append-only history entry of the goods of an ImportCase (TRADE_S3_ARCHITECTURE section 4, D-086 item 4): the
/// previous and new product, the user, the time and the reason. Entries are created only by <see cref="ImportCase" />
/// and are never changed or removed.
/// </summary>
public sealed record ImportCaseItemChange
{
    internal ImportCaseItemChange(
        int sequence,
        ImportCaseItemChangeKind kind,
        int lineNumber,
        ImportCaseProduct? previousProduct,
        ImportCaseProduct? newProduct,
        string? reason,
        Guid actorUserId,
        DateTime occurredAtUtc)
    {
        Sequence = sequence;
        Kind = kind;
        LineNumber = lineNumber;
        PreviousProduct = previousProduct;
        NewProduct = newProduct;
        Reason = reason;
        ActorUserId = actorUserId;
        OccurredAtUtc = occurredAtUtc;
    }

    /// <summary>1, 2, 3, … in the order the changes happened on this case.</summary>
    public int Sequence { get; }

    public ImportCaseItemChangeKind Kind { get; }

    public int LineNumber { get; }

    /// <summary>Set for <see cref="ImportCaseItemChangeKind.Replaced" /> and <see cref="ImportCaseItemChangeKind.Removed" />.</summary>
    public ImportCaseProduct? PreviousProduct { get; }

    /// <summary>Set for <see cref="ImportCaseItemChangeKind.Added" /> and <see cref="ImportCaseItemChangeKind.Replaced" />.</summary>
    public ImportCaseProduct? NewProduct { get; }

    /// <summary>Required for every change after creation; empty only for lines put on the case when it was created.</summary>
    public string? Reason { get; }

    public Guid ActorUserId { get; }

    public DateTime OccurredAtUtc { get; }
}

/// <summary>
/// Persistence seed of one history entry: the raw stored fields of an append-only row, before validation.
/// Only <see cref="ImportCase.TryRehydrate" /> consumes it and turns it into a real, immutable
/// <see cref="ImportCaseItemChange" />, so the change type itself cannot be fabricated outside the aggregate.
/// </summary>
public sealed record ImportCaseItemChangeSeed(
    int Sequence,
    ImportCaseItemChangeKind Kind,
    int LineNumber,
    ImportCaseProduct? PreviousProduct,
    ImportCaseProduct? NewProduct,
    string? Reason,
    Guid ActorUserId,
    DateTime OccurredAtUtc);
