using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Licensing;

/// <summary>
/// Vendor delivery packet identifiers for one license amendment. The envelope itself is imported
/// through <see cref="CustomerLicenseImportService"/>; these values only bind the outcome.
/// </summary>
public sealed record CustomerLicenseAmendmentPacket(
    string RequestId,
    string Nonce,
    string PayloadSha256,
    string CustomerReference);

public sealed record CustomerLicenseAmendmentAckResult(
    bool Acknowledged,
    string? NotAcknowledgedCode,
    string? ImportErrorCode,
    CustomerProvisioningAcknowledgementEnvelope? Acknowledgement);

/// <summary>
/// Produces the signed customer outcome for a Vendor license amendment (D-137 stage 4).
/// Contract: the outcome reflects the REAL import result. <c>Applied</c> is emitted only when an
/// installed license with exactly the delivered payload digest exists for this installation, and
/// its processed time is the stored import time, so a retry produces byte-identical canonical
/// acknowledgement JSON (the Vendor treats a different digest as a conflict). <c>Rejected</c> is
/// emitted only for stable policy outcomes the Vendor allow-lists; local or transient problems
/// (malformed packet, busy lock, unavailable signer) yield no acknowledgement so the Vendor row
/// stays Delivered and the operation can be retried. No Migration: state is the existing
/// <c>InstalledLicenses</c> row, and the signer/trust store are the provisioning ones.
/// </summary>
public sealed class CustomerLicenseAmendmentAcknowledgementService(
    Data.DatabaseContext database,
    CustomerLicenseImportService importService,
    ICustomerProvisioningAcknowledgementSigningProvider signer,
    ICustomerProvisioningAcknowledgementTrustStore trustStore,
    TimeProvider timeProvider,
    ILogger<CustomerLicenseAmendmentAcknowledgementService> logger)
{
    private const int MaximumEnvelopeJsonLength = 300_000;
    public const string ResultApplied = "Applied";
    public const string ResultRejected = "Rejected";

    // Stable policy outcomes that may be signed as Rejected. Each maps to a code the Vendor
    // allow-lists. Only outcomes decided AFTER signature verification are listed: tampered or
    // locally-misconfigured envelopes (signature_invalid, kid_*, algorithm_*, envelope_*,
    // payload_parse_failed/not_canonical, evaluation_invalid with a skewed clock,
    // offline_revocation_unavailable) and database failures (conflict/concurrency, which may even
    // mean another writer committed the same row) are transient/local: NO acknowledgement, so the
    // Vendor row stays Delivered and the operation is retryable.
    private static readonly Dictionary<string, string> StableRejections = new(StringComparer.Ordinal)
    {
        ["license_status_policy_unapproved"] = "license_status_policy_unapproved",
        ["license_id_change_requires_reactivation"] = "license_id_change_requires_reactivation",
        ["license_sequence_replay_or_downgrade"] = "license_sequence_replay_or_downgrade",
        ["license_revoked"] = "license_validation_failed",
        ["payload_structure_invalid"] = "license_validation_failed",
    };

    public async Task<CustomerLicenseAmendmentAckResult> ProcessAsync(
        CustomerLicenseAmendmentPacket packet,
        string envelopeJson,
        string localInstallationId,
        Guid? actorUserId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packet);

        if (!TryNormalize(packet, out var requestId))
            return NotAcknowledged("amendment_packet_invalid");

        if (string.IsNullOrWhiteSpace(envelopeJson) || envelopeJson.Length > MaximumEnvelopeJsonLength ||
            !string.Equals(
                Sha256Hex(ExtractPayloadJson(envelopeJson)),
                packet.PayloadSha256,
                StringComparison.Ordinal))
            return NotAcknowledged("amendment_payload_digest_mismatch");

        if (!await IsKnownCustomerReferenceAsync(packet.CustomerReference, cancellationToken))
            return NotAcknowledged("amendment_customer_reference_unverified");

        var import = await importService.ImportAsync(envelopeJson, localInstallationId, actorUserId, cancellationToken);
        if (import.Success)
            return await BuildAppliedAsync(packet, requestId, localInstallationId, cancellationToken);

        // Only a stable policy outcome (decided after the signature was verified) may be answered;
        // everything else (signature/kid/config/clock/database problems) yields no acknowledgement.
        var code = import.ErrorCode ?? string.Empty;
        if (!StableRejections.TryGetValue(code, out var rejection))
            return NotAcknowledged("amendment_not_processed", code);

        // The authenticated delivered payload may already be installed (lost response, a newer
        // amendment applied meanwhile, re-delivery with different outer bytes): never contradict it.
        var alreadyInstalled = await BuildAppliedAsync(packet, requestId, localInstallationId, cancellationToken);
        if (alreadyInstalled.Acknowledged || alreadyInstalled.NotAcknowledgedCode != "amendment_not_installed")
            return alreadyInstalled;

        // Not retry-stable by design: a Rejected outcome has no persisted time, so a re-signed retry
        // can differ from a lost first response (the Vendor then reports a conflict, first wins).
        return await SignAsync(
            packet, requestId, localInstallationId, ResultRejected, rejection,
            timeProvider.GetUtcNow(), code, cancellationToken);
    }

    /// <summary>
    /// Re-issues the acknowledgement of an amendment that is already installed. Used for retries
    /// after a lost response; fails closed (no acknowledgement) when nothing matching is installed.
    /// </summary>
    public async Task<CustomerLicenseAmendmentAckResult> ReacknowledgeAppliedAsync(
        CustomerLicenseAmendmentPacket packet,
        string localInstallationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(packet);
        if (!TryNormalize(packet, out var requestId))
            return NotAcknowledged("amendment_packet_invalid");
        if (!await IsKnownCustomerReferenceAsync(packet.CustomerReference, cancellationToken))
            return NotAcknowledged("amendment_customer_reference_unverified");
        return await BuildAppliedAsync(packet, requestId, localInstallationId, cancellationToken);
    }

    private async Task<CustomerLicenseAmendmentAckResult> BuildAppliedAsync(
        CustomerLicenseAmendmentPacket packet,
        string requestId,
        string localInstallationId,
        CancellationToken cancellationToken)
    {
        var installed = await database.InstalledLicenses.AsNoTracking()
            .Where(item => item.InstallationId == localInstallationId && item.PayloadDigest == packet.PayloadSha256)
            .OrderBy(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (installed is null)
            return NotAcknowledged("amendment_not_installed");

        var processedAt = new DateTimeOffset(DateTime.SpecifyKind(installed.ImportedAtUtc, DateTimeKind.Utc));
        return await SignAsync(
            packet, requestId, localInstallationId, ResultApplied, null, processedAt, null, cancellationToken);
    }

    private async Task<CustomerLicenseAmendmentAckResult> SignAsync(
        CustomerLicenseAmendmentPacket packet,
        string requestId,
        string installationId,
        string result,
        string? errorCode,
        DateTimeOffset processedAtUtc,
        string? importErrorCode,
        CancellationToken cancellationToken)
    {
        var acknowledgement = new CustomerProvisioningAcknowledgement(
            CustomerProvisioningAcknowledgementValidator.CurrentSchemaVersion,
            requestId,
            packet.Nonce,
            packet.PayloadSha256,
            packet.CustomerReference,
            installationId,
            result,
            processedAtUtc.ToUniversalTime(),
            errorCode);
        var canonicalJson = CustomerProvisioningAcknowledgementValidator.Serialize(acknowledgement);

        CustomerProvisioningAcknowledgementSigningResult signing;
        try
        {
            signing = await signer.SignAsync(Encoding.UTF8.GetBytes(canonicalJson), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Only the type is logged: provider messages may contain key or endpoint details.
            logger.LogError("The amendment acknowledgement signer failed with {ExceptionType}.", exception.GetType().Name);
            return NotAcknowledged("amendment_ack_signer_unavailable", importErrorCode);
        }

        if (signing is null || !signing.Success ||
            string.IsNullOrWhiteSpace(signing.KeyId) || signing.KeyId.Length > 128 ||
            string.IsNullOrWhiteSpace(signing.SignatureBase64))
            return NotAcknowledged("amendment_ack_signer_unavailable", importErrorCode);

        var envelope = new CustomerProvisioningAcknowledgementEnvelope(
            CustomerProvisioningAcknowledgementValidator.CurrentSchemaVersion,
            signing.KeyId,
            LicenseAlgorithms.EcdsaP256Sha256,
            canonicalJson,
            signing.SignatureBase64);

        // Verify offline against the independently configured trusted keys before returning it.
        if (!trustStore.TryGetPublicKey(signing.KeyId, out var trustedKey))
            return NotAcknowledged("amendment_ack_signer_key_untrusted", importErrorCode);

        if (!CustomerProvisioningAcknowledgementValidator.TryValidateAndVerify(
                envelope, trustedKey, requestId, packet.Nonce, packet.PayloadSha256,
                packet.CustomerReference, installationId, timeProvider.GetUtcNow(), out _, out _))
            return NotAcknowledged("amendment_ack_signature_invalid", importErrorCode);

        return new CustomerLicenseAmendmentAckResult(true, null, importErrorCode, envelope);
    }

    private async Task<bool> IsKnownCustomerReferenceAsync(string customerReference, CancellationToken cancellationToken) =>
        await database.Tenants.AsNoTracking()
            .AnyAsync(tenant => tenant.CustomerReference == customerReference, cancellationToken);

    private static bool TryNormalize(CustomerLicenseAmendmentPacket packet, out string requestId)
    {
        requestId = string.Empty;
        if (!Guid.TryParse(packet.RequestId, out var id))
            return false;
        requestId = id.ToString("D");
        return IsLowerHex(packet.Nonce, 64) &&
               IsLowerHex(packet.PayloadSha256, 64) &&
               !string.IsNullOrWhiteSpace(packet.CustomerReference) &&
               packet.CustomerReference.Length <= 128;
    }

    private static bool IsLowerHex(string? value, int length) =>
        value is not null && value.Length == length &&
        value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static string ExtractPayloadJson(string envelopeJson)
    {
        try
        {
            var envelope = System.Text.Json.JsonSerializer.Deserialize<LicenseEnvelope>(
                envelopeJson, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            return envelope?.PayloadJson ?? string.Empty;
        }
        catch (System.Text.Json.JsonException)
        {
            return string.Empty;
        }
    }

    private static string Sha256Hex(string value) =>
        System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static CustomerLicenseAmendmentAckResult NotAcknowledged(string code, string? importErrorCode = null) =>
        new(false, code, importErrorCode, null);
}
