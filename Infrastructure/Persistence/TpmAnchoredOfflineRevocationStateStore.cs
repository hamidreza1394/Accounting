using System.Buffers.Binary;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Data;

/// <summary>
/// SQL Server durable state whose accepted snapshot is bound to a TPM 2.0 NV Extend hash-chain.
/// The pending envelope and expected TPM digest make the DB/TPM boundary recoverable after a crash.
/// </summary>
public sealed class TpmAnchoredOfflineRevocationStateStore : IOfflineRevocationStateStore
{
    public const string InitialAnchorDigest = "0000000000000000000000000000000000000000000000000000000000000000";
    private static readonly byte[] DomainSeparator = Encoding.ASCII.GetBytes("FARANOU-OFFLINE-REVOCATION-V1\0");
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly DatabaseContext _database;
    private readonly IOfflineRevocationRollbackAnchor _rollbackAnchor;
    private readonly IOfflineRevocationKeyResolver _keyResolver;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<TpmAnchoredOfflineRevocationStateStore> _logger;

    public TpmAnchoredOfflineRevocationStateStore(
        DatabaseContext database,
        IOfflineRevocationRollbackAnchor rollbackAnchor,
        IOfflineRevocationKeyResolver keyResolver,
        TimeProvider timeProvider,
        ILogger<TpmAnchoredOfflineRevocationStateStore>? logger = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _rollbackAnchor = rollbackAnchor ?? throw new ArgumentNullException(nameof(rollbackAnchor));
        _keyResolver = keyResolver ?? throw new ArgumentNullException(nameof(keyResolver));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        // Nullable on purpose: the DI host always supplies it; direct constructions (tests) may not.
        _logger = logger ?? NullLogger<TpmAnchoredOfflineRevocationStateStore>.Instance;
    }

    /// <summary>
    /// Computes the value TPM2_NV_Extend must produce from the current NV digest and the
    /// generation-bound snapshot digest. The TPM performs SHA-256(current || extensionData).
    /// </summary>
    public static string ComputeExpectedAnchorDigest(
        string currentAnchorDigest,
        long nextGeneration,
        string snapshotDigest)
    {
        if (nextGeneration <= 0 || !IsSha256Digest(currentAnchorDigest) || !IsSha256Digest(snapshotDigest))
        {
            throw new ArgumentException("The TPM anchor input is invalid.");
        }

        var extensionData = BuildExtensionData(nextGeneration, snapshotDigest);
        var current = Convert.FromHexString(currentAnchorDigest);
        var input = new byte[current.Length + extensionData.Length];
        Buffer.BlockCopy(current, 0, input, 0, current.Length);
        Buffer.BlockCopy(extensionData, 0, input, current.Length, extensionData.Length);
        return Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();
    }

