using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Licensing;

/// <summary>
/// Outcome of applying a signed offline revocation snapshot. <see cref="ErrorCode"/> is a stable,
/// non-sensitive code; it never carries exception text, payload content or key material.
/// </summary>
public sealed record CustomerOfflineRevocationApplyResult(
    bool Success,
    bool AlreadyApplied,
    long? Sequence,
    string? ErrorCode)
{
    public const string AnchorUnavailableCode = OfflineRevocationApplyResult.AnchorUnavailableCode;
    public const string StateUnavailableCode = "offline_revocation_state_unavailable";
    public const string AuditUnavailableCode = "offline_revocation_audit_unavailable";
    public const string EnvelopeInvalidCode = "offline_revocation_envelope_invalid";
    public const string SequenceInvalidCode = "offline_revocation_sequence_invalid";

    public static CustomerOfflineRevocationApplyResult Applied(long sequence) => new(true, false, sequence, null);
    public static CustomerOfflineRevocationApplyResult Already(long sequence) => new(true, true, sequence, null);
    public static CustomerOfflineRevocationApplyResult Rejected(string errorCode) => new(false, false, null, errorCode);
}

/// <summary>
/// The single customer-side entry point that installs a signed offline revocation snapshot into the
/// TPM-anchored state store. Callers: the license import flow, a standalone operator endpoint and
/// (later) the activation bootstrap. It must run BEFORE a license import on a fresh installation,
/// because the revocation-aware validator rejects every license with <c>offline_revocation_unavailable</c>
/// until a trusted, unexpired snapshot exists.
///
/// Trust model (fresh install baseline): there is no prior state; the snapshot is accepted only when
/// (a) it is signed by a key from the dedicated <c>Licensing:OfflineRevocation:TrustedKeys</c> store,
/// (b) it passes the schema/freshness rules of <see cref="OfflineRevocationListValidator"/>
/// (unexpired, not issued in the future, bounded validity), and (c) the TPM NV anchor is readable and the
/// database row is consistent with it (a DB without a row requires the anchor at its initial digest;
/// otherwise the state store refuses). There is no unsigned, software-counter or bypass path. An
/// attacker holding an older, still-unexpired legitimately signed snapshot can seed a fresh install with
/// it; that residual offline risk is bounded by the snapshot expiry (D-054) and documented in the handoff.
/// </summary>
public interface ICustomerOfflineRevocationApplier
{
    /// <summary>Parses <paramref name="envelopeJson"/> (a serialized <see cref="OfflineRevocationListEnvelope"/>) and applies it.</summary>
    Task<CustomerOfflineRevocationApplyResult> ApplyAsync(
        string? envelopeJson,
        Guid? actorUserId,
        CancellationToken cancellationToken = default);

    /// <summary>Applies an already deserialized envelope (for example from a license bundle).</summary>
    Task<CustomerOfflineRevocationApplyResult> ApplyAsync(
        OfflineRevocationListEnvelope? envelope,
        Guid? actorUserId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Applies a snapshot that may already have expired, for a license accepted by
    /// <see cref="ExpiredRevocationSnapshotTolerance"/>. The default refuses expired snapshots.
    /// </summary>
    Task<CustomerOfflineRevocationApplyResult> ApplyAllowingExpiredAsync(
        OfflineRevocationListEnvelope? envelope,
        Guid? actorUserId,
        CancellationToken cancellationToken = default) =>
        ApplyAsync(envelope, actorUserId, cancellationToken);
}

public sealed class CustomerOfflineRevocationApplier : ICustomerOfflineRevocationApplier
{
    public const int MaximumEnvelopeJsonLength = OfflineRevocationListValidator.MaxPayloadJsonChars * 2 + 4096;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { MaxDepth = 8 };

    private readonly IServiceProvider _services;
    private readonly Data.DatabaseContext _database;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<CustomerOfflineRevocationApplier> _logger;

    // The anchor, key store and state store are resolved lazily on purpose: a missing or invalid TPM
    // configuration makes DI construction throw, and that must surface as a controlled error code
    // instead of an unhandled exception (HTTP 500).
    public CustomerOfflineRevocationApplier(
        IServiceProvider services,
        Data.DatabaseContext database,
        TimeProvider timeProvider,
        ILogger<CustomerOfflineRevocationApplier> logger)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<CustomerOfflineRevocationApplyResult> ApplyAsync(
        string? envelopeJson,
        Guid? actorUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(envelopeJson) || envelopeJson.Length > MaximumEnvelopeJsonLength)
            return await RejectAsync(CustomerOfflineRevocationApplyResult.EnvelopeInvalidCode, null, actorUserId, cancellationToken);

        OfflineRevocationListEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<OfflineRevocationListEnvelope>(envelopeJson, JsonOptions);
        }
        catch (JsonException)
        {
            return await RejectAsync(CustomerOfflineRevocationApplyResult.EnvelopeInvalidCode, null, actorUserId, cancellationToken);
        }

