using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Infrastructure.Licensing;

namespace Infrastructure.VendorCommands;

/// <summary>Outcome of one Vendor operational command delivery.</summary>
/// <param name="Success">True only when the command is recorded or applied (now or by an identical earlier delivery).</param>
/// <param name="Replayed">True when an identical delivery was answered from the stored row.</param>
/// <param name="ErrorCode">Stable, non-sensitive code of a refusal or a retryable transport failure.</param>
/// <param name="Applied">True ONLY when stage 2 real execution succeeded and committed State=Applied.</param>
/// <param name="State">Durable inbox state (Validated, Applied, Failed, etc.).</param>
/// <param name="Acknowledgement">Signed ACK v2 envelope when stage 2/3 execution and signing are enabled.</param>
public sealed record CustomerVendorCommandResult(
    bool Success,
    bool Replayed,
    string? ErrorCode,
    bool Applied = false,
    string? State = null,
    VendorCommandAcknowledgementEnvelope? Acknowledgement = null);

/// <summary>
/// Optional execution hook invoked inside the stage 2 transaction before committing <c>Applied</c>.
/// Production uses the default no-op; integration tests may inject a transient failure to verify
/// safe retry semantics without corrupting data.
/// </summary>
public interface IVendorOperationalCommandEffectHook
{
    Task BeforeApplyAsync(
        VendorOperationalCommandPayload payload,
        Guid tenantId,
        Guid? companyId,
        CancellationToken cancellationToken);
}

public sealed class VendorOperationalCommandConsumerOptions
{
    public const string SectionName = "Provisioning:VendorCommands";

    /// <summary>
    /// Opt-in switch of the operational command consumer. When <c>false</c> (the default) the
    /// endpoint answers 503 and no command is ever read, verified or stored, so an installation
    /// that was not prepared for the Vendor control channel cannot be reached by it.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Stage 2/3 opt-in switch: when <c>true</c>, accepted commands execute their real lock/unlock
    /// operational control effect atomically (D-026, D-098, D-099) and produce signed ACK v2
    /// receipts. Defaults to <c>false</c> to preserve D-134 stage 1 record-only behavior unless
    /// explicitly enabled.
    /// </summary>
    public bool ExecuteCommands { get; set; }
}

/// <summary>
/// Records a signed Vendor operational command exactly once (D-131, D-134). One transactional
/// path serves the online endpoint and any later offline import; only the transport differs.
/// </summary>
/// <remarks>
/// <para>
/// Provenance is established by <see cref="CustomerVendorCommandVerifier" />. This service adds
/// the stateful rules that need the customer database: the installation identity is current, the
/// signed customer reference identifies an active tenant, an optional company reference resolves
/// through the Vendor-signed setup record, and the sequence is monotonic per installation.
/// </para>
/// <para>
/// A refusal writes nothing, so a refused, expired or unbound command never consumes its sequence.
/// An accepted command is recorded as Validated, with its idempotency (command id), replay (nonce)
/// and ordering (sequence) keys, in one transaction with its audit event. Stage 1 executes no lock
/// or unlock, so a recorded command is not the installation control state; only stage 2 may move
/// it to Applied, in the transaction that executes the effect.
/// </para>
/// <para>
/// On SQL Server the decision runs in a SERIALIZABLE transaction that first takes a
/// transaction-owned application lock, so concurrent deliveries queue instead of racing. The
/// database unique indexes back the same invariants, and a delivery that loses that race is
/// answered from the stored row, never recorded twice. Executing the command (read-only
/// enforcement of a lock) is a separate, owner-approved change (stage 2).
/// </para>
/// </remarks>
public sealed class VendorOperationalCommandConsumer
{
    private const string ConsumerLockResource = "faranou:licensing:vendor-command";
    private const int LockTimeoutMilliseconds = 15_000;

    // Upper bound of the rows a case-insensitive database collation may return for one ordinal
    // comparison. One installation holds a single row per command, so this is a safety bound, not
    // a functional limit; the binary collation of the migration removes the need for over-fetch.
    private const int MaximumOrdinalCandidates = 200;

    private const string AuditEntityType = "VendorOperationalCommand";
    private const string AuditRecorded = "VendorCommandRecorded";
    private const string AuditApplied = "VendorCommandApplied";
    private const string AuditApplyFailed = "VendorCommandApplyFailed";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly Data.DatabaseContext _database;
    private readonly CustomerVendorCommandVerifier _verifier;
    private readonly VendorOperationalCommandConsumerOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<VendorOperationalCommandConsumer> _logger;
    private readonly ICustomerVendorCommandAcknowledgementSigner? _acknowledgementSigner;
    private readonly IVendorOperationalCommandEffectHook? _effectHook;

