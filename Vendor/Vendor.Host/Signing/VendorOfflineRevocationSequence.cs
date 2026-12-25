using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// The one, shared allocation point for the global offline-revocation sequence. Every issuer — the
/// approval-backed revocation workflow (<see cref="VendorOfflineRevocationIssuanceService"/>) and
/// the activation-bundle assembler (<see cref="VendorActivationBundleAssembler"/>) — allocates under
/// the same transaction-owned application lock and against the same persisted ledger
/// (<see cref="VendorOfflineRevocationLedger"/>), so:
///
/// - allocation is atomic and serialized across concurrent issuance (exclusive transaction lock);
/// - a committed sequence is never handed out again (the ledger records what was issued, including
///   bundle-carried snapshots that the immutable snapshots table cannot store);
/// - the next issuance continues above the last committed sequence, and a failed issuance rolls the
///   ledger update back with its transaction, leaving no reusable or inconsistent sequence state;
/// - a database upgraded from the previous schema (stored snapshots but no ledger row) still
///   allocates above its existing snapshots, because the allocation always takes the maximum of
///   both sources. A missing ledger row is recreated with counter 0; the maximum guard makes that
///   recreation unable to cause a sequence reuse.
///
/// Floors: the first bundle-carried snapshot keeps D-167's sequence 1; the first approval-backed
/// (stored) revocation stays sequence 2, so a Customer holding the original baseline always accepts it.
/// </summary>
internal static class VendorOfflineRevocationSequence
{
    /// <summary>Highest previous sequence the bundle path may allocate above (first bundle snapshot = 1, D-167).</summary>
    public const long BundleFloor = 0L;

    /// <summary>Highest previous sequence the revocation path may allocate above (first stored snapshot = 2, D-167).</summary>
    public const long RevocationFloor = VendorActivationBundleAssembler.BaselineSequence;

    /// <summary>
    /// Transaction-owned SQL application lock serializing every sequence allocation. Both issuers
    /// must hold an ambient transaction and this lock for the whole allocate-sign-persist window,
    /// exactly as the approval-backed revocation workflow already does.
    /// </summary>
    public const string LockResource = "Faranou.Vendor.OfflineRevocationSequence.v1";

    /// <summary>
    /// Returns the sequence the caller may use next (strictly greater than every committed
    /// sequence and above <paramref name="previousFloor"/>). Requires the caller to hold an ambient
    /// transaction and <see cref="LockResource"/>.
    /// </summary>
    public static async Task<long> AllocateNextAsync(
        VendorDbContext db, long previousFloor, CancellationToken cancellationToken)
    {
        var storedMax = await db.SignedRevocationSnapshots.AsNoTracking()
            .Select(item => (long?)item.Sequence)
            .MaxAsync(cancellationToken).ConfigureAwait(false) ?? 0L;
        var ledgerLast = (await ReadLedgerAsync(db, cancellationToken).ConfigureAwait(false)).LastIssuedSequence;
        var previous = Math.Max(Math.Max(storedMax, ledgerLast), previousFloor);
        if (previous == long.MaxValue)
            throw new InvalidOperationException("The offline-revocation sequence space is exhausted.");
        return previous + 1;
    }

    /// <summary>
    /// Reads the singleton ledger row (tracking when <paramref name="track"/> is set) and creates the
    /// seeded row when the database predates the ledger or the seed was lost. Callers that create the
    /// row must persist it themselves (SaveChanges) inside their own transaction.
    /// </summary>
    public static async Task<VendorOfflineRevocationLedger> ReadLedgerAsync(
        VendorDbContext db, CancellationToken cancellationToken, bool track = false)
    {
        var query = track
            ? db.OfflineRevocationLedgers.AsTracking()
            : db.OfflineRevocationLedgers.AsNoTracking();
        var ledger = await query.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (ledger is not null || !track)
            return ledger ?? new VendorOfflineRevocationLedger { Id = VendorOfflineRevocationLedger.SingletonId, LastIssuedSequence = 0L };

        // Concurrent creators race on the primary key; exactly one wins and the loser retries the
        // allocation after the winner commits (the next call reads the committed row).
        ledger = new VendorOfflineRevocationLedger
        {
            Id = VendorOfflineRevocationLedger.SingletonId,
            LastIssuedSequence = 0L,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };
        db.OfflineRevocationLedgers.Add(ledger);
        return ledger;
    }

    /// <summary>
    /// Advances the ledger to <paramref name="sequence"/> and (when supplied) records the issued
    /// envelope for idempotent bundle re-assembly. Requires the caller to hold the lock and to
    /// persist through its own SaveChanges/transaction; a rollback undoes the advance, so a failed
    /// issuance never consumes a sequence.
    /// </summary>
    public static async Task<VendorOfflineRevocationLedger> AdvanceAsync(
        VendorDbContext db,
        long sequence,
        (OfflineRevocationListEnvelope Envelope, DateTimeOffset IssuedAtUtc)? envelope,
        CancellationToken cancellationToken)
    {
        var ledger = await ReadLedgerAsync(db, cancellationToken, track: true).ConfigureAwait(false);
        if (sequence > ledger.LastIssuedSequence)
            ledger.LastIssuedSequence = sequence;
        if (envelope is { } issued)
        {
            ledger.LastEnvelopeJson = System.Text.Json.JsonSerializer.Serialize(issued.Envelope, EnvelopeJsonOptions);
            ledger.LastEnvelopePayloadSha256 = Sha256Hex(issued.Envelope.PayloadJson);
            ledger.LastEnvelopeKeyId = issued.Envelope.KeyId;
            ledger.LastEnvelopeAlgorithm = issued.Envelope.Algorithm;
            ledger.LastEnvelopeIssuedAtUtc = issued.IssuedAtUtc;
        }
        ledger.UpdatedAtUtc = DateTimeOffset.UtcNow;
        return ledger;
    }

    /// <summary>Acquires the transaction-owned allocation lock; false means "unavailable", never "proceed".
    /// The command text is a fixed literal: the lock resource name is a compile-time constant, no user or
    /// configuration input ever reaches this statement (and the SQL stays scanner-clean).</summary>
    public static async Task<bool> TryAcquireLockAsync(VendorDbContext db, CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = N'Faranou.Vendor.OfflineRevocationSequence.v1',
                @LockMode = N'Exclusive',
                @LockOwner = N'Transaction',
                @LockTimeout = 15000;
            SELECT @result;
            """;
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is not null && Convert.ToInt32(result, System.Globalization.CultureInfo.InvariantCulture) >= 0;
    }

    public static string Sha256Hex(string value) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    internal static readonly System.Text.Json.JsonSerializerOptions EnvelopeJsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase
    };
}