        return await ApplyAsync(envelope, actorUserId, cancellationToken);
    }

    public Task<CustomerOfflineRevocationApplyResult> ApplyAsync(
        OfflineRevocationListEnvelope? envelope,
        Guid? actorUserId,
        CancellationToken cancellationToken = default) =>
        ApplyCoreAsync(envelope, actorUserId, allowExpired: false, cancellationToken);

    public Task<CustomerOfflineRevocationApplyResult> ApplyAllowingExpiredAsync(
        OfflineRevocationListEnvelope? envelope,
        Guid? actorUserId,
        CancellationToken cancellationToken = default) =>
        ApplyCoreAsync(envelope, actorUserId, allowExpired: true, cancellationToken);

    private async Task<CustomerOfflineRevocationApplyResult> ApplyCoreAsync(
        OfflineRevocationListEnvelope? envelope,
        Guid? actorUserId,
        bool allowExpired,
        CancellationToken cancellationToken)
    {
        if (envelope is null)
            return await RejectAsync(CustomerOfflineRevocationApplyResult.EnvelopeInvalidCode, null, actorUserId, cancellationToken);

        IOfflineRevocationKeyResolver keyResolver;
        IOfflineRevocationStateStore store;
        OfflineRevocationConsumer consumer;
        try
        {
            // Resolve configuration eagerly but do not issue a separate TPM probe. The store
            // performs the authoritative read once the signed envelope has been validated.
            _ = _services.GetRequiredService<IOfflineRevocationRollbackAnchor>();
            keyResolver = _services.GetRequiredService<IOfflineRevocationKeyResolver>();
            store = _services.GetRequiredService<IOfflineRevocationStateStore>();
            consumer = _services.GetRequiredService<OfflineRevocationConsumer>();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Misconfigured TPM options or trust keys. Type only: messages may echo configuration.
            _logger.LogWarning("Offline revocation services could not be created. ExceptionType={ExceptionType}.",
                exception.GetType().FullName);
            return await RejectAsync(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode, null, actorUserId, cancellationToken);
        }

        // The consumer performs the single authoritative pre-apply read. Do not probe the
        // anchor here: a separate probe would duplicate TPM authorization attempts and obscure
        // an anchor failure as an empty state in the consumer.

        if (!keyResolver.TryResolve(envelope.KeyId ?? string.Empty, out var trustedKey) || trustedKey.IsEmpty)
            return await RejectAsync("offline_revocation_key_unknown", null, actorUserId, cancellationToken);

        // Signature, trust, issuer key, schema and freshness; sequence is checked against state below.
        OfflineRevocationList? list;
        string errorCode;
        var verified = allowExpired
            ? OfflineRevocationListValidator.TryValidateAndVerifyAllowingExpired(
                envelope, trustedKey.Span, _timeProvider.GetUtcNow(), 0, out list, out errorCode)
            : OfflineRevocationListValidator.TryValidateAndVerify(
                envelope, trustedKey.Span, _timeProvider.GetUtcNow(), 0, out list, out errorCode);
        if (!verified || list is null)
        {
            return await RejectAsync(errorCode, null, actorUserId, cancellationToken);
        }

        var digest = System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant();

        // The consumer owns sequence validation against the anchor-verified current state.
        // Idempotent replay reconciliation remains below, but only after an ordinary sequence
        // refusal; an anchor failure must never enter that reread path.

        OfflineRevocationApplyResult applied;
        try
        {
            applied = await consumer.ApplyAsync(envelope, allowExpired, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The consumer propagates anchor unavailability; keep its explicitly secret-free TPM
            // response detail (FailureDetail) visible here, since this may be the first failing TPM
            // command and later calls expose only the pause marker. Never log exception text, auth or digests.
            _logger.LogWarning("Offline revocation apply failed closed. ExceptionType={ExceptionType} FailureDetail={FailureDetail}.",
                exception.GetType().FullName,
                (exception as OfflineRevocationRollbackAnchorUnavailableException)?.FailureDetail ?? "<none>");
            return await RejectAsync(CustomerOfflineRevocationApplyResult.StateUnavailableCode, list.Sequence, actorUserId, cancellationToken);
        }

        if (!applied.Success)
        {
            if (string.Equals(applied.ErrorCode, OfflineRevocationApplyResult.AnchorUnavailableCode, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "Offline revocation apply stopped because the rollback anchor is unavailable. Sequence={Sequence}.",
                    list.Sequence);
                return await RejectAsync(CustomerOfflineRevocationApplyResult.AnchorUnavailableCode, list.Sequence, actorUserId, cancellationToken);
            }

            if (applied.SequenceConflictState is { } current)
            {
                if (current.Sequence == list.Sequence &&
                    string.Equals(current.SnapshotDigest, digest, StringComparison.Ordinal))
                {
                    await EnsureAcceptedAuditAsync(list, digest, actorUserId);
                    return CustomerOfflineRevocationApplyResult.Already(list.Sequence);
                }

                return await RejectAsync(CustomerOfflineRevocationApplyResult.SequenceInvalidCode, list.Sequence, actorUserId, cancellationToken);
            }

            // A concurrent apply may have won after the consumer's initial read. Only a
            // sequence refusal from the store needs reconciliation against fresh state.
            if (applied.ErrorCode != CustomerOfflineRevocationApplyResult.SequenceInvalidCode)
            {
                return await RejectAsync(applied.ErrorCode ?? CustomerOfflineRevocationApplyResult.StateUnavailableCode,
                    list.Sequence, actorUserId, cancellationToken);
            }

            try
            {
                // The store loads the singleton row through a tracking query; a stale tracked instance (read
                // before a concurrent apply) would keep its old digest and fail the anchor comparison, making
                // an identical replay look "unavailable". Detach it so the reread is authoritative; the
                // store still compares the row against the hardware anchor.
                foreach (var entry in _database.ChangeTracker.Entries<Domain.CustomerOfflineRevocationState>().ToList())
                    entry.State = EntityState.Detached;

                var after = await store.GetCurrentAsync(cancellationToken);
                if (after is not null && after.Sequence == list.Sequence &&
                    string.Equals(after.SnapshotDigest, digest, StringComparison.Ordinal))
                {
                    await EnsureAcceptedAuditAsync(list, digest, actorUserId);
                    return CustomerOfflineRevocationApplyResult.Already(list.Sequence);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning("Offline revocation state re-read failed. ExceptionType={ExceptionType}.",
                    exception.GetType().FullName);
            }

            return await RejectAsync(CustomerOfflineRevocationApplyResult.StateUnavailableCode, list.Sequence, actorUserId, cancellationToken);
        }

        await EnsureAcceptedAuditAsync(list, digest, actorUserId);
        _logger.LogInformation("Offline revocation snapshot applied. Sequence={Sequence}.", list.Sequence);
        return CustomerOfflineRevocationApplyResult.Applied(list.Sequence);
    }

    private const string AppliedEventType = "OfflineRevocationSnapshotApplied";

    /// <summary>
    /// Records the acceptance audit for <paramref name="digest"/> unless one already exists, so a normal replay and a
    /// recovered (cancelled-then-finalized) apply both end with exactly one acceptance event. The check-then-insert
    /// is not atomic across concurrent requests; a rare duplicate is possible, never a missing event.
    /// </summary>
    private async Task EnsureAcceptedAuditAsync(OfflineRevocationList list, string digest, Guid? actorUserId)
    {
        try
        {
            var exists = await _database.SecurityAuditEvents.AsNoTracking().AnyAsync(
                e => e.EventType == AppliedEventType && e.EntityType == "OfflineRevocation" && e.EntityId == digest,
                CancellationToken.None);
            if (exists)
                return;
        }
        catch (Exception exception) when (exception is System.Data.Common.DbException or DbUpdateException or InvalidOperationException)
        {
            // Provider errors (e.g. SqlException) are DbException, not DbUpdateException. The snapshot is already
            // committed, so a failed best-effort lookup must never replace the committed result. Cannot tell: prefer a possible duplicate over a missing acceptance event.
            _logger.LogWarning("Could not check existing offline revocation acceptance audit. ExceptionType={ExceptionType}.",
                exception.GetType().FullName);
        }

        await TryAuditAsync(AppliedEventType, list.Sequence, digest,
            new { sequence = list.Sequence, snapshotDigest = digest, revokedCount = list.RevokedLicenseIds.Count },
            actorUserId);
    }

    private async Task<CustomerOfflineRevocationApplyResult> RejectAsync(
        string errorCode,
        long? sequence,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        await TryAuditAsync("OfflineRevocationSnapshotRejected", sequence, null,
            new { errorCode, sequence }, actorUserId);
        return CustomerOfflineRevocationApplyResult.Rejected(errorCode);
    }

    private async Task TryAuditAsync(
        string eventType,
        long? sequence,
        string? digest,
        object details,
        Guid? actorUserId)
    {
        try
        {
            _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
            {
                UserId = actorUserId,
                EventType = eventType,
                EntityType = "OfflineRevocation",
                EntityId = digest,
                OccurredAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                DetailsJson = JsonSerializer.Serialize(
                    new { details, actorKind = actorUserId.HasValue ? "InstallationAdministrator" : "Infrastructure" },
                    JsonOptions)
            });
            // The state may already be anchored (TPM extended): the audit must not be skipped because the
            // caller cancelled, so it is persisted with CancellationToken.None.
            await _database.SaveChangesAsync(CancellationToken.None);
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException)
        {
            // The audit trail must never turn an applied/rejected snapshot into an unhandled error.
            _database.ChangeTracker.Clear();
            _logger.LogError("Could not persist offline revocation audit event. EventType={EventType} ExceptionType={ExceptionType}.",
                eventType, exception.GetType().FullName);
        }
    }
}

public static class CustomerOfflineRevocationApplierServiceCollectionExtensions
{
    /// <summary>Registers <see cref="ICustomerOfflineRevocationApplier"/> (scoped). Requires the existing offline revocation registrations.</summary>
    public static IServiceCollection AddCustomerOfflineRevocationApplier(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddScoped<ICustomerOfflineRevocationApplier, CustomerOfflineRevocationApplier>();
        return services;
    }
}