    public async Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default)
    {
        await using var applicationLock = await AcquireApplicationLockAsync(cancellationToken);
        return await GetCurrentCoreAsync(cancellationToken);
    }

    public async Task<OfflineRevocationState?> GetCurrentForApplyAsync(CancellationToken cancellationToken = default)
    {
        await using var applicationLock = await AcquireApplicationLockAsync(cancellationToken);
        try
        {
            return await GetCurrentCoreAsync(cancellationToken, propagateAnchorFailure: true);
        }
        catch (OfflineRevocationRollbackAnchorUnavailableException exception)
        {
            _logger.LogWarning(
                "Offline revocation apply state read failed. AnchorExceptionType={AnchorExceptionType} InnerExceptionType={InnerExceptionType} FailureDetail={FailureDetail} Operation={Operation}.",
                exception.GetType().Name,
                exception.InnerException?.GetType().Name ?? "<none>",
                exception.FailureDetail ?? "<none>",
                "apply-read");
            throw;
        }
    }

    private async Task<OfflineRevocationState?> GetCurrentCoreAsync(
        CancellationToken cancellationToken,
        bool propagateAnchorFailure = false)
    {
        await using var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        Domain.CustomerOfflineRevocationState? recoveryRow = null;
        Domain.SecurityAuditEvent? recoveryAuditEvent = null;
        try
        {
            var row = await LoadForUpdateAsync(cancellationToken);
            recoveryRow = row;
            var hardwareDigest = NormalizeDigest(
                await _rollbackAnchor.ReadDigestAsync(cancellationToken));

            if (row is null)
            {
                if (!string.Equals(hardwareDigest, InitialAnchorDigest, StringComparison.Ordinal))
                {
                    return null;
                }

                await transaction.CommitAsync(cancellationToken);
                return null;
            }

            if (row.PendingEnvelopeJson is null)
            {
                if (row.PendingExpectedGeneration is not null ||
                    row.PendingExpectedAnchorDigest is not null ||
                    !string.Equals(hardwareDigest, row.AnchorDigest, StringComparison.Ordinal))
                {
                    return null;
                }

                if (row.Sequence == 0)
                {
                    if (!IsInitialState(row))
                    {
                        return null;
                    }

                    await transaction.CommitAsync(cancellationToken);
                    return null;
                }

                if (!TryReadAcceptedEnvelope(row, out var acceptedState))
                {
                    return null;
                }

                await transaction.CommitAsync(cancellationToken);
                return acceptedState;
            }

            var expectedGeneration = row.PendingExpectedGeneration;
            if (expectedGeneration is null ||
                expectedGeneration != checked(row.AnchorGeneration + 1) ||
                !TryReadPendingEnvelope(row, out var pendingList, out var pendingDigest))
            {
                return null;
            }

            var expectedDigest = ComputeExpectedAnchorDigest(row.AnchorDigest, expectedGeneration.Value, pendingDigest!);
            if (!string.Equals(row.PendingExpectedAnchorDigest, expectedDigest, StringComparison.Ordinal))
            {
                return null;
            }

            if (string.Equals(hardwareDigest, row.AnchorDigest, StringComparison.Ordinal))
            {
                hardwareDigest = NormalizeDigest(await _rollbackAnchor.ExtendAsync(
                    row.AnchorDigest,
                    BuildExtensionData(expectedGeneration.Value, pendingDigest!),
                    expectedDigest,
                    cancellationToken));
            }

            if (!string.Equals(hardwareDigest, expectedDigest, StringComparison.Ordinal))
            {
                return null;
            }

            // Check the acceptance audit before mutating the tracked singleton. If this query
            // fails, the applier may still write a rejection with this DbContext; no accepted
            // state may remain staged for that later SaveChanges call.
            var recoveryAuditExists = await _database.SecurityAuditEvents.AnyAsync(
                audit => audit.EventType == "OfflineRevocationSnapshotApplied" &&
                         audit.EntityType == "OfflineRevocation" &&
                         audit.EntityId == pendingDigest,
                cancellationToken);
            if (!recoveryAuditExists)
            {
                recoveryAuditEvent = new Domain.SecurityAuditEvent
                {
                    EventType = "OfflineRevocationSnapshotApplied",
                    EntityType = "OfflineRevocation",
                    EntityId = pendingDigest,
                    OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                    DetailsJson = JsonSerializer.Serialize(
                        new
                        {
                            sequence = pendingList!.Sequence,
                            snapshotDigest = pendingDigest,
                            revokedCount = pendingList.RevokedLicenseIds.Count,
                            recovered = true,
                            actorKind = "Infrastructure"
                        },
                        JsonOptions)
                };
                _database.SecurityAuditEvents.Add(recoveryAuditEvent);
            }

            ApplyPending(row, pendingList!, pendingDigest!, expectedGeneration.Value, expectedDigest);

            await _database.SaveChangesAsync(cancellationToken);

            if (!TryReadAcceptedEnvelope(row, out var recoveredState))
            {
                DetachRecoveryChanges();
                return null;
            }

            await transaction.CommitAsync(cancellationToken);
            return recoveredState;
        }
        catch (OfflineRevocationRollbackAnchorUnavailableException exception)
        {
            if (propagateAnchorFailure)
            {
                throw;
            }

            // Public reads remain fail-closed. Apply preflight opts into propagation so a TPM
            // failure cannot be mistaken for an empty installation and immediately retried.
            _logger.LogWarning(
                "Offline revocation state read failed closed. AnchorExceptionType={AnchorExceptionType} InnerExceptionType={InnerExceptionType} FailureDetail={FailureDetail} Operation={Operation}.",
                exception.GetType().Name,
                exception.InnerException?.GetType().Name ?? "<none>",
                exception.FailureDetail ?? "<none>",
                "read");
            return null;
        }
        catch (DbUpdateConcurrencyException)
        {
            DetachRecoveryChanges();
            return null;
        }
        catch
        {
            DetachRecoveryChanges();
            throw;
        }

        void DetachRecoveryChanges()
        {
            if (recoveryRow is not null)
            {
                _database.Entry(recoveryRow).State = EntityState.Detached;
            }

            if (recoveryAuditEvent is not null)
            {
                _database.Entry(recoveryAuditEvent).State = EntityState.Detached;
            }
        }
    }

    public Task<bool> TryApplyAsync(
        OfflineRevocationList list,
        OfflineRevocationListEnvelope envelope,
        string snapshotDigest,
        CancellationToken cancellationToken = default) =>
        TryApplyCoreAsync(list, envelope, snapshotDigest, allowExpired: false, cancellationToken);

    public Task<bool> TryApplyAllowingExpiredAsync(
        OfflineRevocationList list,
        OfflineRevocationListEnvelope envelope,
        string snapshotDigest,
        CancellationToken cancellationToken = default) =>
        TryApplyCoreAsync(list, envelope, snapshotDigest, allowExpired: true, cancellationToken);

    private async Task<bool> TryApplyCoreAsync(
        OfflineRevocationList list,
        OfflineRevocationListEnvelope envelope,
        string snapshotDigest,
        bool allowExpired,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(envelope);

        // Hold a SQL Server session application lock across the DB prepare, TPM NV_Extend,
        // and DB finalize phases. This prevents two processes from extending the same pending
        // generation concurrently while still allowing the prepare transaction to commit first.
        await using var applicationLock = await AcquireApplicationLockAsync(cancellationToken);
        try
        {
            // Resolve/recover any pending state before preparing a new snapshot. A failed TPM
            // read must stop here: treating it as an empty state and reading again can consume
            // the TPM dictionary-attack budget (and lock out an otherwise healthy installation).
            _ = await GetCurrentCoreAsync(cancellationToken, propagateAnchorFailure: true);
        }
        catch (OfflineRevocationRollbackAnchorUnavailableException exception)
        {
            _logger.LogWarning(
                "Offline revocation apply preflight failed closed. AnchorExceptionType={AnchorExceptionType} InnerExceptionType={InnerExceptionType} FailureDetail={FailureDetail} Operation={Operation}.",
                exception.GetType().Name,
                exception.InnerException?.GetType().Name ?? "<none>",
                exception.FailureDetail ?? "<none>",
                "preflight");
            throw;
        }

        long expectedGeneration;
        string expectedDigest;
        string currentDigest;
        await using (var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken))
        {
            Domain.CustomerOfflineRevocationState? trackedRow = null;
            try
            {
                var row = await LoadForUpdateAsync(cancellationToken);
                trackedRow = row;
                currentDigest = NormalizeDigest(await _rollbackAnchor.ReadDigestAsync(cancellationToken));

                if (row is null)
                {
                    if (!string.Equals(currentDigest, InitialAnchorDigest, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                else
                {
                    if (row.PendingEnvelopeJson is not null ||
                        row.PendingExpectedGeneration is not null ||
                        row.PendingExpectedAnchorDigest is not null ||
                        !string.Equals(currentDigest, row.AnchorDigest, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    if (row.Sequence == 0)
                    {
                        if (!IsInitialState(row))
                        {
                            return false;
                        }
                    }
                    else if (!TryReadAcceptedEnvelope(row, out _))
                    {
                        return false;
                    }
                }

                var currentSequence = row?.Sequence ?? 0;
                var currentAnchorDigest = row?.AnchorDigest ?? InitialAnchorDigest;
                var currentGeneration = row?.AnchorGeneration ?? 0;

                // Consumer freshness validation happens before this method acquires its own
                // application lock. Recheck against the current clock inside the lock as well,
                // otherwise a payload can expire while waiting here and still consume an NV Extend.
                if (list.Sequence <= currentSequence ||
                    !TryVerifyEnvelope(envelope, currentSequence, _timeProvider.GetUtcNow(), out var verifiedList, out var verifiedDigest) ||
                    verifiedList is null ||
                    !allowExpired && verifiedList.ExpiresAtUtc <= _timeProvider.GetUtcNow() ||
                    verifiedList.Sequence != list.Sequence ||
                    !string.Equals(verifiedDigest, snapshotDigest, StringComparison.Ordinal) ||
                    !string.Equals(OfflineRevocationListValidator.Serialize(verifiedList),
                        OfflineRevocationListValidator.Serialize(list), StringComparison.Ordinal))
                {
                    return false;
                }

                // Do not stage a fresh-install row until the envelope has passed the in-lock
                // freshness check. A rejected payload must not leave an Added entity for the
                // applier's later rejection-audit SaveChanges call.
                if (row is null)
                {
                    row = new Domain.CustomerOfflineRevocationState
                    {
                        Sequence = 0,
                        SnapshotDigest = null,
                        ExpiresAtUtc = null,
                        RevokedLicenseIdsJson = "[]",
                        PreviousAnchorDigest = InitialAnchorDigest,
                        AnchorDigest = InitialAnchorDigest,
                        AnchorGeneration = 0
                    };
                    _database.CustomerOfflineRevocationStates.Add(row);
                    trackedRow = row;
                }

                expectedGeneration = checked(currentGeneration + 1);
                expectedDigest = ComputeExpectedAnchorDigest(currentAnchorDigest, expectedGeneration, snapshotDigest);
                row.PendingEnvelopeJson = JsonSerializer.Serialize(envelope, JsonOptions);
                row.PendingExpectedGeneration = expectedGeneration;
                row.PendingExpectedAnchorDigest = expectedDigest;
                await _database.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (OfflineRevocationRollbackAnchorUnavailableException exception)
            {
                DetachPrepareRow();
                _logger.LogWarning(
                    "Offline revocation anchor step failed. AnchorExceptionType={AnchorExceptionType} InnerExceptionType={InnerExceptionType} FailureDetail={FailureDetail} Operation={Operation}.",
                    exception.GetType().Name,
                    exception.InnerException?.GetType().Name ?? "<none>",
                    exception.FailureDetail ?? "<none>",
                    "prepare");
                throw;
            }
            catch (DbUpdateConcurrencyException)
            {
                DetachPrepareRow();
                return false;
            }
            catch
            {
                // A failed prepare transaction rolls back the database write, but EF Core keeps
                // the staged entity tracked. The applier may save a rejection audit with this
                // DbContext; detach the row so that audit cannot persist an uncommitted Pending state.
                DetachPrepareRow();
                throw;
            }

            void DetachPrepareRow()
            {
                if (trackedRow is not null)
                {
                    _database.Entry(trackedRow).State = EntityState.Detached;
                }
            }
        }

        string extendedDigest;
        try
        {
            extendedDigest = NormalizeDigest(await _rollbackAnchor.ExtendAsync(
                currentDigest,
                BuildExtensionData(expectedGeneration, snapshotDigest),
                expectedDigest,
                cancellationToken));
        }
        catch (OfflineRevocationRollbackAnchorUnavailableException exception)
        {
            _logger.LogWarning(
                "Offline revocation anchor step failed. AnchorExceptionType={AnchorExceptionType} InnerExceptionType={InnerExceptionType} FailureDetail={FailureDetail} Operation={Operation}.",
                exception.GetType().Name,
                exception.InnerException?.GetType().Name ?? "<none>",
                exception.FailureDetail ?? "<none>",
                "extend");
            throw;
        }

        if (!string.Equals(extendedDigest, expectedDigest, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Offline revocation extend digest mismatch. Operation={Operation} Generation={Generation}.",
                "extend",
                expectedGeneration);
            return false;
        }

        try
        {
            return await FinalizePendingAsync(expectedGeneration, expectedDigest, cancellationToken);
        }
        catch (OfflineRevocationRollbackAnchorUnavailableException exception)
        {
            _logger.LogWarning(
                "Offline revocation anchor step failed. AnchorExceptionType={AnchorExceptionType} InnerExceptionType={InnerExceptionType} FailureDetail={FailureDetail} Operation={Operation}.",
                exception.GetType().Name,
                exception.InnerException?.GetType().Name ?? "<none>",
                exception.FailureDetail ?? "<none>",
                "finalize");
            throw;
        }
    }

    private async Task<bool> FinalizePendingAsync(
        long expectedGeneration,
        string expectedDigest,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        var row = await LoadForUpdateAsync(cancellationToken);
        if (row is null ||
            row.PendingEnvelopeJson is null ||
            row.PendingExpectedGeneration != expectedGeneration ||
            !string.Equals(row.PendingExpectedAnchorDigest, expectedDigest, StringComparison.Ordinal) ||
            !string.Equals(
                NormalizeDigest(await _rollbackAnchor.ReadDigestAsync(cancellationToken)),
                expectedDigest,
                StringComparison.Ordinal) ||
            !TryReadPendingEnvelope(row, out var list, out var digest) ||
            !string.Equals(
                ComputeExpectedAnchorDigest(row.AnchorDigest, expectedGeneration, digest!),
                expectedDigest,
                StringComparison.Ordinal))
        {
            return false;
        }

        ApplyPending(row, list!, digest!, expectedGeneration, expectedDigest);
        await _database.SaveChangesAsync(cancellationToken);
        if (!TryReadAcceptedEnvelope(row, out _))
        {
            return false;
        }

        await transaction.CommitAsync(cancellationToken);
        return true;
    }

    private async Task<IAsyncDisposable> AcquireApplicationLockAsync(CancellationToken cancellationToken)
    {
        await _database.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            var connection = _database.Database.GetDbConnection();
            await using var command = connection.CreateCommand();
            command.CommandText = """
                DECLARE @result int;
                EXEC @result = sys.sp_getapplock
                    @Resource = N'Faranou.CustomerOfflineRevocationState',
                    @LockMode = N'Exclusive',
                    @LockOwner = N'Session',
                    @LockTimeout = 15000;
                SELECT @result;
                """;
            var result = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));
            if (result < 0)
            {
                throw new InvalidOperationException("The customer revocation state lock could not be acquired.");
            }

            return new ApplicationLockLease(_database);
        }
        catch
        {
            await _database.Database.CloseConnectionAsync();
            throw;
        }
    }

    private sealed class ApplicationLockLease(DatabaseContext database) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try
            {
                var connection = database.Database.GetDbConnection();
                await using var command = connection.CreateCommand();
                command.CommandText = """
                    EXEC sys.sp_releaseapplock
                        @Resource = N'Faranou.CustomerOfflineRevocationState',
                        @LockOwner = N'Session';
                    """;
                await command.ExecuteNonQueryAsync();
            }
            finally
            {
                await database.Database.CloseConnectionAsync();
            }
        }
    }

    private Task<Domain.CustomerOfflineRevocationState?> LoadForUpdateAsync(CancellationToken cancellationToken) =>
        _database.CustomerOfflineRevocationStates
            .FromSqlRaw(
                "SELECT * FROM [CustomerOfflineRevocationStates] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {0}",
                Domain.CustomerOfflineRevocationState.SingletonId)
            .SingleOrDefaultAsync(cancellationToken);

    private bool TryReadPendingEnvelope(
        Domain.CustomerOfflineRevocationState row,
        out OfflineRevocationList? list,
        out string? digest)
    {
        list = null;
        digest = null;
        if (string.IsNullOrWhiteSpace(row.PendingEnvelopeJson))
        {
            return false;
        }

        OfflineRevocationListEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<OfflineRevocationListEnvelope>(row.PendingEnvelopeJson, JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        return envelope is not null &&
            TryVerifyEnvelope(envelope, row.Sequence, _timeProvider.GetUtcNow(), out list, out digest);
    }

    private bool TryReadAcceptedEnvelope(
        Domain.CustomerOfflineRevocationState row,
        out OfflineRevocationState? state)
    {
        state = null;
        if (row.Sequence <= 0 ||
            row.AnchorGeneration <= 0 ||
            row.SnapshotDigest is null ||
            row.ExpiresAtUtc is null ||
            string.IsNullOrWhiteSpace(row.AcceptedEnvelopeJson) ||
            !IsSha256Digest(row.PreviousAnchorDigest) ||
            !IsSha256Digest(row.AnchorDigest))
        {
            return false;
        }

        OfflineRevocationListEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<OfflineRevocationListEnvelope>(row.AcceptedEnvelopeJson, JsonOptions);
        }
        catch (JsonException)
        {
            return false;
        }

        if (envelope is null ||
            !TryVerifyEnvelope(envelope, 0, _timeProvider.GetUtcNow(), out var list, out var digest) ||
            list is null ||
            list.Sequence != row.Sequence ||
            !string.Equals(digest, row.SnapshotDigest, StringComparison.Ordinal) ||
            !string.Equals(
                JsonSerializer.Serialize(list.RevokedLicenseIds, JsonOptions),
                row.RevokedLicenseIdsJson,
                StringComparison.Ordinal) ||
            list.ExpiresAtUtc.UtcDateTime != DateTime.SpecifyKind(row.ExpiresAtUtc.Value, DateTimeKind.Utc) ||
            !string.Equals(
                ComputeExpectedAnchorDigest(row.PreviousAnchorDigest, row.AnchorGeneration, row.SnapshotDigest),
                row.AnchorDigest,
                StringComparison.Ordinal))
        {
            return false;
        }

        state = new OfflineRevocationState(
            row.Sequence,
            row.SnapshotDigest,
            new DateTimeOffset(DateTime.SpecifyKind(row.ExpiresAtUtc.Value, DateTimeKind.Utc)),
            new HashSet<string>(list.RevokedLicenseIds, StringComparer.Ordinal))
        {
            AnchorGeneration = row.AnchorGeneration
        };
        return true;
    }

    private bool TryVerifyEnvelope(
        OfflineRevocationListEnvelope envelope,
        long minimumSequence,
        DateTimeOffset now,
        out OfflineRevocationList? list,
        out string? digest)
    {
        list = null;
        digest = null;
        if (!_keyResolver.TryResolve(envelope.KeyId, out var trustedKey) || trustedKey.IsEmpty)
        {
            return false;
        }

        // A pending/accepted envelope may be recovered after expiry. Verify signature and
        // canonical structure at the last instant before expiry; the state remains expired
        // and the consumer still reports Unavailable for authorization decisions.
        DateTimeOffset validationTime = now;
        try
        {
            using var document = JsonDocument.Parse(envelope.PayloadJson);
            var expiresAt = document.RootElement.GetProperty("expiresAtUtc").GetDateTimeOffset();
            if (expiresAt <= now)
            {
                if (expiresAt <= DateTimeOffset.MinValue.AddTicks(1))
                {
                    return false;
                }

                validationTime = expiresAt.AddTicks(-1);
            }
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidOperationException or FormatException)
        {
            return false;
        }

        if (!OfflineRevocationListValidator.TryValidateAndVerify(
                envelope,
                trustedKey.Span,
                validationTime,
                minimumSequence,
                out list,
                out _))
        {
            return false;
        }

        digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson)))
            .ToLowerInvariant();
        return true;
    }

    private static void ApplyPending(
        Domain.CustomerOfflineRevocationState row,
        OfflineRevocationList list,
        string digest,
        long generation,
        string expectedAnchorDigest)
    {
        row.PreviousAnchorDigest = row.AnchorDigest;
        row.AnchorDigest = expectedAnchorDigest;
        row.AnchorGeneration = generation;
        row.Sequence = list.Sequence;
        row.SnapshotDigest = digest;
        row.ExpiresAtUtc = list.ExpiresAtUtc.UtcDateTime;
        row.RevokedLicenseIdsJson = JsonSerializer.Serialize(list.RevokedLicenseIds, JsonOptions);
        row.AcceptedEnvelopeJson = row.PendingEnvelopeJson;
        row.PendingEnvelopeJson = null;
        row.PendingExpectedGeneration = null;
        row.PendingExpectedAnchorDigest = null;
    }

    private static bool IsInitialState(Domain.CustomerOfflineRevocationState row) =>
        row.Sequence == 0 &&
        row.AnchorGeneration == 0 &&
        row.SnapshotDigest is null &&
        row.ExpiresAtUtc is null &&
        row.AcceptedEnvelopeJson is null &&
        row.PendingEnvelopeJson is null &&
        row.PendingExpectedGeneration is null &&
        row.PendingExpectedAnchorDigest is null &&
        string.Equals(row.PreviousAnchorDigest, InitialAnchorDigest, StringComparison.Ordinal) &&
        string.Equals(row.AnchorDigest, InitialAnchorDigest, StringComparison.Ordinal) &&
        string.Equals(row.RevokedLicenseIdsJson, "[]", StringComparison.Ordinal);

    private static byte[] BuildExtensionData(long generation, string snapshotDigest)
    {
        if (generation <= 0 || !IsSha256Digest(snapshotDigest))
        {
            throw new ArgumentException("The TPM extension data is invalid.");
        }

        var generationBytes = new byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(generationBytes, generation);
        var snapshotBytes = Convert.FromHexString(snapshotDigest);
        var result = new byte[DomainSeparator.Length + generationBytes.Length + snapshotBytes.Length];
        Buffer.BlockCopy(DomainSeparator, 0, result, 0, DomainSeparator.Length);
        Buffer.BlockCopy(generationBytes, 0, result, DomainSeparator.Length, generationBytes.Length);
        Buffer.BlockCopy(snapshotBytes, 0, result, DomainSeparator.Length + generationBytes.Length, snapshotBytes.Length);
        return result;
    }

    private static bool IsSha256Digest(string? value)
    {
        if (value is null || value.Length != 64)
        {
            return false;
        }

        try
        {
            return Convert.FromHexString(value).Length == 32;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string NormalizeDigest(string digest)
    {
        if (!IsSha256Digest(digest))
        {
            throw new OfflineRevocationRollbackAnchorUnavailableException();
        }

        return digest.ToLowerInvariant();
    }
}
