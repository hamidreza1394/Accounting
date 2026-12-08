using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Domain.Units;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Faranou.Modules.Trade.Infrastructure.Proformas;

/// <summary>
/// EF Core implementation of <see cref="IProformaStore" />. No global query filter exists (D-013), so every query
/// states the tenant and the company explicitly. A finalized Revision and its lines and stages are immutable: the
/// store replaces the children of the current Draft Revision only, and fails closed when a save would touch a
/// finalized Revision or any earlier Revision (A-3).
/// </summary>
internal sealed partial class ProformaStore(TradeDbContext database, ILogger<ProformaStore> logger)
    : IProformaStore
{
    private const string NumberIndex = "UX_Proformas_Tenant_Company_Number";
    private const int MaxReadAttempts = 5;
    private const int LockTimeoutError = 51000;

    public async Task<ProformaPage> ListAsync(Guid tenantId, Guid companyId, ProformaListFilter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = database.Proformas.AsNoTracking()
            .Where(proforma => proforma.TenantId == tenantId && proforma.CompanyId == companyId);

        if (filter.ImportCaseId is { } importCaseId)
        {
            query = query.Where(proforma => proforma.ImportCaseId == importCaseId);
        }

        if (filter.Search is { } search && !string.IsNullOrWhiteSpace(search))
        {
            var normalized = NormalizeSearch(search);
            query = query.Where(proforma => proforma.ProformaNumberNormalized.Contains(normalized));
        }

        // The effective validity is the latest Revision's date (A-1); a date equal to today is still current.
        if (filter.Validity != ProformaValidityFilter.All)
        {
            var today = filter.Today;
            var wantsCurrent = filter.Validity == ProformaValidityFilter.Current;
            query = query.Where(proforma => (proforma.Revisions.OrderByDescending(revision => revision.RevisionNumber)
                .Select(revision => revision.ValidUntil).FirstOrDefault() >= today) == wantsCurrent);
        }

        var totalCount = await query.CountAsync(cancellationToken);
        var rows = await query
            .OrderBy(proforma => proforma.ProformaNumberNormalized)
            .ThenBy(proforma => proforma.Id)
            .Skip(filter.Skip).Take(filter.Take)
            .Select(proforma => new
            {
                proforma.Id,
                proforma.ProformaNumberDisplay,
                proforma.ImportCaseId,
                proforma.SellerPartyId,
                proforma.Status,
                proforma.CreatedByUserId,
                proforma.CreatedAtUtc,
                proforma.UpdatedByUserId,
                proforma.UpdatedAtUtc,
                CurrentRevisionNumber = proforma.Revisions.OrderByDescending(revision => revision.RevisionNumber)
                    .Select(revision => revision.RevisionNumber).FirstOrDefault(),
                ValidUntil = proforma.Revisions.OrderByDescending(revision => revision.RevisionNumber)
                    .Select(revision => revision.ValidUntil).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);

        var items = rows
            .Select(row => new ProformaSummary(
                row.Id,
                row.ProformaNumberDisplay,
                row.ImportCaseId,
                row.SellerPartyId,
                ((ProformaStatus)row.Status).ToString(),
                row.CurrentRevisionNumber,
                row.ValidUntil,
                row.ValidUntil < filter.Today,
                row.CreatedByUserId,
                row.CreatedAtUtc,
                row.UpdatedByUserId,
                row.UpdatedAtUtc))
            .ToList();

        return new(items, totalCount);
    }

    public async Task<Proforma?> FindAsync(Guid tenantId, Guid companyId, Guid proformaId, CancellationToken cancellationToken)
    {
        var row = await ReadRowAsync(tenantId, companyId, proformaId, asNoTracking: true, cancellationToken);
        return row is null ? null : Rehydrate(row, "read");
    }

    public async Task<ProformaUpdateState?> FindForUpdateAsync(
        Guid tenantId, Guid companyId, Guid proformaId, CancellationToken cancellationToken)
    {
        var row = await ReadRowAsync(tenantId, companyId, proformaId, asNoTracking: false, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var proforma = Rehydrate(row, "read for update");
        return proforma is null ? null : new ProformaUpdateState(proforma, row.RowVersion.ToArray());
    }

    public async Task<ProformaUpdateState?> FindWithRowVersionAsync(
        Guid tenantId, Guid companyId, Guid proformaId, CancellationToken cancellationToken)
    {
        // The detail DTO carries the root RowVersion so the form can send it back on the next write (the same
        // contract as Party/Product); a read must not be tracked, so this is a separate read path.
        var row = await ReadRowAsync(tenantId, companyId, proformaId, asNoTracking: true, cancellationToken);
        if (row is null)
        {
            return null;
        }

        var proforma = Rehydrate(row, "read with row version");
        return proforma is null ? null : new ProformaUpdateState(proforma, row.RowVersion.ToArray());
    }

    /// <summary>
    /// Reads the aggregate as one moment of the database. The split query runs several statements, and every write
    /// updates the root row (see <see cref="SaveChangesAsync" />), so an unchanged root RowVersion after the last
    /// statement proves that no write was committed in between. Otherwise the read starts again. This needs no
    /// long-held locks (REPEATABLE READ could deadlock with a writer) and no snapshot isolation on the database.
    /// </summary>
    private async Task<ProformaRow?> ReadRowAsync(
        Guid tenantId, Guid companyId, Guid proformaId, bool asNoTracking, CancellationToken cancellationToken)
    {
        var root = database.Proformas.Where(
            proforma => proforma.Id == proformaId && proforma.TenantId == tenantId && proforma.CompanyId == companyId);
        var query = root
            .Include(proforma => proforma.Revisions.OrderBy(revision => revision.RevisionNumber))
            .ThenInclude(revision => revision.Lines.OrderBy(line => line.LineNumber))
            .Include(proforma => proforma.Revisions)
            .ThenInclude(revision => revision.Stages.OrderBy(stage => stage.StageNumber))
            .Include(proforma => proforma.Revisions)
            .ThenInclude(revision => revision.ValidityChanges)
            .AsSplitQuery();
        var readable = asNoTracking ? query.AsNoTracking() : query;

        for (var attempt = 0; attempt < MaxReadAttempts; attempt++)
        {
            var row = await readable.SingleOrDefaultAsync(cancellationToken);
            if (row is null)
            {
                return null;
            }

            var current = await root.AsNoTracking().Select(proforma => proforma.RowVersion)
                .SingleOrDefaultAsync(cancellationToken);
            if (current is not null && current.AsSpan().SequenceEqual(row.RowVersion))
            {
                return row;
            }

            // A tracked row would be returned unchanged by the next query (identity resolution).
            database.ChangeTracker.Clear();
        }

        throw new InvalidOperationException("The Proforma kept changing while it was read.");
    }

    public Task<bool> NumberExistsAsync(
        Guid tenantId, Guid companyId, string normalizedNumber, Guid? excludingProformaId, CancellationToken cancellationToken) =>
        database.Proformas.AsNoTracking().AnyAsync(
            proforma => proforma.TenantId == tenantId &&
                          proforma.CompanyId == companyId &&
                          proforma.ProformaNumberNormalized == normalizedNumber &&
                          (excludingProformaId == null || proforma.Id != excludingProformaId),
            cancellationToken);

    public async Task<int> CountCurrentByCaseAsync(
        Guid tenantId, Guid companyId, Guid importCaseId, DateOnly today, Guid? excludingProformaId, CancellationToken cancellationToken)
    {
        var rows = await (
            from proforma in database.Proformas.AsNoTracking()
            where proforma.TenantId == tenantId &&
                  proforma.CompanyId == companyId &&
                  proforma.ImportCaseId == importCaseId &&
                  (excludingProformaId == null || proforma.Id != excludingProformaId)
            join revision in database.ProformaRevisions.AsNoTracking()
                on new { proforma.TenantId, proforma.CompanyId, ProformaId = proforma.Id }
                equals new { revision.TenantId, revision.CompanyId, revision.ProformaId }
            select new { proforma.Id, revision.RevisionNumber, revision.ValidUntil })
            .ToListAsync(cancellationToken);

        return rows
            .GroupBy(row => row.Id)
            .Count(group => group.OrderByDescending(row => row.RevisionNumber).First().ValidUntil >= today);
    }

    private bool _saveRefused;

    public async Task<T> ExecuteInCaseScopeAsync<T>(
        Guid tenantId, Guid companyId, Guid importCaseId, Func<Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);

        // An application lock owned by the transaction: it covers a case that has no Proforma row to lock yet.
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        var resource = $"trade-proforma-cap:{tenantId:N}:{companyId:N}:{importCaseId:N}";
        try
        {
            // -1 is the timeout of sp_getapplock; every other failure keeps its own error number.
            await database.Database.ExecuteSqlInterpolatedAsync(
                $"""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 15000;
                IF @result = -1 THROW 51000, 'The Proforma cap lock timed out.', 1;
                IF @result < 0 THROW 51002, 'The Proforma cap lock was not granted.', 1;
                """,
                cancellationToken);
        }
        catch (SqlException exception) when (exception.Number == LockTimeoutError)
        {
            LogLockTimeout(logger, importCaseId, companyId);
            throw new ProformaCaseLockTimeoutException("The Proforma case lock was not granted in time.", exception);
        }

        _saveRefused = false;
        var result = await work();
        // A refused save may have run some of its statements: EF has no savepoint to undo them when the
        // connection uses MARS, so the whole case transaction is rolled back instead of committed.
        if (_saveRefused)
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        else
        {
            await transaction.CommitAsync(cancellationToken);
        }

        return result;
    }

    public async Task<ProformaSaveOutcome> AddAsync(Proforma proforma, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proforma);

        var row = new ProformaRow
        {
            Id = proforma.Id,
            TenantId = proforma.TenantId,
            CompanyId = proforma.CompanyId,
            ImportCaseId = proforma.ImportCaseId,
            ProformaNumberDisplay = proforma.Number.Display,
            ProformaNumberNormalized = proforma.Number.Normalized,
            SellerPartyId = proforma.SellerPartyId,
            MaxItemsPerProforma = proforma.MaxItemsPerProforma,
            Status = (int)proforma.Status,
            CreatedByUserId = proforma.CreatedByUserId,
            CreatedAtUtc = proforma.CreatedAtUtc,
            UpdatedByUserId = proforma.UpdatedByUserId,
            UpdatedAtUtc = proforma.UpdatedAtUtc,
        };

        foreach (var revision in proforma.Revisions)
        {
            row.Revisions.Add(ToRevisionRow(proforma, revision));
        }

        database.Proformas.Add(row);
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return ProformaSaveOutcome.Saved;
        }
        catch (DbUpdateException exception) when (IsUnique(exception, NumberIndex))
        {
            _saveRefused = true;
            database.ChangeTracker.Clear();
            LogOutcome(logger, proforma.Id, "trade_proforma_number_duplicate", proforma.CompanyId);
            return ProformaSaveOutcome.DuplicateNumber;
        }
    }

    public async Task<ProformaSaveOutcome> SaveChangesAsync(
        Guid tenantId,
        Guid companyId,
        Proforma proforma,
        Guid actorUserId,
        DateTime occurredAtUtc,
        byte[] originalRowVersion,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(proforma);
        if (actorUserId == Guid.Empty)
        {
            throw new ArgumentException("A non-empty user identifier is required.", nameof(actorUserId));
        }

        if (occurredAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("Trade audit timestamps must be UTC.", nameof(occurredAtUtc));
        }

        if (proforma.TenantId != tenantId || proforma.CompanyId != companyId)
        {
            throw new InvalidOperationException("The Proforma does not belong to the resolved tenant and company.");
        }

        var row = database.Proformas.Local.FirstOrDefault(
            tracked => tracked.Id == proforma.Id && tracked.TenantId == tenantId && tracked.CompanyId == companyId);
        if (row is null)
        {
            row = await database.Proformas
                .Include(tracked => tracked.Revisions.OrderBy(revision => revision.RevisionNumber))
                .ThenInclude(revision => revision.Lines.OrderBy(line => line.LineNumber))
                .Include(tracked => tracked.Revisions)
                .ThenInclude(revision => revision.Stages.OrderBy(stage => stage.StageNumber))
                .Include(tracked => tracked.Revisions)
                .ThenInclude(revision => revision.ValidityChanges)
                .AsSplitQuery()
                .SingleOrDefaultAsync(
                    tracked => tracked.Id == proforma.Id &&
                               tracked.TenantId == tenantId &&
                               tracked.CompanyId == companyId,
                    cancellationToken);
        }

        if (row is null)
        {
            return ProformaSaveOutcome.NotFound;
        }

        var stored = row.Revisions.OrderBy(revision => revision.RevisionNumber).ToList();
        var desired = proforma.Revisions.ToList();
        if (desired.Count < stored.Count)
        {
            LogOutcome(logger, proforma.Id, "trade_proforma_revision_removal_refused", companyId);
            throw new InvalidOperationException("A Proforma Revision can never be removed.");
        }

        var storedById = stored.ToDictionary(revision => revision.Id);
        foreach (var revision in desired)
        {
            if (!storedById.TryGetValue(revision.Id, out var storedRevision))
            {
                continue;
            }

            if (storedRevision.IsFinalized)
            {
                // A finalized Revision is immutable, including its lines and stages (A-3, P-5).
                EnsureFinalizedRevisionUnchanged(proforma, revision, storedRevision);
                continue;
            }

            if (!ReferenceEquals(storedRevision, stored[^1]))
            {
                LogOutcome(logger, proforma.Id, "trade_proforma_history_change_refused", companyId);
                throw new InvalidOperationException("Only the current Draft Revision of a Proforma can change.");
            }

            storedRevision.ValidUntil = revision.ValidUntil;
            storedRevision.CurrencyCode = revision.Terms.CurrencyCode;
            storedRevision.IncotermCode = revision.Terms.IncotermCode;
            storedRevision.FinalAmount = revision.Terms.PaymentPlan.FinalAmount;
            storedRevision.Reason = revision.Reason;
            storedRevision.IsFinalized = revision.IsFinalized;
            storedRevision.FinalizedByUserId = revision.FinalizedByUserId;
            storedRevision.FinalizedAtUtc = revision.FinalizedAtUtc;
            ReplaceChildren(proforma, revision, storedRevision);
        }

        var desiredIds = desired.Select(revision => revision.Id).ToHashSet();
        foreach (var storedRevision in stored)
        {
            if (!desiredIds.Contains(storedRevision.Id))
            {
                LogOutcome(logger, proforma.Id, "trade_proforma_revision_removal_refused", companyId);
                throw new InvalidOperationException("A Proforma Revision can never be removed.");
            }
        }

        foreach (var revision in desired.Where(revision => !storedById.ContainsKey(revision.Id)))
        {
            row.Revisions.Add(ToRevisionRow(proforma, revision));
        }

        // The history is append-only: only entries that are not stored yet are inserted, in the same SaveChanges
        // (one transaction) as the date they describe.
        var recorded = stored.SelectMany(revision => revision.ValidityChanges).Select(change => change.Id).ToHashSet();
        foreach (var change in proforma.ValidityChanges.Where(change => !recorded.Contains(change.Id)))
        {
            database.ProformaValidityChanges.Add(new ProformaValidityChangeRow
            {
                Id = change.Id,
                TenantId = tenantId,
                CompanyId = companyId,
                ProformaId = proforma.Id,
                RevisionId = change.RevisionId,
                PreviousValidUntil = change.PreviousValidUntil,
                NewValidUntil = change.NewValidUntil,
                Reason = change.Reason,
                ChangedByUserId = change.ChangedByUserId,
                ChangedAtUtc = change.ChangedAtUtc,
                Sequence = change.Sequence,
            });
        }

        row.Status = (int)proforma.Status;
        row.UpdatedByUserId = actorUserId;
        row.UpdatedAtUtc = occurredAtUtc;

        // A save that only touches children or the status would leave the root's rowversion untouched; forcing
        // the audit timestamp as modified guarantees the root UPDATE (and the concurrency token) on every save.
        database.Entry(row).Property(tracked => tracked.UpdatedAtUtc).IsModified = true;
        database.Entry(row).Property(tracked => tracked.RowVersion).OriginalValue = originalRowVersion;
        try
        {
            await database.SaveChangesAsync(cancellationToken);
            return ProformaSaveOutcome.Saved;
        }
        catch (DbUpdateConcurrencyException)
        {
            _saveRefused = true;
            database.ChangeTracker.Clear();
            LogOutcome(logger, proforma.Id, "trade_concurrency_conflict", companyId);
            return ProformaSaveOutcome.ConcurrencyConflict;
        }
    }

    private static void EnsureFinalizedRevisionUnchanged(
        Proforma proforma, Domain.Proformas.ProformaRevision revision, ProformaRevisionRow storedRevision)
    {
        if (storedRevision.ValidUntil != revision.ValidUntil ||
            !string.Equals(storedRevision.CurrencyCode, revision.Terms.CurrencyCode, StringComparison.Ordinal) ||
            !string.Equals(storedRevision.IncotermCode, revision.Terms.IncotermCode, StringComparison.Ordinal) ||
            storedRevision.FinalAmount != revision.Terms.PaymentPlan.FinalAmount ||
            !string.Equals(storedRevision.Reason, revision.Reason, StringComparison.Ordinal) ||
            storedRevision.IsFinalized != revision.IsFinalized ||
            storedRevision.FinalizedByUserId != revision.FinalizedByUserId ||
            storedRevision.FinalizedAtUtc != revision.FinalizedAtUtc)
        {
            throw new InvalidOperationException("A finalized Proforma Revision is immutable.");
        }

        var storedLines = storedRevision.Lines.OrderBy(line => line.LineNumber).ToList();
        var desiredLines = revision.Terms.Lines.ToList();
        if (storedLines.Count != desiredLines.Count)
        {
            throw new InvalidOperationException("A finalized Proforma Revision is immutable.");
        }

        for (var i = 0; i < storedLines.Count; i++)
        {
            var line = desiredLines[i];
            var stored = storedLines[i];
            if (stored.LineNumber != i + 1 ||
                stored.ProductId != line.ProductId ||
                !string.Equals(stored.ProductName, line.ProductName, StringComparison.Ordinal) ||
                !string.Equals(stored.ProductHsCode, line.HsCode, StringComparison.Ordinal) ||
                stored.TradeQuantity != line.Quantity.TradeQuantity ||
                stored.BaseQuantity != line.Quantity.BaseQuantity ||
                stored.ConversionFactor != line.Quantity.ConversionFactor ||
                stored.RoundingDecimals != line.Quantity.RoundingDecimals ||
                stored.RoundingMode != (int)line.Quantity.RoundingMode ||
                stored.UnitPrice != line.UnitPrice)
            {
                throw new InvalidOperationException("A finalized Proforma Revision is immutable.");
            }
        }

        var storedStages = storedRevision.Stages.OrderBy(stage => stage.StageNumber).ToList();
        if (storedStages.Count != revision.Terms.PaymentPlan.Stages.Length)
        {
            throw new InvalidOperationException("A finalized Proforma Revision is immutable.");
        }

        for (var i = 0; i < storedStages.Count; i++)
        {
            var stage = revision.Terms.PaymentPlan.Stages[i];
            var stored = storedStages[i];
            if (stored.StageNumber != stage.Sequence ||
                !string.Equals(stored.MethodCode, stage.MethodCode, StringComparison.Ordinal) ||
                stored.Percent != stage.Percent ||
                stored.Amount != stage.Amount)
            {
                throw new InvalidOperationException("A finalized Proforma Revision is immutable.");
            }
        }
    }

    private void ReplaceChildren(Proforma proforma, Domain.Proformas.ProformaRevision revision, ProformaRevisionRow row)
    {
        foreach (var line in row.Lines.ToList())
        {
            row.Lines.Remove(line);
            database.ProformaRevisionLines.Remove(line);
        }

        foreach (var stage in row.Stages.ToList())
        {
            row.Stages.Remove(stage);
            database.ProformaRevisionPaymentStages.Remove(stage);
        }

        var lineNumber = 1;
        foreach (var line in revision.Terms.Lines)
        {
            row.Lines.Add(new ProformaRevisionLineRow
            {
                Id = Guid.NewGuid(),
                TenantId = proforma.TenantId,
                CompanyId = proforma.CompanyId,
                ProformaId = proforma.Id,
                RevisionId = row.Id,
                LineNumber = lineNumber++,
                ProductId = line.ProductId,
                ProductName = line.ProductName!,
                ProductHsCode = line.HsCode,
                TradeUnitCode = line.Quantity.TradeUnitCode,
                TradeQuantity = line.Quantity.TradeQuantity,
                BaseUnitCode = line.Quantity.BaseUnitCode,
                ConversionFactor = line.Quantity.ConversionFactor,
                BaseQuantity = line.Quantity.BaseQuantity,
                RoundingDecimals = line.Quantity.RoundingDecimals,
                RoundingMode = (int)line.Quantity.RoundingMode,
                UnitPrice = line.UnitPrice,
            });
        }

        foreach (var stage in revision.Terms.PaymentPlan.Stages)
        {
            row.Stages.Add(new ProformaRevisionPaymentStageRow
            {
                Id = Guid.NewGuid(),
                TenantId = proforma.TenantId,
                CompanyId = proforma.CompanyId,
                ProformaId = proforma.Id,
                RevisionId = row.Id,
                StageNumber = stage.Sequence,
                MethodCode = stage.MethodCode,
                Percent = stage.Percent,
                Amount = stage.Amount,
            });
        }
    }

    private static ProformaRevisionRow ToRevisionRow(Proforma proforma, Domain.Proformas.ProformaRevision revision)
    {
        var row = new ProformaRevisionRow
        {
            Id = revision.Id,
            TenantId = proforma.TenantId,
            CompanyId = proforma.CompanyId,
            ProformaId = proforma.Id,
            RevisionNumber = revision.RevisionNumber,
            ValidUntil = revision.ValidUntil,
            CurrencyCode = revision.Terms.CurrencyCode,
            IncotermCode = revision.Terms.IncotermCode,
            FinalAmount = revision.Terms.PaymentPlan.FinalAmount,
            Reason = revision.Reason,
            IsFinalized = revision.IsFinalized,
            CreatedByUserId = revision.CreatedByUserId,
            CreatedAtUtc = revision.CreatedAtUtc,
            FinalizedByUserId = revision.FinalizedByUserId,
            FinalizedAtUtc = revision.FinalizedAtUtc,
        };

        var lineNumber = 1;
        foreach (var line in revision.Terms.Lines)
        {
            row.Lines.Add(new ProformaRevisionLineRow
            {
                Id = Guid.NewGuid(),
                TenantId = proforma.TenantId,
                CompanyId = proforma.CompanyId,
                ProformaId = proforma.Id,
                RevisionId = row.Id,
                LineNumber = lineNumber++,
                ProductId = line.ProductId,
                ProductName = line.ProductName!,
                ProductHsCode = line.HsCode,
                TradeUnitCode = line.Quantity.TradeUnitCode,
                TradeQuantity = line.Quantity.TradeQuantity,
                BaseUnitCode = line.Quantity.BaseUnitCode,
                ConversionFactor = line.Quantity.ConversionFactor,
                BaseQuantity = line.Quantity.BaseQuantity,
                RoundingDecimals = line.Quantity.RoundingDecimals,
                RoundingMode = (int)line.Quantity.RoundingMode,
                UnitPrice = line.UnitPrice,
            });
        }

        foreach (var stage in revision.Terms.PaymentPlan.Stages)
        {
            row.Stages.Add(new ProformaRevisionPaymentStageRow
            {
                Id = Guid.NewGuid(),
                TenantId = proforma.TenantId,
                CompanyId = proforma.CompanyId,
                ProformaId = proforma.Id,
                RevisionId = row.Id,
                StageNumber = stage.Sequence,
                MethodCode = stage.MethodCode,
                Percent = stage.Percent,
                Amount = stage.Amount,
            });
        }

        return row;
    }

    /// <summary>Rebuilds the domain aggregate from its rows; null on unreproducible data (fail closed).</summary>
    private Proforma? Rehydrate(ProformaRow row, string purpose)
    {
        var seeds = new List<ProformaRevisionSeed>();
        foreach (var revision in row.Revisions.OrderBy(ordered => ordered.RevisionNumber))
        {
            if (!TryBuildTerms(revision, out var terms, out var detail))
            {
                LogUnreadable(logger, row.Id, purpose, detail);
                return null;
            }

            seeds.Add(new ProformaRevisionSeed(
                revision.Id,
                revision.RevisionNumber,
                revision.ValidUntil,
                terms!,
                revision.Reason,
                revision.CreatedByUserId,
                revision.CreatedAtUtc,
                revision.IsFinalized,
                revision.FinalizedByUserId,
                revision.FinalizedAtUtc));
        }

        if (!Proforma.TryRehydrate(
                row.Id, row.TenantId, row.CompanyId, row.ImportCaseId, row.ProformaNumberDisplay, row.SellerPartyId,
                row.MaxItemsPerProforma, (ProformaStatus)row.Status, row.CreatedByUserId, row.CreatedAtUtc,
                row.UpdatedByUserId, row.UpdatedAtUtc, seeds, out var proforma, out _,
                row.Revisions.SelectMany(revision => revision.ValidityChanges)
                    .OrderBy(change => change.Sequence)
                    .Select(change => new ProformaDraftValidityChange(
                        change.Id, change.RevisionId, change.PreviousValidUntil, change.NewValidUntil, change.Reason,
                        change.ChangedByUserId, DateTime.SpecifyKind(change.ChangedAtUtc, DateTimeKind.Utc), change.Sequence))
                    .ToList()))
        {
            LogUnreadable(logger, row.Id, purpose, "proforma state");
            return null;
        }

        return proforma;
    }

    private static bool TryBuildTerms(ProformaRevisionRow revision, out ProformaCommercialTerms? terms, out string detail)
    {
        terms = null;
        var lines = new List<ProformaLineTerms>();
        foreach (var line in revision.Lines.OrderBy(ordered => ordered.LineNumber))
        {
            if (!TradeQuantitySnapshot.TryRestore(
                    line.TradeUnitCode, line.TradeQuantity, line.BaseUnitCode, line.ConversionFactor, line.BaseQuantity,
                    line.RoundingDecimals, (TradeRoundingMode)line.RoundingMode, out var snapshot, out _))
            {
                detail = "line quantity snapshot";
                return false;
            }

            lines.Add(new ProformaLineTerms(line.ProductHsCode, line.ProductName, snapshot!, line.UnitPrice) { ProductId = line.ProductId });
        }

        var stages = revision.Stages.OrderBy(ordered => ordered.StageNumber).ToList();
        var inputs = stages
            .Select(stage => new PaymentPlanStageInput(
                stage.MethodCode,
                stage.Percent,
                stage.Percent is null ? stage.Amount : null))
            .ToList();

        if (!PaymentPlanCalculator.TryBuild(
                revision.CurrencyCode, revision.FinalAmount, inputs, allowedMethodCodes: null, out var plan, out var issues))
        {
            detail = "payment plan " + string.Join(",", issues.Select(issue => issue.Code));
            return false;
        }

        // Percent stages are recomputed from the total; a stored amount that disagrees means a damaged row.
        if (!plan!.Stages.Select(stage => stage.Amount).SequenceEqual(stages.Select(stage => stage.Amount)))
        {
            detail = "payment stage amounts";
            return false;
        }

        terms = new ProformaCommercialTerms(revision.CurrencyCode, revision.IncotermCode, lines, plan);
        detail = string.Empty;
        return true;
    }

    private static string NormalizeSearch(string search)
    {
        if (TradeDocumentNumber.TryCreate(search, out var number, out _))
        {
            return number.Normalized;
        }

        return search.Trim();
    }

    private static bool IsUnique(DbUpdateException exception, string indexName) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 } sql &&
        sql.Message.Contains(indexName, StringComparison.Ordinal);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trade import case {ImportCaseId} proforma lock timed out (company {CompanyId}).")]
    private static partial void LogLockTimeout(ILogger logger, Guid importCaseId, Guid companyId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trade proforma {ProformaId} write rejected: {Outcome} (company {CompanyId}).")]
    private static partial void LogOutcome(ILogger logger, Guid proformaId, string outcome, Guid companyId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Trade proforma {ProformaId} {Purpose} rejected: unreadable {Detail}.")]
    private static partial void LogUnreadable(ILogger logger, Guid proformaId, string purpose, string detail);
}