    public VendorOperationalCommandConsumer(
        Data.DatabaseContext database,
        CustomerVendorCommandVerifier verifier,
        IOptions<VendorOperationalCommandConsumerOptions> options,
        TimeProvider timeProvider,
        ILogger<VendorOperationalCommandConsumer> logger,
        ICustomerVendorCommandAcknowledgementSigner? acknowledgementSigner = null,
        IVendorOperationalCommandEffectHook? effectHook = null)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _verifier = verifier ?? throw new ArgumentNullException(nameof(verifier));
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _acknowledgementSigner = acknowledgementSigner;
        _effectHook = effectHook;
    }

    /// <summary>True when the consumer may read any command at all.</summary>
    public bool Enabled => _options.Enabled;

    /// <summary>True when accepted commands execute their real lock/unlock effect (stage 2/3).</summary>
    public bool ExecuteCommands => _options.ExecuteCommands;

    public async Task<CustomerVendorCommandResult> ConsumeAsync(
        VendorOperationalCommandEnvelope? envelope,
        CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
            return Failure(VendorCommandCodes.ConsumerNotConfigured);

        var processingStartedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        var verification = _verifier.Verify(envelope);

        // One retryable-failure handler covers every database access of a delivery: the
        // stored-delivery lookup of an expired command as well as the transactional decision.
        try
        {
            if (!verification.Success || verification.Payload is null)
            {
                // The only authenticated failure that carries a payload is an expired command. A
                // retry of an accepted command after its deadline must still learn the stored
                // outcome, otherwise a lost response would look like a rejection forever.
                if (verification.Payload is not null &&
                    verification.ErrorCode == VendorCommandCodes.Expired)
                {
                    var stored = await FindStoredDeliveryAsync(
                        verification.Payload, envelope!, cancellationToken);
                    if (stored is not null)
                    {
                        var storedApplied = string.Equals(
                            stored.State,
                            Domain.VendorOperationalCommandInbox.StateApplied,
                            StringComparison.Ordinal);
                        var storedAck = DeserializeStoredAcknowledgement(stored.AcknowledgementEnvelopeJson);
                        if (storedApplied && storedAck is null && _options.ExecuteCommands && _acknowledgementSigner is not null)
                        {
                            var storedSha = VendorOperationalCommandValidator.ComputePayloadSha256(envelope!.PayloadJson);
                            storedAck = await TryRecoverMissingAppliedAcknowledgementAsync(
                                stored.CommandId,
                                verification.Payload,
                                storedSha,
                                cancellationToken);
                        }

                        return new CustomerVendorCommandResult(
                            Success: true,
                            Replayed: true,
                            ErrorCode: null,
                            Applied: storedApplied,
                            State: stored.State,
                            Acknowledgement: storedAck);
                    }

                    if (_options.ExecuteCommands && _acknowledgementSigner is not null && envelope is not null)
                    {
                        var expiredSha = VendorOperationalCommandValidator.ComputePayloadSha256(envelope.PayloadJson);
                        var signedExpired = await _acknowledgementSigner.TrySignV2Async(
                            verification.Payload,
                            expiredSha,
                            tenantId: null,
                            result: VendorCommandAcknowledgementValidator.ResultExpired,
                            errorCode: VendorCommandCodes.Expired,
                            processingStartedAtUtc: processingStartedAtUtc,
                            processingCompletedAtUtc: _timeProvider.GetUtcNow().ToUniversalTime(),
                            cancellationToken: cancellationToken);
                        return new CustomerVendorCommandResult(
                            Success: false,
                            Replayed: false,
                            ErrorCode: VendorCommandCodes.Expired,
                            Applied: false,
                            State: Domain.VendorOperationalCommandInbox.StateExpired,
                            Acknowledgement: signedExpired?.Envelope);
                    }
                }

                return Failure(verification.ErrorCode ?? VendorCommandCodes.PayloadInvalid);
            }

            var payload = verification.Payload;
            var payloadSha256 = VendorOperationalCommandValidator.ComputePayloadSha256(envelope!.PayloadJson);
            var commandId = Guid.ParseExact(payload.CommandId, "D");

            return await ConsumeWithinTransactionAsync(
                payload, payloadSha256, verification.KeyId!, commandId, processingStartedAtUtc, cancellationToken);
        }
        catch (Exception exception) when (CompanySeatConcurrency.IsRetryableFailure(exception))
        {
            // Deadlock victim or lock timeout: nothing was committed by this delivery, so it has
            // no final outcome and the same envelope may be delivered again.
            _logger.LogWarning(
                "Vendor command {CommandId} lost a lock race and can be retried. ExceptionType={ExceptionType}.",
                verification.Payload?.CommandId,
                exception.GetType().Name);
            return Failure(VendorCommandCodes.ConsumerBusy);
        }
    }

    private async Task<CustomerVendorCommandResult> ConsumeWithinTransactionAsync(
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        string vendorKeyId,
        Guid commandId,
        DateTimeOffset processingStartedAtUtc,
        CancellationToken cancellationToken)
    {
        await using var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        if (!await TryAcquireTransactionLockAsync(cancellationToken))
            return Failure(VendorCommandCodes.ConsumerBusy);

        var installationId = payload.InstallationId;

        var existing = await _database.VendorOperationalCommandInbox
            .SingleOrDefaultAsync(item => item.CommandId == commandId, cancellationToken);
        if (existing is not null)
        {
            if (_options.ExecuteCommands &&
                string.Equals(existing.State, Domain.VendorOperationalCommandInbox.StateFailed, StringComparison.Ordinal))
            {
                return await RetryFailedExecutionAsync(
                    existing, payload, payloadSha256, processingStartedAtUtc, transaction, cancellationToken);
            }

            return await ReplayAsync(existing, payload, payloadSha256, transaction, cancellationToken);
        }

        // Signed values are ordinal (D-131). A SQL Server collation may compare them
        // case-insensitively, so the database predicate only narrows the candidates and the exact
        // comparison that decides is ordinal. The bounded Take keeps the read independent of how
        // many rows a hostile collation could pull in.
        var nonceCandidates = await _database.VendorOperationalCommandInbox.AsNoTracking()
            .Where(item => item.InstallationId == installationId && item.Nonce == payload.Nonce)
            .Select(item => item.Nonce)
            .Take(MaximumOrdinalCandidates)
            .ToListAsync(cancellationToken);
        if (nonceCandidates.Any(candidate => string.Equals(candidate, payload.Nonce, StringComparison.Ordinal)))
            return await RejectAsync(
                payload, payloadSha256, null, VendorCommandCodes.ReplayDetected, processingStartedAtUtc, transaction, cancellationToken);

        // Monotonic sequence per installation: an equal or older sequence is refused, so a stored
        // command can never be replaced by a re-issued copy with different content. The
        // installation identifier is compared ordinally for the same reason as the nonce.
        var sequenceCandidates = await _database.VendorOperationalCommandInbox.AsNoTracking()
            .Where(item => item.InstallationId == installationId)
            .OrderByDescending(item => item.Sequence)
            .Select(item => new { item.InstallationId, item.Sequence })
            .Take(MaximumOrdinalCandidates)
            .ToListAsync(cancellationToken);
        var latestSequence = sequenceCandidates
            .Where(candidate => string.Equals(candidate.InstallationId, installationId, StringComparison.Ordinal))
            .Select(candidate => (int?)candidate.Sequence)
            .FirstOrDefault();
        if (latestSequence is { } lastSequence && payload.Sequence <= lastSequence)
            return await RejectAsync(
                payload, payloadSha256, null, VendorCommandCodes.SequenceInvalid, processingStartedAtUtc, transaction, cancellationToken);

        // The verifier checked the deadline before this delivery queued for the application lock
        // (up to the full lock timeout). A command that expired while waiting must never be
        // recorded, so the deadline is evaluated again inside the transaction, right before the
        // insert, and an expired command still writes nothing.
        var now = _timeProvider.GetUtcNow();
        if (payload.ExpiresAtUtc <= now)
            return await RejectAsync(
                payload, payloadSha256, null, VendorCommandCodes.Expired, processingStartedAtUtc, transaction, cancellationToken);

        // D-127/D-099: the runtime binds to the current, active installation identity. A retired or
        // reactivation-required identity can not accept a command for this installation.
        var identityCandidates = await _database.InstallationIdentities.AsNoTracking()
            .Where(item =>
                item.InstallationId == installationId &&
                item.State == Domain.InstallationIdentity.StateCurrent)
            .Select(item => item.InstallationId)
            .Take(MaximumOrdinalCandidates)
            .ToListAsync(cancellationToken);
        if (!identityCandidates.Any(candidate =>
                string.Equals(candidate, installationId, StringComparison.Ordinal)))
            return await RejectAsync(
                payload, payloadSha256, null, VendorCommandCodes.BindingMismatch, processingStartedAtUtc, transaction, cancellationToken);

        // D-089: the signed customer reference must identify an existing active tenant on this
        // installation. A command never creates a tenant, and the payload carries no trusted
        // tenant identifier (only the signed reference binds the command).
        var candidateTenants = await _database.Tenants.AsNoTracking()
            .Where(item => item.CustomerReference == payload.CustomerReference)
            .Take(2)
            .ToListAsync(cancellationToken);
        var tenant = candidateTenants.Count == 1 &&
            string.Equals(candidateTenants[0].CustomerReference, payload.CustomerReference, StringComparison.Ordinal) &&
            candidateTenants[0].IsActive
                ? candidateTenants[0]
                : null;
        if (tenant is null)
            return await RejectAsync(
                payload, payloadSha256, null, VendorCommandCodes.BindingMismatch, processingStartedAtUtc, transaction, cancellationToken);

        // Optional license binding check (Stage 2): when the signed command targets a specific
        // LicenseId, verify that this installation holds a matching installed license record.
        // Only the Current row counts: a Superseded row is audit history and must never authorize
        // execution (Issue #936). The database predicate narrows the candidates; the deciding
        // comparison is ordinal in memory, exactly like the nonce/sequence checks.
        if (_options.ExecuteCommands && !string.IsNullOrWhiteSpace(payload.LicenseId))
        {
            var licenseCandidates = await _database.InstalledLicenses.AsNoTracking()
                .Where(item =>
                    item.InstallationId == installationId &&
                    item.LicenseId == payload.LicenseId &&
                    item.State == Domain.InstalledLicense.StateCurrent)
                .Select(item => new { item.InstallationId, item.LicenseId, item.Sequence, item.State })
                .Take(MaximumOrdinalCandidates)
                .ToListAsync(cancellationToken);
            var matchedLicense = licenseCandidates.Any(item =>
                string.Equals(item.InstallationId, installationId, StringComparison.Ordinal) &&
                string.Equals(item.LicenseId, payload.LicenseId, StringComparison.Ordinal) &&
                string.Equals(item.State, Domain.InstalledLicense.StateCurrent, StringComparison.Ordinal) &&
                (!payload.LicenseSequence.HasValue || item.Sequence >= payload.LicenseSequence.Value));
            if (!matchedLicense)
                return await RejectAsync(
                    payload, payloadSha256, tenant.Id, VendorCommandCodes.BindingMismatch, processingStartedAtUtc, transaction, cancellationToken);
        }

        Guid? companyId = null;
        if (payload.CompanyReference is not null)
        {
            // The company scope resolves only through the Vendor-signed setup record; a company
            // that was never provisioned with that reference is never targeted by a command.
            var candidateScopes = await (
                from record in _database.CompanySetupRecords.AsNoTracking()
                join company in _database.Companies.AsNoTracking() on record.CompanyId equals company.Id
                where record.CompanyReference == payload.CompanyReference &&
                    record.InstallationId == installationId
                select new
                {
                    record.CompanyReference,
                    record.InstallationId,
                    record.CompanyId,
                    company.TenantId,
                })
                .Take(2)
                .ToListAsync(cancellationToken);
            // The signed company reference AND the installation it was provisioned for must both
            // match ordinally. The database predicate only narrows the candidates: a case-insensitive
            // collation could return a setup record of another installation whose reference differs
            // only by case, so the deciding comparison is ordinal, exactly like the nonce/sequence.
            var scope = candidateScopes.Count == 1 &&
                string.Equals(candidateScopes[0].CompanyReference, payload.CompanyReference, StringComparison.Ordinal) &&
                string.Equals(candidateScopes[0].InstallationId, installationId, StringComparison.Ordinal)
                    ? candidateScopes[0]
                    : null;
            if (scope is null || scope.TenantId != tenant.Id)
                return await RejectAsync(
                    payload, payloadSha256, tenant.Id, VendorCommandCodes.BindingMismatch, processingStartedAtUtc, transaction, cancellationToken);

            companyId = scope.CompanyId;
        }

        // The binding reads above can wait on other sessions, so the deadline is evaluated once more
        // with a fresh instant right before the rows are staged.
        now = _timeProvider.GetUtcNow();
        if (payload.ExpiresAtUtc <= now)
            return await RejectAsync(
                payload, payloadSha256, tenant.Id, VendorCommandCodes.Expired, processingStartedAtUtc, transaction, cancellationToken);

        var nowUtc = now.UtcDateTime;
        var inbox = new Domain.VendorOperationalCommandInbox
        {
            CommandId = commandId,
            InstallationId = installationId,
            CustomerReference = payload.CustomerReference,
            CompanyReference = payload.CompanyReference,
            TenantId = tenant.Id,
            CompanyId = companyId,
            Sequence = payload.Sequence,
            Nonce = payload.Nonce,
            Action = payload.Action,
            ReasonCode = payload.ReasonCode,
            ReasonNote = payload.ReasonNote,
            ReferenceDocument = payload.ReferenceDocument,
            LicenseId = payload.LicenseId,
            LicenseSequence = payload.LicenseSequence,
            VendorKeyId = vendorKeyId,
            IssuedAtUtc = payload.IssuedAtUtc.UtcDateTime,
            ExpiresAtUtc = payload.ExpiresAtUtc.UtcDateTime,
            PayloadSha256 = payloadSha256,
            State = Domain.VendorOperationalCommandInbox.StateValidated,
            ReceivedAtUtc = nowUtc
        };

        if (!_options.ExecuteCommands)
        {
            _database.VendorOperationalCommandInbox.Add(inbox);
            _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
            {
                TenantId = tenant.Id,
                CompanyId = companyId,
                EventType = AuditRecorded,
                EntityType = AuditEntityType,
                EntityId = commandId.ToString("D"),
                OccurredAtUtc = nowUtc,
                CorrelationId = commandId.ToString("D"),
                DetailsJson = JsonSerializer.Serialize(new
                {
                    action = payload.Action,
                    sequence = payload.Sequence,
                    companyReference = payload.CompanyReference
                }, JsonOptions)
            });

            return await CommitInboxRowAsync(
                inbox, payload, payloadSha256, applied: false, acknowledgement: null, transaction, cancellationToken);
        }

        // Stage 2/3 real execution path (D-026, D-098, D-099, D-131):
        // Execute the operational control transition atomically, never deleting or altering
        // accounting data, and produce a signed ACK v2 receipt proving real execution.
        var executionOutcome = await ExecuteAndPrepareAckAsync(
            inbox,
            isNewRow: true,
            payload,
            payloadSha256,
            tenant.Id,
            companyId,
            processingStartedAtUtc,
            cancellationToken);

        if (executionOutcome.ExpiredBeforeCommit)
        {
            return await RejectAsync(
                payload, payloadSha256, tenant.Id, VendorCommandCodes.Expired, processingStartedAtUtc, transaction, cancellationToken);
        }

        return await CommitInboxRowAsync(
            inbox,
            payload,
            payloadSha256,
            applied: executionOutcome.Applied,
            acknowledgement: executionOutcome.Acknowledgement,
            transaction,
            cancellationToken,
            failureErrorCode: executionOutcome.FailureErrorCode);
    }

    private async Task<CustomerVendorCommandResult> RetryFailedExecutionAsync(
        Domain.VendorOperationalCommandInbox existing,
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        DateTimeOffset processingStartedAtUtc,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (!MatchStoredCommand(existing, payload, payloadSha256))
            return await RejectAsync(
                payload, payloadSha256, existing.TenantId, VendorCommandCodes.BindingMismatch, processingStartedAtUtc, transaction, cancellationToken);

        var now = _timeProvider.GetUtcNow();
        if (payload.ExpiresAtUtc <= now)
            return await RejectAsync(
                payload, payloadSha256, existing.TenantId, VendorCommandCodes.Expired, processingStartedAtUtc, transaction, cancellationToken);

        if (existing.TenantId is null)
            return await RejectAsync(
                payload, payloadSha256, null, VendorCommandCodes.BindingMismatch, processingStartedAtUtc, transaction, cancellationToken);

        var outcome = await ExecuteAndPrepareAckAsync(
            existing,
            isNewRow: false,
            payload,
            payloadSha256,
            existing.TenantId.Value,
            existing.CompanyId,
            processingStartedAtUtc,
            cancellationToken);

        if (outcome.ExpiredBeforeCommit)
        {
            return await RejectAsync(
                payload, payloadSha256, existing.TenantId, VendorCommandCodes.Expired, processingStartedAtUtc, transaction, cancellationToken);
        }

        using (_database.BeginVendorCommandExecutionScope())
        {
            await _database.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        if (!outcome.Applied)
        {
            return new CustomerVendorCommandResult(
                Success: false,
                Replayed: false,
                ErrorCode: outcome.FailureErrorCode ?? VendorCommandCodes.ApplyFailed,
                Applied: false,
                State: existing.State,
                Acknowledgement: outcome.Acknowledgement);
        }

        return new CustomerVendorCommandResult(
            Success: true,
            Replayed: false,
            ErrorCode: null,
            Applied: true,
            State: Domain.VendorOperationalCommandInbox.StateApplied,
            Acknowledgement: outcome.Acknowledgement);
    }

    private async Task<(bool Applied, bool ExpiredBeforeCommit, string? FailureErrorCode, VendorCommandAcknowledgementEnvelope? Acknowledgement)>
        ExecuteAndPrepareAckAsync(
            Domain.VendorOperationalCommandInbox inbox,
            bool isNewRow,
            VendorOperationalCommandPayload payload,
            string payloadSha256,
            Guid tenantId,
            Guid? companyId,
            DateTimeOffset processingStartedAtUtc,
            CancellationToken cancellationToken)
    {
        bool applied;
        string? failureErrorCode = null;
        try
        {
            if (_effectHook is not null)
            {
                await _effectHook.BeforeApplyAsync(payload, tenantId, companyId, cancellationToken);
            }

            // Supersede any older unapplied Validated/Failed rows on the same installation whose
            // scope overlaps this newly applied command (installation-wide overlaps every company).
            var priorPendingRows = await _database.VendorOperationalCommandInbox
                .Where(item =>
                    item.InstallationId == payload.InstallationId &&
                    item.Sequence < payload.Sequence &&
                    (item.State == Domain.VendorOperationalCommandInbox.StateValidated ||
                     item.State == Domain.VendorOperationalCommandInbox.StateFailed))
                .ToListAsync(cancellationToken);

            // Re-check expiry AFTER all awaited preparation work and BEFORE mutating prior rows
            // or committing Applied, so a slow hook/query can never commit a post-expiry Lock/Unlock.
            var nowBeforeCommit = _timeProvider.GetUtcNow();
            if (payload.ExpiresAtUtc <= nowBeforeCommit)
            {
                return (Applied: false, ExpiredBeforeCommit: true, FailureErrorCode: VendorCommandCodes.Expired, Acknowledgement: null);
            }

            foreach (var prior in priorPendingRows)
            {
                if (!string.Equals(prior.InstallationId, payload.InstallationId, StringComparison.Ordinal))
                    continue;

                var overlaps = prior.CompanyReference is null ||
                    payload.CompanyReference is null ||
                    string.Equals(prior.CompanyReference, payload.CompanyReference, StringComparison.Ordinal);
                if (!overlaps)
                    continue;

                prior.State = prior.ExpiresAtUtc <= nowBeforeCommit.UtcDateTime
                    ? Domain.VendorOperationalCommandInbox.StateExpired
                    : Domain.VendorOperationalCommandInbox.StateSuperseded;
            }

            applied = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException &&
                                          !CompanySeatConcurrency.IsRetryableFailure(exception))
        {
            _logger.LogWarning(
                "Stage 2 execution of Vendor command {CommandId} failed with {ExceptionType}; recording Failed state for safe retry.",
                payload.CommandId,
                exception.GetType().Name);
            applied = false;
            failureErrorCode = VendorCommandCodes.ApplyFailed;
        }

        var completedAtUtc = _timeProvider.GetUtcNow().ToUniversalTime();
        if (completedAtUtc < processingStartedAtUtc)
        {
            completedAtUtc = processingStartedAtUtc;
        }

        var processingMs = (int)Math.Clamp(
            Math.Round((completedAtUtc - processingStartedAtUtc).TotalMilliseconds, MidpointRounding.AwayFromZero),
            0,
            int.MaxValue);

        inbox.ProcessingStartedAtUtc = processingStartedAtUtc.UtcDateTime;
        inbox.ProcessingCompletedAtUtc = completedAtUtc.UtcDateTime;
        inbox.ProcessingMilliseconds = processingMs;

        SignedCustomerCommandAcknowledgement? signedAck = null;
        if (applied)
        {
            inbox.State = Domain.VendorOperationalCommandInbox.StateApplied;
            inbox.AppliedAtUtc = completedAtUtc.UtcDateTime;
            inbox.ExecutionErrorCode = null;

            if (_acknowledgementSigner is not null)
            {
                signedAck = await _acknowledgementSigner.TrySignV2Async(
                    payload,
                    payloadSha256,
                    tenantId,
                    VendorCommandAcknowledgementValidator.ResultApplied,
                    errorCode: null,
                    processingStartedAtUtc,
                    completedAtUtc,
                    cancellationToken);
            }
        }
        else
        {
            inbox.State = Domain.VendorOperationalCommandInbox.StateFailed;
            inbox.AppliedAtUtc = null;
            inbox.ExecutionErrorCode = failureErrorCode;

            if (_acknowledgementSigner is not null)
            {
                signedAck = await _acknowledgementSigner.TrySignV2Async(
                    payload,
                    payloadSha256,
                    tenantId,
                    VendorCommandAcknowledgementValidator.ResultFailed,
                    errorCode: failureErrorCode,
                    processingStartedAtUtc,
                    completedAtUtc,
                    cancellationToken);
            }
        }

        if (signedAck is not null)
        {
            inbox.AcknowledgementId = signedAck.AcknowledgementId;
            inbox.AcknowledgementSigningKeyId = signedAck.SigningKeyId;
            inbox.AcknowledgementResult = signedAck.Result;
            inbox.AcknowledgementEnvelopeJson = JsonSerializer.Serialize(signedAck.Envelope, JsonOptions);
        }
        else
        {
            // Never retain a stale prior receipt (e.g. a Failed receipt) when the latest outcome
            // succeeded or changed while signing was unavailable; it can be signed lazily on recovery.
            inbox.AcknowledgementId = null;
            inbox.AcknowledgementSigningKeyId = null;
            inbox.AcknowledgementResult = null;
            inbox.AcknowledgementEnvelopeJson = null;
        }

        if (isNewRow)
        {
            _database.VendorOperationalCommandInbox.Add(inbox);
        }

        _database.SecurityAuditEvents.Add(new Domain.SecurityAuditEvent
        {
            TenantId = tenantId,
            CompanyId = companyId,
            EventType = applied ? AuditApplied : AuditApplyFailed,
            EntityType = AuditEntityType,
            EntityId = inbox.CommandId.ToString("D"),
            OccurredAtUtc = completedAtUtc.UtcDateTime,
            CorrelationId = inbox.CommandId.ToString("D"),
            DetailsJson = JsonSerializer.Serialize(new
            {
                action = payload.Action,
                sequence = payload.Sequence,
                companyReference = payload.CompanyReference,
                state = inbox.State,
                processingMilliseconds = processingMs,
                errorCode = failureErrorCode,
                acknowledgementId = signedAck?.AcknowledgementId
            }, JsonOptions)
        });

        return (applied, ExpiredBeforeCommit: false, failureErrorCode, signedAck?.Envelope);
    }

    private async Task<CustomerVendorCommandResult> CommitInboxRowAsync(
        Domain.VendorOperationalCommandInbox inbox,
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        bool applied,
        VendorCommandAcknowledgementEnvelope? acknowledgement,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken,
        string? failureErrorCode = null)
    {
        var commandId = inbox.CommandId;
        try
        {
            if (_options.ExecuteCommands)
            {
                using (_database.BeginVendorCommandExecutionScope())
                {
                    await _database.SaveChangesAsync(cancellationToken);
                }
            }
            else
            {
                await _database.SaveChangesAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            // Only the exception type and the engine error numbers are logged: EF Core messages and
            // SqlException messages can contain column values, so neither is written.
            _logger.LogWarning(
                "Persisting Vendor command {CommandId} failed with {ExceptionType} and SQL error numbers {SqlErrorNumbers}; the delivery was not recorded.",
                commandId,
                exception.GetType().Name,
                DescribeSqlErrors(exception));

            await RollbackQuietlyAsync(transaction, cancellationToken);
            _database.ChangeTracker.Clear();

            // A concurrent SQL Server delivery of the same command won the unique CommandId or
            // (InstallationId, Sequence) index after this one passed its checks. Answer from the
            // stored row exactly like a duplicate delivery; nothing is recorded twice.
            var concurrent = await _database.VendorOperationalCommandInbox.AsNoTracking()
                .SingleOrDefaultAsync(item => item.CommandId == commandId, cancellationToken);
            if (concurrent is not null)
            {
                if (!MatchStoredCommand(concurrent, payload, payloadSha256))
                    return Failure(VendorCommandCodes.BindingMismatch);

                var concurrentApplied = string.Equals(
                    concurrent.State,
                    Domain.VendorOperationalCommandInbox.StateApplied,
                    StringComparison.Ordinal);
                return new CustomerVendorCommandResult(
                    Success: true,
                    Replayed: true,
                    ErrorCode: null,
                    Applied: concurrentApplied,
                    State: concurrent.State,
                    Acknowledgement: DeserializeStoredAcknowledgement(concurrent.AcknowledgementEnvelopeJson));
            }

            return Failure(VendorCommandCodes.PersistenceConflict);
        }

        _logger.LogInformation(
            "Vendor command {CommandId} committed. State={State} Applied={Applied} Action={Action} Sequence={Sequence} CompanyReference={CompanyReference}.",
            commandId,
            inbox.State,
            applied,
            payload.Action,
            payload.Sequence,
            payload.CompanyReference ?? "(installation)");

        if (_options.ExecuteCommands && !applied)
        {
            return new CustomerVendorCommandResult(
                Success: false,
                Replayed: false,
                ErrorCode: failureErrorCode ?? VendorCommandCodes.ApplyFailed,
                Applied: false,
                State: inbox.State,
                Acknowledgement: acknowledgement);
        }

        return new CustomerVendorCommandResult(
            Success: true,
            Replayed: false,
            ErrorCode: null,
            Applied: applied,
            State: inbox.State,
            Acknowledgement: acknowledgement);
    }

    private static VendorCommandAcknowledgementEnvelope? DeserializeStoredAcknowledgement(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonSerializer.Deserialize<VendorCommandAcknowledgementEnvelope>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Finds the stored delivery of an authenticated command whose payload parsed but expired, so
    /// a retry of an already accepted command still learns its stored success. Nothing is written
    /// and no audit row is produced by this read.
    /// </summary>
    private async Task<Domain.VendorOperationalCommandInbox?> FindStoredDeliveryAsync(
        VendorOperationalCommandPayload payload,
        VendorOperationalCommandEnvelope envelope,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParseExact(payload.CommandId, "D", out var commandId))
            return null;

        var payloadSha256 = VendorOperationalCommandValidator.ComputePayloadSha256(envelope.PayloadJson);
        var stored = await _database.VendorOperationalCommandInbox.AsNoTracking()
            .SingleOrDefaultAsync(item => item.CommandId == commandId, cancellationToken);
        return stored is not null && MatchStoredCommand(stored, payload, payloadSha256) ? stored : null;
    }

    private static CustomerVendorCommandResult Replayed() => new(true, true, null);

    private async Task<CustomerVendorCommandResult> ReplayAsync(
        Domain.VendorOperationalCommandInbox existing,
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        if (!MatchStoredCommand(existing, payload, payloadSha256))
            return Failure(VendorCommandCodes.BindingMismatch);

        var isApplied = string.Equals(
            existing.State,
            Domain.VendorOperationalCommandInbox.StateApplied,
            StringComparison.Ordinal);

        var ackEnvelope = DeserializeStoredAcknowledgement(existing.AcknowledgementEnvelopeJson);
        if (isApplied && ackEnvelope is null && _options.ExecuteCommands && _acknowledgementSigner is not null)
        {
            var recovered = await SignMissingAppliedAcknowledgementOnRowAsync(
                existing, payload, payloadSha256, cancellationToken);
            if (recovered is not null)
            {
                using (_database.BeginVendorCommandExecutionScope())
                {
                    await _database.SaveChangesAsync(cancellationToken);
                }

                ackEnvelope = recovered;
            }
        }

        // A duplicate delivery learns the stored outcome only (and lazily signs a missing Applied
        // receipt from the original persisted execution timestamps without re-running effects).
        await transaction.CommitAsync(cancellationToken);
        return new CustomerVendorCommandResult(
            Success: true,
            Replayed: true,
            ErrorCode: null,
            Applied: isApplied,
            State: existing.State,
            Acknowledgement: ackEnvelope);
    }

    private async Task<VendorCommandAcknowledgementEnvelope?> TryRecoverMissingAppliedAcknowledgementAsync(
        Guid commandId,
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        CancellationToken cancellationToken)
    {
        if (_acknowledgementSigner is null)
            return null;

        await using var transaction = await _database.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, cancellationToken);
        if (!await TryAcquireTransactionLockAsync(cancellationToken))
            return null;

        var tracked = await _database.VendorOperationalCommandInbox
            .SingleOrDefaultAsync(item => item.CommandId == commandId, cancellationToken);
        if (tracked is null ||
            !string.Equals(tracked.State, Domain.VendorOperationalCommandInbox.StateApplied, StringComparison.Ordinal))
        {
            await transaction.CommitAsync(cancellationToken);
            return null;
        }

        var existingAck = DeserializeStoredAcknowledgement(tracked.AcknowledgementEnvelopeJson);
        if (existingAck is not null)
        {
            await transaction.CommitAsync(cancellationToken);
            return existingAck;
        }

        var recovered = await SignMissingAppliedAcknowledgementOnRowAsync(
            tracked, payload, payloadSha256, cancellationToken);
        if (recovered is not null)
        {
            using (_database.BeginVendorCommandExecutionScope())
            {
                await _database.SaveChangesAsync(cancellationToken);
            }
        }

        await transaction.CommitAsync(cancellationToken);
        return recovered;
    }

    private async Task<VendorCommandAcknowledgementEnvelope?> SignMissingAppliedAcknowledgementOnRowAsync(
        Domain.VendorOperationalCommandInbox existing,
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        CancellationToken cancellationToken)
    {
        if (_acknowledgementSigner is null)
            return null;

        var startedAt = existing.ProcessingStartedAtUtc.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(existing.ProcessingStartedAtUtc.Value, DateTimeKind.Utc))
            : new DateTimeOffset(DateTime.SpecifyKind(existing.AppliedAtUtc ?? existing.ReceivedAtUtc, DateTimeKind.Utc));
        var completedAt = existing.ProcessingCompletedAtUtc.HasValue
            ? new DateTimeOffset(DateTime.SpecifyKind(existing.ProcessingCompletedAtUtc.Value, DateTimeKind.Utc))
            : new DateTimeOffset(DateTime.SpecifyKind(existing.AppliedAtUtc ?? existing.ReceivedAtUtc, DateTimeKind.Utc));
        if (completedAt < startedAt)
            completedAt = startedAt;

        var signed = await _acknowledgementSigner.TrySignV2Async(
            payload,
            payloadSha256,
            existing.TenantId,
            VendorCommandAcknowledgementValidator.ResultApplied,
            errorCode: null,
            startedAt,
            completedAt,
            cancellationToken);
        if (signed is null)
            return null;

        existing.AcknowledgementId = signed.AcknowledgementId;
        existing.AcknowledgementSigningKeyId = signed.SigningKeyId;
        existing.AcknowledgementResult = signed.Result;
        existing.AcknowledgementEnvelopeJson = JsonSerializer.Serialize(signed.Envelope, JsonOptions);
        return signed.Envelope;
    }

    /// <summary>
    /// A stored command is replayed only when the delivery is identical (same sequence, nonce and
    /// payload digest). The same command id with different content is a conflict, never an update.
    /// </summary>
    private static bool MatchStoredCommand(
        Domain.VendorOperationalCommandInbox existing,
        VendorOperationalCommandPayload payload,
        string payloadSha256) =>
        existing.Sequence == payload.Sequence &&
        string.Equals(existing.Nonce, payload.Nonce, StringComparison.Ordinal) &&
        string.Equals(existing.PayloadSha256, payloadSha256, StringComparison.Ordinal) &&
        string.Equals(existing.InstallationId, payload.InstallationId, StringComparison.Ordinal) &&
        string.Equals(existing.Action, payload.Action, StringComparison.Ordinal);

    /// <summary>
    /// Refuses an authenticated command with a stable code. Nothing is written, so the refusal
    /// consumes no sequence and is never mistaken for a successful replay; a later delivery of the
    /// same envelope is evaluated again and may end differently.
    /// </summary>
    private async Task<CustomerVendorCommandResult> RejectAsync(
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        Guid? tenantId,
        string errorCode,
        DateTimeOffset processingStartedAtUtc,
        IDbContextTransaction transaction,
        CancellationToken cancellationToken)
    {
        await RollbackQuietlyAsync(transaction, cancellationToken);

        _logger.LogInformation(
            "Vendor command {CommandId} was refused. ErrorCode={ErrorCode} Sequence={Sequence}.",
            payload.CommandId,
            errorCode,
            payload.Sequence);

        // D-134: retryable binding refusals (e.g. license or company not yet provisioned) are not
        // stable outcomes and may succeed on redelivery, so never emit a terminal Rejected ACK for
        // BindingMismatch that would lock the Vendor command out of a future Applied receipt.
        VendorCommandAcknowledgementEnvelope? signedRejectionAck = null;
        if (_options.ExecuteCommands &&
            _acknowledgementSigner is not null &&
            !string.Equals(errorCode, VendorCommandCodes.BindingMismatch, StringComparison.Ordinal))
        {
            var ackResult = string.Equals(errorCode, VendorCommandCodes.Expired, StringComparison.Ordinal)
                ? VendorCommandAcknowledgementValidator.ResultExpired
                : VendorCommandAcknowledgementValidator.ResultRejected;
            var signed = await _acknowledgementSigner.TrySignV2Async(
                payload,
                payloadSha256,
                tenantId,
                ackResult,
                errorCode,
                processingStartedAtUtc,
                _timeProvider.GetUtcNow().ToUniversalTime(),
                cancellationToken);
            signedRejectionAck = signed?.Envelope;
        }

        return new CustomerVendorCommandResult(
            Success: false,
            Replayed: false,
            ErrorCode: errorCode,
            Applied: false,
            State: null,
            Acknowledgement: signedRejectionAck);
    }

    private static CustomerVendorCommandResult Failure(string errorCode) =>
        new(false, false, errorCode);

    private async Task<bool> TryAcquireTransactionLockAsync(CancellationToken cancellationToken)
    {
        if (!_database.Database.IsSqlServer())
            return true;

        var result = new SqlParameter("@result", SqlDbType.Int)
        {
            Direction = ParameterDirection.Output
        };
        await _database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', " +
            "@LockOwner = 'Transaction', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", ConsumerLockResource),
                new SqlParameter("@timeout", LockTimeoutMilliseconds)
            },
            cancellationToken);

        // 0 = granted immediately, 1 = granted after waiting; negative values are timeout, cancellation, deadlock, error.
        return result.Value is int code && code >= 0;
    }

    /// <summary>
    /// The numeric SQL Server errors of a failed write (a unique-index violation is 2601/2627) as a
    /// comma-separated list. Numbers only: neither the message nor any column value is logged.
    /// </summary>
    private static string DescribeSqlErrors(DbUpdateException exception)
    {
        var numbers = new List<string>();
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException)
                numbers.AddRange(sqlException.Errors.Cast<SqlError>().Select(error => error.Number.ToString(CultureInfo.InvariantCulture)));
        }

        return numbers.Count == 0 ? "(none)" : string.Join(",", numbers.Distinct(StringComparer.Ordinal));
    }

    private static async Task RollbackQuietlyAsync(
        IDbContextTransaction? transaction,
        CancellationToken cancellationToken)
    {
        if (transaction is null)
            return;

        try
        {
            await transaction.RollbackAsync(cancellationToken);
        }
        catch (Exception exception) when (exception is InvalidOperationException or ObjectDisposedException)
        {
            // The transaction is already completed or gone; nothing to roll back.
        }
    }
}
