using System.Data;
using System.Globalization;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Server-authoritative lifecycle & issuance service for Phase 1 Vendor operational commands
/// (D-131 / D-134). Enforces ownership binding, per-installation monotonic sequence allocation
/// under a SQL Server application lock, dedicated signing + public-trust self-verification,
/// tamper-checked offline export, and transactional hash-chained audit logging.
/// </summary>
public sealed class VendorOperationalCommandIssuanceService(
    VendorDbContext db,
    VendorOperationalCommandEnvelopeFactory envelopeFactory,
    OperationalCommandSigningTrustStore trustStore,
    IVendorAuditWriter audit,
    TimeProvider timeProvider,
    ILogger<VendorOperationalCommandIssuanceService> logger)
{
    private static readonly JsonSerializerOptions EnvelopeJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    private static readonly JsonSerializerOptions ProvisioningJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false
    };

    private static readonly JsonSerializerOptions LicenseEnvelopeJsonOptions = new()
    {
        PropertyNameCaseInsensitive = false
    };

    public async Task<VendorOperationalCommandIssueResult> IssueAsync(
        CreateVendorOperationalCommandRequest request,
        Guid actorUserId,
        string actorUserName,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        if (actorUserId == Guid.Empty || string.IsNullOrWhiteSpace(actorUserName))
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status403Forbidden, "invalid_actor");

        var validationError = VendorOperationalCommandRules.ValidateCreate(request, out var input);
        if (validationError is not null || input is null)
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status400BadRequest, validationError ?? "invalid_command");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellationToken);

        bool lockAcquired;
        try
        {
            lockAcquired = await TryAcquireInstallationSequenceLockAsync(input.InstallationId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            logger.LogError(
                "Operational command sequence lock failed for installation {InstallationId} with {ExceptionType}.",
                input.InstallationId,
                exception.GetType().Name);
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "operational_command_sequence_unavailable");
        }

        if (!lockAcquired)
        {
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "operational_command_sequence_unavailable");
        }

        var customer = await db.Customers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == input.CustomerId, cancellationToken);
        if (customer is null)
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status404NotFound, "customer_not_found");
        if (!VendorOperationalCommandRules.IsTargetStatusEligible(customer.Status))
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status409Conflict, "customer_status_not_eligible");

        var installation = await db.Installations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == input.InstallationId, cancellationToken);
        if (installation is null)
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status404NotFound, "installation_not_found");
        if (installation.CustomerId != customer.Id)
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status409Conflict, "installation_customer_mismatch");
        if (!VendorOperationalCommandRules.IsTargetStatusEligible(installation.Status))
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status409Conflict, "installation_status_not_eligible");

        if (string.IsNullOrWhiteSpace(customer.CustomerNumber) || string.IsNullOrWhiteSpace(installation.InstallationCode))
            return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status409Conflict, "target_reference_missing");

        string? licenseIdValue = null;
        int? licenseSequenceValue = null;
        if (input.LicenseId.HasValue)
        {
            var license = await db.Licenses.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == input.LicenseId.Value, cancellationToken);
            if (license is null || license.CustomerId != customer.Id || license.InstallationId != installation.Id)
                return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status409Conflict, "license_installation_mismatch");
            if (!string.Equals(license.Status, "Issued", StringComparison.Ordinal) || license.LastIssuedSequence < 1)
                return VendorOperationalCommandIssueResult.Failure(StatusCodes.Status409Conflict, "license_not_issued");

            licenseIdValue = license.Id.ToString("D");
            licenseSequenceValue = license.LastIssuedSequence;
        }

        if (input.CompanyReference is not null)
        {
            var boundCompanies = await ResolveBoundCompaniesAsync(customer.Id, installation.Id, cancellationToken);
            if (!boundCompanies.Any(item => string.Equals(item.CompanyReference, input.CompanyReference, StringComparison.Ordinal)))
            {
                return VendorOperationalCommandIssueResult.Failure(
                    StatusCodes.Status400BadRequest,
                    "company_reference_not_bound_to_installation");
            }
        }

        var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();

        // Load all active open commands on this installation inside the per-installation
        // application lock and filter ordinally in memory using ScopesOverlap so SQL Server's
        // default case-insensitive collation never misclassifies company references and so
        // installation-wide (CompanyReference == null) properly overlaps every company scope.
        var installationOpenCommands = await db.OperationalCommands
            .Where(item =>
                item.InstallationId == installation.Id &&
                (item.Status == VendorOperationalCommandStatuses.Issued ||
                 item.Status == VendorOperationalCommandStatuses.Delivered) &&
                item.ExpiresAtUtc > nowUtc)
            .OrderByDescending(item => item.Sequence)
            .ToListAsync(cancellationToken);

        var openCommands = installationOpenCommands
            .Where(item => VendorOperationalCommandRules.ScopesOverlap(item.CompanyReference, input.CompanyReference))
            .ToList();

        if (openCommands.Count > 0 && !input.SupersedeOpenCommands)
        {
            var conflictError = VendorOperationalCommandRules.ClassifyOverlapError(
                openCommands.Select(item => (item.CompanyReference, item.Action)),
                input.CompanyReference,
                input.Action);
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status409Conflict,
                conflictError);
        }

        var previousSequence = await db.OperationalCommands.AsNoTracking()
            .Where(item => item.InstallationId == installation.Id)
            .Select(item => (int?)item.Sequence)
            .MaxAsync(cancellationToken) ?? 0;
        if (previousSequence == int.MaxValue)
        {
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "operational_command_sequence_exhausted");
        }

        var nextSequence = previousSequence + 1;
        var commandEntityId = Guid.NewGuid();
        var commandId = Guid.NewGuid().ToString("D");
        var nonce = VendorOperationalCommandRules.GenerateNonce();
        var expiresAtUtc = nowUtc.AddHours(input.LifetimeHours);

        var payload = new VendorOperationalCommandPayload(
            SchemaVersion: VendorOperationalCommandValidator.CurrentSchemaVersion,
            CommandId: commandId,
            Sequence: nextSequence,
            CustomerReference: customer.CustomerNumber,
            InstallationId: installation.InstallationCode,
            Action: input.Action,
            ReasonCode: input.ReasonCode,
            ReasonNote: input.ReasonNote,
            ReferenceDocument: input.ReferenceDocument,
            IssuedAtUtc: nowUtc,
            ExpiresAtUtc: expiresAtUtc,
            Nonce: nonce,
            CompanyReference: input.CompanyReference,
            LicenseId: licenseIdValue,
            LicenseSequence: licenseSequenceValue);

        VendorOperationalCommandEnvelopeCreationResult creation;
        try
        {
            creation = await envelopeFactory.CreateAsync(payload, nowUtc, cancellationToken)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (TimeoutException)
        {
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "operational_command_signing_unavailable");
        }

        if (!creation.Succeeded || creation.Envelope is null || string.IsNullOrWhiteSpace(creation.PayloadSha256))
        {
            return VendorOperationalCommandIssueResult.Failure(
                creation.IsUnavailable ? StatusCodes.Status503ServiceUnavailable : StatusCodes.Status400BadRequest,
                creation.ErrorCode ?? "operational_command_signing_unavailable");
        }

        var envelope = creation.Envelope;
        if (!trustStore.TryGetTrustedPublicKey(envelope.KeyId, out var trustedPublicKey))
        {
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "operational_command_signing_trust_unavailable");
        }

        var verifyNowUtc = timeProvider.GetUtcNow().ToUniversalTime();
        if (!VendorOperationalCommandValidator.TryValidateAndVerify(
                envelope,
                trustedPublicKey.Span,
                verifyNowUtc,
                out var verifiedPayload,
                out _) ||
            verifiedPayload is null ||
            !string.Equals(verifiedPayload.CommandId, commandId, StringComparison.Ordinal) ||
            verifiedPayload.Sequence != nextSequence ||
            !string.Equals(verifiedPayload.InstallationId, installation.InstallationCode, StringComparison.Ordinal) ||
            !string.Equals(verifiedPayload.CustomerReference, customer.CustomerNumber, StringComparison.Ordinal) ||
            !string.Equals(verifiedPayload.Action, input.Action, StringComparison.Ordinal))
        {
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "operational_command_signature_verification_failed");
        }

        var envelopeJson = JsonSerializer.Serialize(envelope, EnvelopeJsonOptions);
        var effectiveCorrelationId = NormalizeCorrelationId(correlationId);

        var command = new VendorOperationalCommand
        {
            Id = commandEntityId,
            CommandId = commandId,
            CustomerId = customer.Id,
            InstallationId = installation.Id,
            LicenseId = input.LicenseId,
            CustomerReference = customer.CustomerNumber,
            InstallationCode = installation.InstallationCode,
            CompanyReference = input.CompanyReference,
            LicenseSequence = licenseSequenceValue,
            Sequence = nextSequence,
            Action = input.Action,
            Status = VendorOperationalCommandStatuses.Issued,
            ReasonCode = input.ReasonCode,
            ReasonNote = input.ReasonNote,
            ReferenceDocument = input.ReferenceDocument,
            Nonce = nonce,
            PayloadJson = envelope.PayloadJson,
            PayloadSha256 = creation.PayloadSha256,
            KeyId = envelope.KeyId,
            Algorithm = envelope.Algorithm,
            SignatureBase64 = envelope.SignatureBase64,
            EnvelopeJson = envelopeJson,
            IssuedByUserId = actorUserId,
            IssuedByUserName = actorUserName.Trim(),
            IssuedAtUtc = nowUtc,
            ExpiresAtUtc = expiresAtUtc,
            ExportCount = 0,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc
        };
        db.OperationalCommands.Add(command);

        db.OperationalCommandHistories.Add(new VendorOperationalCommandHistory
        {
            Id = Guid.NewGuid(),
            OperationalCommandId = command.Id,
            EventType = VendorOperationalCommandHistoryEvents.Issued,
            FromStatus = null,
            ToStatus = VendorOperationalCommandStatuses.Issued,
            ActorUserId = actorUserId,
            ActorUserName = actorUserName.Trim(),
            Note = input.ReasonNote,
            CorrelationId = effectiveCorrelationId,
            OccurredAtUtc = nowUtc
        });

        foreach (var open in openCommands)
        {
            var previousStatus = open.Status;
            open.Status = VendorOperationalCommandStatuses.Superseded;
            open.SupersededAtUtc = nowUtc;
            open.SupersededByCommandId = command.Id;
            open.UpdatedAtUtc = nowUtc;

            db.OperationalCommandHistories.Add(new VendorOperationalCommandHistory
            {
                Id = Guid.NewGuid(),
                OperationalCommandId = open.Id,
                EventType = VendorOperationalCommandHistoryEvents.Superseded,
                FromStatus = previousStatus,
                ToStatus = VendorOperationalCommandStatuses.Superseded,
                ActorUserId = actorUserId,
                ActorUserName = actorUserName.Trim(),
                Note = $"Superseded by sequence {nextSequence}",
                CorrelationId = effectiveCorrelationId,
                OccurredAtUtc = nowUtc
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException exception) when (IsUniqueConstraintViolation(exception))
        {
            VendorUniqueConflictLog.Log(logger, exception);
            return VendorOperationalCommandIssueResult.Failure(
                StatusCodes.Status409Conflict,
                "operational_command_sequence_conflict");
        }

        foreach (var open in openCommands)
        {
            await audit.AppendAsync(new VendorAuditWriteRequest(
                actorUserId,
                "vendor.operational-command.superseded",
                nameof(VendorOperationalCommand),
                open.Id.ToString("D"),
                effectiveCorrelationId), cancellationToken);
        }

        await audit.AppendAsync(new VendorAuditWriteRequest(
            actorUserId,
            "vendor.operational-command.issued",
            nameof(VendorOperationalCommand),
            command.Id.ToString("D"),
            effectiveCorrelationId), cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return VendorOperationalCommandIssueResult.Success(command);
    }

    public async Task<VendorOperationalCommandExportResult> ExportEnvelopeAsync(
        Guid id,
        Guid actorUserId,
        string actorUserName,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        if (actorUserId == Guid.Empty || string.IsNullOrWhiteSpace(actorUserName))
            return VendorOperationalCommandExportResult.Failure(StatusCodes.Status403Forbidden, "invalid_actor");

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var command = await db.OperationalCommands.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (command is null)
            return VendorOperationalCommandExportResult.Failure(StatusCodes.Status404NotFound, "operational_command_not_found");

        var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
        var effectiveStatus = VendorOperationalCommandRules.ComputeEffectiveStatus(
            command.Status, command.ExpiresAtUtc, nowUtc);
        if (!VendorOperationalCommandRules.CanExport(effectiveStatus))
        {
            var code = string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal)
                ? "operational_command_expired"
                : "operational_command_not_exportable";
            return VendorOperationalCommandExportResult.Failure(StatusCodes.Status409Conflict, code);
        }

        // Verify stored envelope integrity and signature before handing out the offline file.
        VendorOperationalCommandEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(
                command.EnvelopeJson, EnvelopeJsonOptions);
        }
        catch (JsonException)
        {
            return VendorOperationalCommandExportResult.Failure(
                StatusCodes.Status409Conflict,
                "operational_command_integrity_failed");
        }

        if (envelope is null ||
            !string.Equals(envelope.PayloadJson, command.PayloadJson, StringComparison.Ordinal) ||
            !string.Equals(
                VendorOperationalCommandValidator.ComputePayloadSha256(envelope.PayloadJson),
                command.PayloadSha256,
                StringComparison.Ordinal))
        {
            return VendorOperationalCommandExportResult.Failure(
                StatusCodes.Status409Conflict,
                "operational_command_integrity_failed");
        }

        if (!trustStore.TryGetTrustedPublicKey(envelope.KeyId, out var trustedPublicKey))
        {
            return VendorOperationalCommandExportResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "operational_command_signing_trust_unavailable");
        }

        if (!VendorOperationalCommandValidator.TryValidateAndVerify(
                envelope,
                trustedPublicKey.Span,
                nowUtc,
                out var verifiedPayload,
                out _) ||
            verifiedPayload is null ||
            !string.Equals(verifiedPayload.CommandId, command.CommandId, StringComparison.Ordinal))
        {
            return VendorOperationalCommandExportResult.Failure(
                StatusCodes.Status409Conflict,
                "operational_command_integrity_failed");
        }

        var effectiveCorrelationId = NormalizeCorrelationId(correlationId);
        command.ExportCount += 1;
        command.LastExportedAtUtc = nowUtc;
        command.UpdatedAtUtc = nowUtc;

        db.OperationalCommandHistories.Add(new VendorOperationalCommandHistory
        {
            Id = Guid.NewGuid(),
            OperationalCommandId = command.Id,
            EventType = VendorOperationalCommandHistoryEvents.Exported,
            FromStatus = command.Status,
            ToStatus = command.Status,
            ActorUserId = actorUserId,
            ActorUserName = actorUserName.Trim(),
            Note = $"Offline signed envelope exported (download #{command.ExportCount})",
            CorrelationId = effectiveCorrelationId,
            OccurredAtUtc = nowUtc
        });

        await db.SaveChangesAsync(cancellationToken);
        await audit.AppendAsync(new VendorAuditWriteRequest(
            actorUserId,
            "vendor.operational-command.exported",
            nameof(VendorOperationalCommand),
            command.Id.ToString("D"),
            effectiveCorrelationId), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var fileName = VendorOperationalCommandRules.BuildDownloadFileName(
            command.InstallationCode, command.Sequence, command.CommandId);
        return VendorOperationalCommandExportResult.Success(command.EnvelopeJson, fileName, command.PayloadSha256);
    }

    public async Task<VendorOperationalCommandTransitionResult> MarkDeliveredAsync(
        Guid id,
        MarkOperationalCommandDeliveredRequest request,
        Guid actorUserId,
        string actorUserName,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        if (actorUserId == Guid.Empty || string.IsNullOrWhiteSpace(actorUserName))
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status403Forbidden, "invalid_actor");

        if (!TryParseRowVersion(request.RowVersion, out var expectedVersion))
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status400BadRequest, "invalid_row_version");

        var noteError = VendorOperationalCommandRules.ValidateTransitionNote(request.Note, out var cleanedNote);
        if (noteError is not null)
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status400BadRequest, noteError);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var command = await db.OperationalCommands.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (command is null)
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status404NotFound, "operational_command_not_found");

        var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
        var effectiveStatus = VendorOperationalCommandRules.ComputeEffectiveStatus(
            command.Status, command.ExpiresAtUtc, nowUtc);
        if (!VendorOperationalCommandRules.CanMarkDelivered(effectiveStatus))
        {
            var code = string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal)
                ? "operational_command_expired"
                : "operational_command_transition_invalid";
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status409Conflict, code);
        }

        var previousStatus = command.Status;
        var effectiveCorrelationId = NormalizeCorrelationId(correlationId);

        db.Entry(command).Property(item => item.RowVersion).OriginalValue = expectedVersion;
        command.Status = VendorOperationalCommandStatuses.Delivered;
        command.DeliveredAtUtc = nowUtc;
        command.UpdatedAtUtc = nowUtc;

        db.OperationalCommandHistories.Add(new VendorOperationalCommandHistory
        {
            Id = Guid.NewGuid(),
            OperationalCommandId = command.Id,
            EventType = VendorOperationalCommandHistoryEvents.Delivered,
            FromStatus = previousStatus,
            ToStatus = VendorOperationalCommandStatuses.Delivered,
            ActorUserId = actorUserId,
            ActorUserName = actorUserName.Trim(),
            Note = cleanedNote,
            CorrelationId = effectiveCorrelationId,
            OccurredAtUtc = nowUtc
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VendorOperationalCommandTransitionResult.Failure(
                StatusCodes.Status409Conflict,
                "stale_operational_command_version");
        }

        await audit.AppendAsync(new VendorAuditWriteRequest(
            actorUserId,
            "vendor.operational-command.delivered",
            nameof(VendorOperationalCommand),
            command.Id.ToString("D"),
            effectiveCorrelationId), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return VendorOperationalCommandTransitionResult.Success(command);
    }

    public async Task<VendorOperationalCommandTransitionResult> SupersedeAsync(
        Guid id,
        SupersedeOperationalCommandRequest request,
        Guid actorUserId,
        string actorUserName,
        string? correlationId,
        CancellationToken cancellationToken)
    {
        if (actorUserId == Guid.Empty || string.IsNullOrWhiteSpace(actorUserName))
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status403Forbidden, "invalid_actor");

        if (!TryParseRowVersion(request.RowVersion, out var expectedVersion))
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status400BadRequest, "invalid_row_version");

        var noteError = VendorOperationalCommandRules.ValidateTransitionNote(request.Note, out var cleanedNote);
        if (noteError is not null)
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status400BadRequest, noteError);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var command = await db.OperationalCommands.SingleOrDefaultAsync(item => item.Id == id, cancellationToken);
        if (command is null)
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status404NotFound, "operational_command_not_found");

        var nowUtc = timeProvider.GetUtcNow().ToUniversalTime();
        var effectiveStatus = VendorOperationalCommandRules.ComputeEffectiveStatus(
            command.Status, command.ExpiresAtUtc, nowUtc);
        if (!VendorOperationalCommandRules.CanSupersede(effectiveStatus))
        {
            var code = string.Equals(effectiveStatus, VendorOperationalCommandStatuses.Expired, StringComparison.Ordinal)
                ? "operational_command_expired"
                : "operational_command_transition_invalid";
            return VendorOperationalCommandTransitionResult.Failure(StatusCodes.Status409Conflict, code);
        }

        var previousStatus = command.Status;
        var effectiveCorrelationId = NormalizeCorrelationId(correlationId);

        db.Entry(command).Property(item => item.RowVersion).OriginalValue = expectedVersion;
        command.Status = VendorOperationalCommandStatuses.Superseded;
        command.SupersededAtUtc = nowUtc;
        command.UpdatedAtUtc = nowUtc;

        db.OperationalCommandHistories.Add(new VendorOperationalCommandHistory
        {
            Id = Guid.NewGuid(),
            OperationalCommandId = command.Id,
            EventType = VendorOperationalCommandHistoryEvents.Superseded,
            FromStatus = previousStatus,
            ToStatus = VendorOperationalCommandStatuses.Superseded,
            ActorUserId = actorUserId,
            ActorUserName = actorUserName.Trim(),
            Note = cleanedNote,
            CorrelationId = effectiveCorrelationId,
            OccurredAtUtc = nowUtc
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return VendorOperationalCommandTransitionResult.Failure(
                StatusCodes.Status409Conflict,
                "stale_operational_command_version");
        }

        await audit.AppendAsync(new VendorAuditWriteRequest(
            actorUserId,
            "vendor.operational-command.superseded",
            nameof(VendorOperationalCommand),
            command.Id.ToString("D"),
            effectiveCorrelationId), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return VendorOperationalCommandTransitionResult.Success(command);
    }

    /// <summary>
    /// Resolves server-authoritative company references bound to a customer installation from
    /// issued v2 licenses and persisted provisioning packages.
    /// </summary>
    public async Task<IReadOnlyList<BoundInstallationCompanyOption>> ResolveBoundCompaniesAsync(
        Guid customerId,
        Guid installationId,
        CancellationToken cancellationToken)
    {
        var results = new Dictionary<string, string?>(StringComparer.Ordinal);

        // 1. Persisted provisioning requests for this customer & installation.
        var provisioningPayloads = await db.ProvisioningRequests.AsNoTracking()
            .Where(item => item.CustomerId == customerId && item.InstallationId == installationId)
            .OrderByDescending(item => item.CreatedAtUtc)
            .Select(item => item.PayloadJson)
            .ToListAsync(cancellationToken);

        foreach (var raw in provisioningPayloads)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            try
            {
                var parsed = JsonSerializer.Deserialize<CustomerProvisioningPayload>(raw, ProvisioningJsonOptions);
                if (parsed is not null &&
                    !string.IsNullOrWhiteSpace(parsed.CompanyReference) &&
                    StructuralValidation.IsValidCompanyReference(parsed.CompanyReference))
                {
                    if (!results.ContainsKey(parsed.CompanyReference) || string.IsNullOrWhiteSpace(results[parsed.CompanyReference]))
                    {
                        results[parsed.CompanyReference] = string.IsNullOrWhiteSpace(parsed.CompanyName)
                            ? null
                            : parsed.CompanyName.Trim();
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore unparseable historical drafts; authoritative signed records still resolve.
            }
        }

        // 2. Issued v2 license envelopes for this customer & installation.
        var issuedLicenses = await db.Licenses.AsNoTracking()
            .Where(item => item.CustomerId == customerId && item.InstallationId == installationId && item.Status == "Issued")
            .Select(item => new { item.Id, item.LastIssuedSequence, item.CompanyEntitlementsDraftJson })
            .ToListAsync(cancellationToken);

        foreach (var license in issuedLicenses)
        {
            var descriptors = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(license.CompanyEntitlementsDraftJson) &&
                VendorLicenseCompanyDraft.TryParse(license.CompanyEntitlementsDraftJson, out var draft) &&
                draft is not null)
            {
                foreach (var entry in draft.Companies)
                {
                    descriptors[entry.CompanyReference] = entry.Descriptor;
                }
            }

            var envelopeJson = await db.SignedLicenseEnvelopes.AsNoTracking()
                .Where(item => item.LicenseId == license.Id && item.Sequence == license.LastIssuedSequence)
                .Select(item => item.EnvelopeJson)
                .SingleOrDefaultAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(envelopeJson)) continue;

            try
            {
                var envelope = JsonSerializer.Deserialize<LicenseEnvelope>(envelopeJson, LicenseEnvelopeJsonOptions);
                if (envelope is null || string.IsNullOrWhiteSpace(envelope.PayloadJson)) continue;
                var licensePayload = JsonSerializer.Deserialize<LicensePayload>(envelope.PayloadJson, LicenseEnvelopeJsonOptions);
                if (licensePayload?.CompanyEntitlements is null) continue;

                foreach (var entitlement in licensePayload.CompanyEntitlements)
                {
                    if (entitlement is null ||
                        string.IsNullOrWhiteSpace(entitlement.CompanyReference) ||
                        !StructuralValidation.IsValidCompanyReference(entitlement.CompanyReference))
                        continue;

                    descriptors.TryGetValue(entitlement.CompanyReference, out var descriptor);
                    if (!results.ContainsKey(entitlement.CompanyReference) || string.IsNullOrWhiteSpace(results[entitlement.CompanyReference]))
                    {
                        results[entitlement.CompanyReference] = descriptor;
                    }
                }
            }
            catch (JsonException)
            {
                // Ignore malformed historical envelopes.
            }
        }

        return results
            .OrderBy(pair => pair.Value ?? pair.Key, StringComparer.OrdinalIgnoreCase)
            .Select(pair => new BoundInstallationCompanyOption(pair.Key, pair.Value))
            .ToArray();
    }

    private async Task<bool> TryAcquireInstallationSequenceLockAsync(
        Guid installationId,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await using var command = connection.CreateCommand();
        command.Transaction = db.Database.CurrentTransaction!.GetDbTransaction();
        var resourceParam = command.CreateParameter();
        resourceParam.ParameterName = "@resource";
        resourceParam.Value = $"Faranou.Vendor.OpCmdSeq.v1:{installationId:N}";
        command.Parameters.Add(resourceParam);
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sys.sp_getapplock
                @Resource = @resource,
                @LockMode = N'Exclusive',
                @LockOwner = N'Transaction',
                @LockTimeout = 15000;
            SELECT @result;
            """;
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result is not null && Convert.ToInt32(result, CultureInfo.InvariantCulture) >= 0;
    }

    private static bool TryParseRowVersion(string? raw, out byte[] version)
    {
        version = [];
        if (string.IsNullOrWhiteSpace(raw)) return false;
        try
        {
            var decoded = Convert.FromBase64String(raw.Trim());
            if (decoded.Length != 8) return false;
            version = decoded;
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string NormalizeCorrelationId(string? correlationId) =>
        !string.IsNullOrWhiteSpace(correlationId) ? correlationId.Trim() : Guid.NewGuid().ToString("N");

    private static bool IsUniqueConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqlException { Number: 2601 or 2627 };
}

public sealed record BoundInstallationCompanyOption(
    string CompanyReference,
    string? DisplayName);

public sealed record VendorOperationalCommandIssueResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode,
    VendorOperationalCommand? Command)
{
    public static VendorOperationalCommandIssueResult Success(VendorOperationalCommand command) =>
        new(true, StatusCodes.Status201Created, null, command);

    public static VendorOperationalCommandIssueResult Failure(int statusCode, string errorCode) =>
        new(false, statusCode, errorCode, null);
}

public sealed record VendorOperationalCommandExportResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode,
    string? EnvelopeJson,
    string? FileName,
    string? PayloadSha256)
{
    public static VendorOperationalCommandExportResult Success(
        string envelopeJson,
        string fileName,
        string payloadSha256) =>
        new(true, StatusCodes.Status200OK, null, envelopeJson, fileName, payloadSha256);

    public static VendorOperationalCommandExportResult Failure(int statusCode, string errorCode) =>
        new(false, statusCode, errorCode, null, null, null);
}

public sealed record VendorOperationalCommandTransitionResult(
    bool Succeeded,
    int StatusCode,
    string? ErrorCode,
    VendorOperationalCommand? Command)
{
    public static VendorOperationalCommandTransitionResult Success(VendorOperationalCommand command) =>
        new(true, StatusCodes.Status200OK, null, command);

    public static VendorOperationalCommandTransitionResult Failure(int statusCode, string errorCode) =>
        new(false, statusCode, errorCode, null);
}
