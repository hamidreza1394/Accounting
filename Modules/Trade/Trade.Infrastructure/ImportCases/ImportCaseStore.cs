using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faranou.Modules.Trade.Infrastructure.ImportCases;

/// <summary>
/// EF Core implementation of <see cref="IImportCaseStore" />. No global query filter exists (D-013), so
/// every query states the tenant and the company explicitly. Item history rows are insert-only (guarded),
/// removed lines keep their row, and every save carries the root row version for optimistic concurrency.
/// </summary>
internal sealed partial class ImportCaseStore(TradeDbContext database, ILogger<ImportCaseStore> logger)
    : IImportCaseStore
{
    private const string CaseNumberIndex = "UX_ImportCases_Tenant_Company_Number";

    public async Task<ImportCasePage> ListAsync(Guid tenantId, Guid companyId, ImportCaseListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = database.ImportCases.AsNoTracking()
            .Where(importCase => importCase.TenantId == tenantId && importCase.CompanyId == companyId);

        if (filter.Search is { } search && !string.IsNullOrWhiteSpace(search))
        {
            // The search matches the normalized number, so "fm-1008" finds "FM-1008/1". Contains is
            // translated with escaped wildcards, so % and _ match literally.
            var normalized = NormalizeSearch(search);
            query = query.Where(importCase => importCase.CaseNumberNormalized.Contains(normalized));
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(importCase => importCase.CaseNumberNormalized).ThenBy(importCase => importCase.Id)
            .Skip(filter.Skip).Take(filter.Take)
            .Select(importCase => new ImportCaseSummary(
                importCase.Id,
                importCase.CaseNumberDisplay,
                importCase.ProfileVersion,
                importCase.MaxItemsPerCase,
                importCase.CreatedByUserId,
                importCase.CreatedAtUtc,
                importCase.ReplacesImportCaseId,
                importCase.ItemsLockedByOrderRegistrationId,
                importCase.Items.Count(item => !item.IsDeleted)))
            .ToListAsync(cancellationToken);

        return new(items, totalCount);
    }

    public async Task<ImportCase?> FindAsync(Guid tenantId, Guid companyId, Guid importCaseId, CancellationToken cancellationToken)
    {
        // Items and ItemChanges are sibling collections: a single query joins them into a cross
        // product (rows = lines x history). Split queries keep both collections loaded without the
        // multiplication; the write side stays gated by the root RowVersion (same as PartyStore).
        var row = await database.ImportCases.AsNoTracking()
            .Include(importCase => importCase.Items.Where(item => !item.IsDeleted))
            .Include(importCase => importCase.ItemChanges)
            .AsSplitQuery()
            .SingleOrDefaultAsync(
                importCase => importCase.Id == importCaseId &&
                              importCase.TenantId == tenantId &&
                              importCase.CompanyId == companyId,
                cancellationToken);
        return row is null ? null : Rehydrate(row, "read");
    }

    public async Task<ImportCaseUpdateState?> FindForUpdateAsync(
        Guid tenantId, Guid companyId, Guid importCaseId, CancellationToken cancellationToken)
    {
        var row = await database.ImportCases
            .Include(importCase => importCase.Items)
            .Include(importCase => importCase.ItemChanges)
            .AsSplitQuery()
            .SingleOrDefaultAsync(
                importCase => importCase.Id == importCaseId &&
                              importCase.TenantId == tenantId &&
                              importCase.CompanyId == companyId,
                cancellationToken);
        if (row is null)
        {
            return null;
        }

        var importCase = Rehydrate(row, "read for update");
        return importCase is null ? null : new ImportCaseUpdateState(importCase, row.RowVersion.ToArray());
    }

    public Task<bool> CaseNumberExistsAsync(
        Guid tenantId, Guid companyId, string normalizedCaseNumber, Guid? excludingImportCaseId, CancellationToken cancellationToken) =>
        database.ImportCases.AsNoTracking().AnyAsync(
            importCase => importCase.TenantId == tenantId &&
                          importCase.CompanyId == companyId &&
                          importCase.CaseNumberNormalized == normalizedCaseNumber &&
                          (excludingImportCaseId == null || importCase.Id != excludingImportCaseId),
            cancellationToken);

    public async Task<ImportCaseSaveOutcome> AddAsync(ImportCase importCase, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(importCase);

        // The aggregate was created under the server-validated context; its ownership pair is stored as-is.
        var row = new ImportCaseRow
        {
            Id = importCase.Id,
            TenantId = importCase.TenantId,
            CompanyId = importCase.CompanyId,
            CaseNumberDisplay = importCase.CaseNumber.Display,
            CaseNumberNormalized = importCase.CaseNumber.Normalized,
            ProfileVersion = importCase.ProfileVersion,
            MaxItemsPerCase = importCase.MaxItemsPerCase,
            CreatedByUserId = importCase.CreatedByUserId,
            CreatedAtUtc = importCase.CreatedAtUtc,
            ReplacesImportCaseId = importCase.ReplacesImportCaseId,
            ReplacementReason = importCase.ReplacementReason,
            ReplacementEvidenceReference = importCase.ReplacementEvidenceReference,
            // The domain allows locking a fresh case before its first save (create → lock → save);
            // the row must carry that lock instead of silently storing the case as unlocked.
            // Unlocked aggregates keep both fields null (CK_ImportCases_Lock_TimePresence).
            ItemsLockedByOrderRegistrationId = importCase.ItemsLockedByOrderRegistrationId,
            ItemsLockedAtUtc = importCase.ItemsLockedAtUtc,
        };
        foreach (var item in importCase.Items)
        {
            row.Items.Add(ToItemRow(importCase, item));
        }

        foreach (var change in importCase.ItemHistory)
        {
            row.ItemChanges.Add(ToChangeRow(importCase, change));
        }

        database.ImportCases.Add(row);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return ImportCaseSaveOutcome.Saved;
        }
        catch (DbUpdateException exception) when (IsUnique(exception, CaseNumberIndex))
        {
            // Two concurrent cases with the same normalized number: the loser re-reads the winner.
            database.ChangeTracker.Clear();
            LogOutcome(logger, importCase.Id, "trade_case_number_duplicate", importCase.CompanyId);
            return ImportCaseSaveOutcome.DuplicateCaseNumber;
        }
    }

    public async Task<ImportCaseSaveOutcome> SaveChangesAsync(
        Guid tenantId,
        Guid companyId,
        ImportCase importCase,
        Guid actorUserId,
        DateTime occurredAtUtc,
        byte[] originalRowVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(importCase);
        if (actorUserId == Guid.Empty)
        {
            throw new ArgumentException("A non-empty user identifier is required.", nameof(actorUserId));
        }

        if (occurredAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Trade audit timestamps must be UTC.", nameof(occurredAtUtc));
        }

        if (importCase.TenantId != tenantId || importCase.CompanyId != companyId)
        {
            // A scope mismatch is a caller bug, not a data state: never write, fail closed loudly.
            throw new InvalidOperationException("The import case does not belong to the resolved tenant and company.");
        }

        var row = database.ImportCases.Local.FirstOrDefault(
            tracked => tracked.Id == importCase.Id && tracked.TenantId == tenantId && tracked.CompanyId == companyId);
        if (row is null)
        {
            row = await database.ImportCases
                .Include(tracked => tracked.Items)
                .Include(tracked => tracked.ItemChanges)
                .SingleOrDefaultAsync(
                    tracked => tracked.Id == importCase.Id &&
                               tracked.TenantId == tenantId &&
                               tracked.CompanyId == companyId,
                    cancellationToken);
        }

        if (row is null)
        {
            return ImportCaseSaveOutcome.NotFound;
        }

        // History rows are insert-only; refuse a save that would modify or delete one.
        TradeAppendOnlyGuard.EnsureInsertOnly<ImportCaseItemChangeRow>(database, "case item history");

        var activeRows = row.Items.Where(item => !item.IsDeleted).ToDictionary(item => item.LineNumber);
        var desired = importCase.Items.ToDictionary(item => item.LineNumber, item => item.Product);
        if (row.ItemsLockedByOrderRegistrationId is not null && !importCase.AreItemsLocked)
        {
            // No domain path removes the lock, so an aggregate that claims otherwise is not
            // reproducible from this row: never persist it (fail closed).
            LogOutcome(logger, importCase.Id, "trade_lock_removal_refused", companyId);
            throw new InvalidOperationException("The stored order-registration lock cannot be removed.");
        }

        // The immutability check keys on the STORED lock: the first lock must be able to persist the
        // valid edits that preceded it, while a line diff behind an existing lock cannot come from
        // the domain's methods and is refused (fail closed).
        if (row.ItemsLockedByOrderRegistrationId is not null && (activeRows.Count != desired.Count || activeRows.Any(pair =>
                !desired.TryGetValue(pair.Key, out var product) || !SameSnapshot(pair.Value, product))))
        {
            LogOutcome(logger, importCase.Id, "trade_items_locked_mutation_refused", companyId);
            throw new InvalidOperationException("A locked import case cannot change its lines.");
        }

        foreach (var (lineNumber, product) in desired)
        {
            if (!activeRows.TryGetValue(lineNumber, out var itemRow))
            {
                if (row.Items.Exists(tracked => tracked.LineNumber == lineNumber))
                {
                    // A removed line number was reused; that must never happen (the aggregate restores
                    // its counter from the highest line ever used).
                    throw new InvalidOperationException(
                        $"Import case line number {lineNumber} was already used and removed; line numbers are never reused.");
                }

                var newItemRow = new ImportCaseItemRow
                {
                    Id = Guid.NewGuid(),
                    TenantId = tenantId,
                    CompanyId = companyId,
                    CaseId = row.Id,
                    LineNumber = lineNumber,
                    ProductId = product.ProductId,
                    ProductCode = product.Code,
                    ProductName = product.Name,
                    ProductHsCode = product.HsCode,
                };
                // The row carries a client-generated key: Add() explicitly, or EF would treat the
                // newly discovered row as an existing one and update nothing (PartyStore pattern).
                // The navigation is updated first: DbSet.Add performs relationship fixup into the
                // tracked parent's collection, and a second manual Add would duplicate the row.
                row.Items.Add(newItemRow);
                database.ImportCaseItems.Add(newItemRow);
            }
            else if (!SameSnapshot(itemRow, product))
            {
                // Replacement keeps the line and its number; the change itself goes to the history below.
                itemRow.ProductId = product.ProductId;
                itemRow.ProductCode = product.Code;
                itemRow.ProductName = product.Name;
                itemRow.ProductHsCode = product.HsCode;
            }
        }

        foreach (var activeRow in activeRows.Values)
        {
            if (!desired.ContainsKey(activeRow.LineNumber))
            {
                // Soft removal keeps the row and its line number; the change goes to the history below.
                activeRow.IsDeleted = true;
            }
        }

        var storedSequenceCount = row.ItemChanges.Count;
        foreach (var change in importCase.ItemHistory.Skip(storedSequenceCount))
        {
            var newChangeRow = ToChangeRow(importCase, change);
            // Same as the item rows: client-generated keys must be inserted explicitly, and the
            // navigation is updated before DbSet.Add so the relationship fixup never duplicates it.
            row.ItemChanges.Add(newChangeRow);
            database.ImportCaseItemChanges.Add(newChangeRow);
        }

        row.ItemsLockedByOrderRegistrationId = importCase.ItemsLockedByOrderRegistrationId;
        row.ItemsLockedAtUtc = importCase.ItemsLockedAtUtc;
        row.UpdatedByUserId = actorUserId;
        row.UpdatedAtUtc = occurredAtUtc;

        // A save that only touches children (items or history) with the same actor, timestamp and
        // lock state would leave every root column unchanged, so EF would skip the root UPDATE and
        // its RowVersion check entirely and a concurrent lock could be missed. Forcing the audit
        // timestamp as modified guarantees the root UPDATE (and the concurrency token) on every save.
        database.Entry(row).Property(tracked => tracked.UpdatedAtUtc).IsModified = true;

        database.Entry(row).Property(tracked => tracked.RowVersion).OriginalValue = originalRowVersion;
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return ImportCaseSaveOutcome.Saved;
        }
        catch (DbUpdateConcurrencyException)
        {
            database.ChangeTracker.Clear();
            LogOutcome(logger, importCase.Id, "trade_concurrency_conflict", companyId);
            return ImportCaseSaveOutcome.ConcurrencyConflict;
        }
    }

    private static string NormalizeSearch(string search)
    {
        if (TradeDocumentNumber.TryCreate(search, out var number, out _))
        {
            return number.Normalized;
        }

        return search.Trim();
    }

    /// <summary>Rebuilds the domain aggregate from its rows; null on unreproducible data (fail closed).</summary>
    private ImportCase? Rehydrate(ImportCaseRow row, string purpose)
    {
        // The line order is part of the aggregate contract: lines come back in line-number order
        // regardless of the physical row order SQL Server returned.
        var currentItems = new List<(int LineNumber, ImportCaseProduct Product)>();
        foreach (var item in row.Items.Where(active => !active.IsDeleted).OrderBy(ordered => ordered.LineNumber))
        {
            if (!ImportCaseProduct.TryCreate(
                    item.ProductId, item.CompanyId, item.ProductCode, item.ProductName, item.ProductHsCode,
                    out var product, out _))
            {
                LogUnreadable(logger, row.Id, purpose, "item snapshot");
                return null;
            }

            currentItems.Add((item.LineNumber, product!));
        }

        var history = new List<ImportCaseItemChangeSeed>();
        foreach (var change in row.ItemChanges.OrderBy(ordered => ordered.Sequence))
        {
            if (!TryMapSnapshot(change.PreviousProductId, change.PreviousProductCode, change.PreviousProductName, change.PreviousProductHsCode, row.CompanyId, out var previous) ||
                !TryMapSnapshot(change.NewProductId, change.NewProductCode, change.NewProductName, change.NewProductHsCode, row.CompanyId, out var next))
            {
                LogUnreadable(logger, row.Id, purpose, "history snapshot");
                return null;
            }

            history.Add(new ImportCaseItemChangeSeed(
                change.Sequence,
                (ImportCaseItemChangeKind)change.Kind,
                change.LineNumber,
                previous,
                next,
                change.Reason,
                change.ActorUserId,
                change.OccurredAtUtc));
        }

        if (!ImportCase.TryRehydrate(
                row.Id, row.TenantId, row.CompanyId, row.CaseNumberDisplay, row.ProfileVersion, row.MaxItemsPerCase,
                row.ReplacesImportCaseId, row.ReplacementReason, row.ReplacementEvidenceReference,
                row.ItemsLockedByOrderRegistrationId, row.ItemsLockedAtUtc,
                currentItems, history, row.CreatedByUserId, row.CreatedAtUtc,
                out var importCase, out _))
        {
            LogUnreadable(logger, row.Id, purpose, "case state");
            return null;
        }

        return importCase;
    }

    /// <summary>
    /// Maps one stored history snapshot. <paramref name="productId" /> of null maps to no product
    /// (a line addition has no previous product, a removal has no new one); a present identifier that
    /// is not reproducible returns false (fail closed).
    /// </summary>
    private static bool TryMapSnapshot(
        Guid? productId,
        string? code,
        string? name,
        string? hsCode,
        Guid owningCompanyId,
        out ImportCaseProduct? product)
    {
        if (productId is null)
        {
            product = null;
            return true;
        }

        if (!ImportCaseProduct.TryCreate(productId.Value, owningCompanyId, code, name, hsCode, out var mapped, out _))
        {
            product = null;
            return false;
        }

        product = mapped;
        return true;
    }

    private static ImportCaseItemRow ToItemRow(ImportCase importCase, ImportCaseItem item) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = importCase.TenantId,
            CompanyId = importCase.CompanyId,
            CaseId = importCase.Id,
            LineNumber = item.LineNumber,
            ProductId = item.Product.ProductId,
            ProductCode = item.Product.Code,
            ProductName = item.Product.Name,
            ProductHsCode = item.Product.HsCode,
        };

    private static ImportCaseItemChangeRow ToChangeRow(ImportCase importCase, ImportCaseItemChange change) =>
        new()
        {
            Id = Guid.NewGuid(),
            TenantId = importCase.TenantId,
            CompanyId = importCase.CompanyId,
            CaseId = importCase.Id,
            Sequence = change.Sequence,
            Kind = (int)change.Kind,
            LineNumber = change.LineNumber,
            PreviousProductId = change.PreviousProduct?.ProductId,
            PreviousProductCode = change.PreviousProduct?.Code,
            PreviousProductName = change.PreviousProduct?.Name,
            PreviousProductHsCode = change.PreviousProduct?.HsCode,
            NewProductId = change.NewProduct?.ProductId,
            NewProductCode = change.NewProduct?.Code,
            NewProductName = change.NewProduct?.Name,
            NewProductHsCode = change.NewProduct?.HsCode,
            Reason = change.Reason,
            ActorUserId = change.ActorUserId,
            OccurredAtUtc = change.OccurredAtUtc,
        };

    private static bool SameSnapshot(ImportCaseItemRow row, ImportCaseProduct product) =>
        row.ProductId == product.ProductId &&
        string.Equals(row.ProductCode, product.Code, StringComparison.Ordinal) &&
        string.Equals(row.ProductName, product.Name, StringComparison.Ordinal) &&
        string.Equals(row.ProductHsCode, product.HsCode, StringComparison.Ordinal);

    private static bool IsUnique(DbUpdateException exception, string indexName) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 } sql &&
        sql.Message.Contains(indexName, StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trade import case {CaseId} write rejected: {Outcome} (company {CompanyId}).")]
    private static partial void LogOutcome(ILogger logger, Guid caseId, string outcome, Guid companyId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trade import case {CaseId} {Purpose} rejected: unreadable {Detail}.")]
    private static partial void LogUnreadable(ILogger logger, Guid caseId, string purpose, string detail);
}
