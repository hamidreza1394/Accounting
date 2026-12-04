using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Host.Signing;

/// <summary>Outcome of processing a Customer-signed operational command acknowledgement (v1 or v2).</summary>
public sealed record VendorOperationalCommandAcknowledgementProcessResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode,
    bool Replayed,
    VendorOperationalCommand? Command)
{
    public static VendorOperationalCommandAcknowledgementProcessResult Success(
        VendorOperationalCommand command,
        bool replayed) =>
        new(true, StatusCodes.Status200OK, null, replayed, command);

    public static VendorOperationalCommandAcknowledgementProcessResult Failure(
        int statusCode,
        string errorCode) =>
        new(false, statusCode, errorCode, false, null);
}

/// <summary>
/// Stage 4 Vendor-side Customer acknowledgement intake processor (D-131).
/// <list type="bullet">
/// <item>Verifies cryptographic signature, Trust Store key validity, and customer/installation binding BEFORE idempotency checks.</item>
/// <item>Validates v1 and v2 acknowledgements via <see cref="VendorCommandAcknowledgementValidator.TryValidateAndVerifyAnyVersion"/>.</item>
/// <item>Enforces <c>CommandId</c>, <c>CommandHash</c>, <c>Sequence</c>, <c>Nonce</c>, <c>CustomerReference</c>, <c>InstallationId</c>, <c>CompanyReference</c>, <c>LicenseId</c>, and <c>Action</c> exact ordinal matching.</item>
/// <item>Protects against replay and duplicate <c>AcknowledgementId</c> across commands under <c>Serializable</c> row locking.</item>
/// <item>Never mutates command state on invalid, untrusted, out-of-scope, or conflicting acknowledgements.</item>
/// </list>
/// </summary>
public sealed class VendorOperationalCommandAcknowledgementService(
    VendorDbContext db,
    ProvisioningAcknowledgementTrustStore trustStore,
    IVendorAuditWriter audit,
    TimeProvider timeProvider,
    ILogger<VendorOperationalCommandAcknowledgementService> logger)
{
    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    public async Task<VendorOperationalCommandAcknowledgementProcessResult> ProcessAsync(
        Guid id,
        VendorCommandAcknowledgementEnvelope? envelope,
        Guid? operatorUserId,
        string? operatorUserName,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        if (id == Guid.Empty)
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status400BadRequest,
                "invalid_command_id");

        if (envelope is null ||
            string.IsNullOrWhiteSpace(envelope.KeyId) ||
            string.IsNullOrWhiteSpace(envelope.AcknowledgementJson) ||
            string.IsNullOrWhiteSpace(envelope.SignatureBase64))
        {
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status400BadRequest,
                "invalid_acknowledgement_envelope");
        }

        var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
        var effectiveCorrelationId = string.IsNullOrWhiteSpace(correlationId)
            ? Guid.NewGuid().ToString("N")
            : correlationId.Trim();

        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var command = await db.OperationalCommands
            .FromSqlInterpolated(
                $"SELECT * FROM [VendorOperationalCommands] WITH (UPDLOCK, ROWLOCK) WHERE [Id] = {id}")
            .SingleOrDefaultAsync(cancellationToken);

        if (command is null)
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status404NotFound,
                "operational_command_not_found");

        string? expectedLicenseNumber = null;
        if (command.LicenseId.HasValue)
        {
            expectedLicenseNumber = await db.Licenses.AsNoTracking()
                .Where(item => item.Id == command.LicenseId.Value)
                .Select(item => item.LicenseNumber)
                .SingleOrDefaultAsync(cancellationToken);
        }

        // 1. Trust store & customer/installation key scope verification FIRST (before any idempotency shortcut).
        if (!trustStore.TryGetTrustedPublicKey(envelope.KeyId, out var publicKey))
        {
            await RecordRejectedAckAuditAsync(command, operatorUserId, effectiveCorrelationId, "acknowledgement_key_untrusted", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status403Forbidden,
                "acknowledgement_key_untrusted");
        }

        if (!trustStore.IsTrustedForInstallation(envelope.KeyId, command.CustomerReference, command.InstallationCode))
        {
            await RecordRejectedAckAuditAsync(command, operatorUserId, effectiveCorrelationId, "acknowledgement_key_scope_mismatch", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status403Forbidden,
                "acknowledgement_key_scope_mismatch");
        }

        // 2. Cryptographic signature & contract verification (v1 + v2 compatible).
        if (!VendorCommandAcknowledgementValidator.TryValidateAndVerifyAnyVersion(
                envelope,
                publicKey.Span,
                command.CommandId,
                command.Sequence,
                command.Nonce,
                command.PayloadSha256,
                command.CustomerReference,
                command.InstallationCode,
                command.CompanyReference,
                expectedLicenseNumber,
                command.Action,
                nowUtc,
                out var verifiedAck,
                out var validationError) ||
            verifiedAck is null)
        {
            var errorCode = string.IsNullOrWhiteSpace(validationError)
                ? "acknowledgement_verification_failed"
                : validationError;
            await RecordRejectedAckAuditAsync(command, operatorUserId, effectiveCorrelationId, errorCode, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status400BadRequest,
                errorCode);
        }

        var ackDigest = ComputeAcknowledgementDigest(envelope.AcknowledgementJson, envelope.KeyId);
        Guid? incomingAckId = null;
        if (!string.IsNullOrWhiteSpace(verifiedAck.AcknowledgementId) &&
            Guid.TryParseExact(verifiedAck.AcknowledgementId, "D", out var parsedAckId))
        {
            incomingAckId = parsedAckId;
        }

        // 3. Exact idempotent replay check (constant-time digest match).
        if (!string.IsNullOrWhiteSpace(command.AcknowledgementDigest))
        {
            var storedBytes = Encoding.UTF8.GetBytes(command.AcknowledgementDigest);
            var incomingBytes = Encoding.UTF8.GetBytes(ackDigest);
            var exactSameAck = storedBytes.Length == incomingBytes.Length &&
                CryptographicOperations.FixedTimeEquals(storedBytes, incomingBytes);

            if (exactSameAck)
            {
                await transaction.CommitAsync(cancellationToken);
                return VendorOperationalCommandAcknowledgementProcessResult.Success(command, replayed: true);
            }

            // A command that previously recorded a transient Failed ACK MAY receive a new verified
            // ACK with a distinct AcknowledgementId after the customer retries execution.
            var canSupersedeFailedAck =
                string.Equals(command.Status, VendorOperationalCommandStatuses.Failed, StringComparison.Ordinal) &&
                (!incomingAckId.HasValue || command.AcknowledgementId != incomingAckId);

            if (!canSupersedeFailedAck)
            {
                await RecordRejectedAckAuditAsync(command, operatorUserId, effectiveCorrelationId, "acknowledgement_conflict", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                    StatusCodes.Status409Conflict,
                    "acknowledgement_conflict");
            }
        }

        // 4. Global AcknowledgementId replay guard across all commands (v2).
        if (incomingAckId.HasValue)
        {
            var duplicateAckId = await db.OperationalCommands.AsNoTracking()
                .AnyAsync(
                    item => item.Id != command.Id && item.AcknowledgementId == incomingAckId.Value,
                    cancellationToken);
            if (duplicateAckId)
            {
                await RecordRejectedAckAuditAsync(command, operatorUserId, effectiveCorrelationId, "acknowledgement_id_replay", cancellationToken);
                await transaction.CommitAsync(cancellationToken);
                return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                    StatusCodes.Status409Conflict,
                    "acknowledgement_id_replay");
            }
        }

        // 5. Prior state validation: never allow mutating Superseded or terminal Applied/Rejected commands.
        var targetStatus = MapAcknowledgementResultToStatus(verifiedAck.Result);
        if (targetStatus is null)
        {
            await RecordRejectedAckAuditAsync(command, operatorUserId, effectiveCorrelationId, "acknowledgement_result_unsupported", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status400BadRequest,
                "acknowledgement_result_unsupported");
        }

        if (!IsAllowedTransition(command, targetStatus, verifiedAck))
        {
            await RecordRejectedAckAuditAsync(command, operatorUserId, effectiveCorrelationId, "acknowledgement_state_conflict", cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status409Conflict,
                "acknowledgement_state_conflict");
        }

        // 6. Apply verified transition, real execution timings, history entry, and tamper-evident audit.
        var previousStatus = command.Status;
        command.Status = targetStatus;
        command.AcknowledgementId = incomingAckId;
        command.AcknowledgementTenantId = verifiedAck.TenantId;
        command.AcknowledgementKeyId = envelope.KeyId;
        command.AcknowledgementResult = verifiedAck.Result;
        command.AcknowledgementErrorCode = verifiedAck.ErrorCode;
        command.AcknowledgementDigest = ackDigest;
        command.AcknowledgementEnvelopeJson = JsonSerializer.Serialize(envelope, EnvelopeJsonOptions);
        command.ProcessingStartedAtUtc = verifiedAck.ProcessingStartedAtUtc;
        command.ProcessingCompletedAtUtc = verifiedAck.ProcessingCompletedAtUtc;
        command.ProcessingMilliseconds = verifiedAck.ProcessingMilliseconds;
        command.AcknowledgedAtUtc = nowUtc;
        command.UpdatedAtUtc = nowUtc;

        db.OperationalCommandHistories.Add(new VendorOperationalCommandHistory
        {
            Id = Guid.NewGuid(),
            OperationalCommandId = command.Id,
            EventType = targetStatus,
            FromStatus = previousStatus,
            ToStatus = targetStatus,
            ActorUserId = operatorUserId,
            ActorUserName = string.IsNullOrWhiteSpace(operatorUserName) ? "customer-m2m" : operatorUserName.Trim(),
            Note = BuildHistoryNote(verifiedAck),
            CorrelationId = effectiveCorrelationId,
            OccurredAtUtc = nowUtc
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception)
        {
            logger.LogWarning(
                "Saving operational command acknowledgement for {CommandId} hit persistence conflict ({ExceptionType}).",
                command.CommandId,
                exception.GetType().Name);
            return VendorOperationalCommandAcknowledgementProcessResult.Failure(
                StatusCodes.Status409Conflict,
                "acknowledgement_persistence_conflict");
        }

        await audit.AppendAsync(new VendorAuditWriteRequest(
            operatorUserId,
            "vendor.operational-command.acknowledged",
            nameof(VendorOperationalCommand),
            command.Id.ToString("D"),
            effectiveCorrelationId), cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return VendorOperationalCommandAcknowledgementProcessResult.Success(command, replayed: false);
    }

    private static string? MapAcknowledgementResultToStatus(string result) => result switch
    {
        VendorCommandAcknowledgementValidator.ResultApplied => VendorOperationalCommandStatuses.Applied,
        VendorCommandAcknowledgementValidator.ResultAlreadyApplied => VendorOperationalCommandStatuses.Applied,
        VendorCommandAcknowledgementValidator.ResultRejected => VendorOperationalCommandStatuses.Rejected,
        VendorCommandAcknowledgementValidator.ResultFailed => VendorOperationalCommandStatuses.Failed,
        VendorCommandAcknowledgementValidator.ResultExpired => VendorOperationalCommandStatuses.Expired,
        _ => null
    };

    private static bool IsAllowedTransition(
        VendorOperationalCommand command,
        string targetStatus,
        VerifiedVendorCommandAcknowledgement verifiedAck)
    {
        // Defense-in-depth: never accept an Applied receipt whose reported completion time is
        // strictly after the command's signed expiry deadline.
        if (string.Equals(targetStatus, VendorOperationalCommandStatuses.Applied, StringComparison.Ordinal) &&
            verifiedAck.ProcessingCompletedAtUtc > command.ExpiresAtUtc)
        {
            return false;
        }

        if (string.Equals(command.Status, VendorOperationalCommandStatuses.Issued, StringComparison.Ordinal) ||
            string.Equals(command.Status, VendorOperationalCommandStatuses.Delivered, StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(command.Status, VendorOperationalCommandStatuses.Failed, StringComparison.Ordinal))
        {
            return string.Equals(targetStatus, VendorOperationalCommandStatuses.Applied, StringComparison.Ordinal) ||
                   string.Equals(targetStatus, VendorOperationalCommandStatuses.Rejected, StringComparison.Ordinal) ||
                   string.Equals(targetStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal);
        }

        if (string.Equals(command.Status, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal))
        {
            // Allow attaching a verified Expired receipt, or an Applied receipt proving execution
            // completed before the command's expiry deadline (e.g. air-gapped offline ACK upload).
            return string.Equals(targetStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal) ||
                   string.Equals(targetStatus, VendorOperationalCommandStatuses.Applied, StringComparison.Ordinal);
        }

        return false;
    }

    private static string BuildHistoryNote(VerifiedVendorCommandAcknowledgement ack)
    {
        var parts = new List<string> { $"ACK v{ack.SchemaVersion} result={ack.Result}" };
        if (ack.ProcessingMilliseconds.HasValue)
            parts.Add($"duration={ack.ProcessingMilliseconds.Value}ms");
        if (!string.IsNullOrWhiteSpace(ack.ErrorCode))
            parts.Add($"error={ack.ErrorCode}");
        var note = string.Join("; ", parts);
        return note.Length <= 500 ? note : note[..500];
    }

    private static string ComputeAcknowledgementDigest(string acknowledgementJson, string keyId)
    {
        var bytes = Encoding.UTF8.GetBytes(acknowledgementJson + "\n" + keyId);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private async Task RecordRejectedAckAuditAsync(
        VendorOperationalCommand command,
        Guid? operatorUserId,
        string correlationId,
        string reasonCode,
        CancellationToken cancellationToken)
    {
        logger.LogWarning(
            "Rejected operational command acknowledgement for command {CommandId}. Reason={ReasonCode}.",
            command.CommandId,
            reasonCode);

        await audit.AppendAsync(new VendorAuditWriteRequest(
            operatorUserId,
            "vendor.operational-command.ack-rejected",
            nameof(VendorOperationalCommand),
            command.Id.ToString("D"),
            correlationId), cancellationToken);
    }
}
