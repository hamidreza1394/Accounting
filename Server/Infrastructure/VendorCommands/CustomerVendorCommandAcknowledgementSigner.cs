using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Logging;

namespace Infrastructure.VendorCommands;

/// <summary>Result of signing a Customer ACK v2 envelope for a processed Vendor command.</summary>
public sealed record SignedCustomerCommandAcknowledgement(
    Guid AcknowledgementId,
    string SigningKeyId,
    string Result,
    VendorCommandAcknowledgementEnvelope Envelope);

public interface ICustomerVendorCommandAcknowledgementSigner
{
    Task<SignedCustomerCommandAcknowledgement?> TrySignV2Async(
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        Guid? tenantId,
        string result,
        string? errorCode,
        DateTimeOffset processingStartedAtUtc,
        DateTimeOffset processingCompletedAtUtc,
        CancellationToken cancellationToken);
}

/// <summary>
/// Produces cryptographically signed ACK v2 receipts (D-131) using the installation's existing
/// acknowledgement signing provider and self-verifies every signature against the local
/// acknowledgement trust store before returning or persisting it. Never produces an unsigned or
/// unverifiable receipt.
/// </summary>
public sealed class CustomerVendorCommandAcknowledgementSigner(
    ICustomerProvisioningAcknowledgementSigningProvider signingProvider,
    ICustomerProvisioningAcknowledgementTrustStore trustStore,
    TimeProvider timeProvider,
    ILogger<CustomerVendorCommandAcknowledgementSigner> logger) : ICustomerVendorCommandAcknowledgementSigner
{
    public async Task<SignedCustomerCommandAcknowledgement?> TrySignV2Async(
        VendorOperationalCommandPayload payload,
        string payloadSha256,
        Guid? tenantId,
        string result,
        string? errorCode,
        DateTimeOffset processingStartedAtUtc,
        DateTimeOffset processingCompletedAtUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);

        var startedUtc = processingStartedAtUtc.ToUniversalTime();
        var completedUtc = processingCompletedAtUtc.ToUniversalTime();
        if (completedUtc < startedUtc)
        {
            completedUtc = startedUtc;
        }

        var durationMs = Math.Clamp(
            (long)Math.Round((completedUtc - startedUtc).TotalMilliseconds, MidpointRounding.AwayFromZero),
            0L,
            VendorCommandAcknowledgementValidator.MaxProcessingMilliseconds);

        var acknowledgementId = Guid.NewGuid();
        var ack = new VendorCommandAcknowledgementV2(
            SchemaVersion: VendorCommandAcknowledgementValidator.SchemaVersionV2,
            AcknowledgementId: acknowledgementId.ToString("D"),
            CommandId: payload.CommandId,
            TenantId: tenantId?.ToString("D"),
            CustomerReference: payload.CustomerReference,
            InstallationId: payload.InstallationId,
            LicenseId: payload.LicenseId,
            CompanyReference: payload.CompanyReference,
            Action: payload.Action,
            Sequence: payload.Sequence,
            CommandNonce: payload.Nonce,
            CommandHash: payloadSha256,
            Result: result,
            ProcessingStartedAtUtc: startedUtc,
            ProcessingCompletedAtUtc: completedUtc,
            ProcessingMilliseconds: durationMs,
            ErrorCode: errorCode);

        var canonicalJson = VendorCommandAcknowledgementValidator.SerializeV2(ack);
        var payloadBytes = Encoding.UTF8.GetBytes(canonicalJson);

        CustomerProvisioningAcknowledgementSigningResult signing;
        try
        {
            signing = await signingProvider.SignAsync(payloadBytes, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not AccessViolationException)
        {
            logger.LogWarning(
                "Signing operational command ACK v2 for command {CommandId} failed with {ExceptionType}.",
                payload.CommandId,
                exception.GetType().Name);
            return null;
        }

        if (!signing.Success ||
            string.IsNullOrWhiteSpace(signing.KeyId) ||
            string.IsNullOrWhiteSpace(signing.SignatureBase64))
        {
            return null;
        }

        if (!trustStore.TryGetPublicKey(signing.KeyId, out var trustedPublicKey))
        {
            logger.LogWarning(
                "Operational command ACK v2 signing key {KeyId} is not present in local acknowledgement trust store; ACK omitted.",
                signing.KeyId);
            return null;
        }

        var envelope = new VendorCommandAcknowledgementEnvelope(
            FormatVersion: VendorCommandAcknowledgementValidator.FormatVersionV2,
            KeyId: signing.KeyId,
            Algorithm: LicenseAlgorithms.EcdsaP256Sha256,
            AcknowledgementJson: canonicalJson,
            SignatureBase64: signing.SignatureBase64);

        // Fail closed: never persist or return an acknowledgement that fails strict contract verification.
        var verifyNow = timeProvider.GetUtcNow().ToUniversalTime();
        if (verifyNow < completedUtc)
        {
            verifyNow = completedUtc;
        }

        if (!VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
                envelope,
                trustedPublicKey,
                payload.CommandId,
                payload.Sequence,
                payload.Nonce,
                payloadSha256,
                payload.CustomerReference,
                payload.InstallationId,
                payload.CompanyReference,
                payload.LicenseId,
                payload.Action,
                verifyNow,
                out _,
                out var verificationError))
        {
            logger.LogWarning(
                "Self-verification of operational command ACK v2 for command {CommandId} failed with {ErrorCode}; ACK omitted.",
                payload.CommandId,
                verificationError);
            return null;
        }

        return new SignedCustomerCommandAcknowledgement(acknowledgementId, signing.KeyId, result, envelope);
    }
}
