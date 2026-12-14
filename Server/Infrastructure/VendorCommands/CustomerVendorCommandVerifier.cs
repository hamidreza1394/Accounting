using System;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Options;

namespace Infrastructure.VendorCommands;

public sealed record CustomerVendorCommandVerificationResult(
    bool Success,
    VendorOperationalCommandPayload? Payload,
    string? ErrorCode,
    string? KeyId);

/// <summary>
/// Authenticates a Vendor operational command before anything else looks at it: the exact bounded
/// payload bytes are verified against an independently configured trusted Vendor key, and only
/// then is the payload parsed and validated by the versioned contract. Installation identity
/// comes from deployment configuration; nothing in the envelope or payload is a source of authority.
/// </summary>
public sealed class CustomerVendorCommandVerifier
{
    // The same strict options the contract validator uses. They are applied here only to
    // already authenticated bytes, to classify why the validator refused a signed payload.
    private static readonly JsonSerializerOptions StrictJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly ICustomerVendorCommandTrustStore _trustStore;
    private readonly CustomerProvisioningSettings _settings;
    private readonly TimeProvider _timeProvider;

    public CustomerVendorCommandVerifier(
        ICustomerVendorCommandTrustStore trustStore,
        IOptions<CustomerProvisioningSettings> settings,
        TimeProvider timeProvider)
    {
        _trustStore = trustStore ?? throw new ArgumentNullException(nameof(trustStore));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// Verifies the envelope and every binding of the command to this installation. Every failure
    /// is fail-closed and carries a stable, non-sensitive code.
    /// </summary>
    public CustomerVendorCommandVerificationResult Verify(VendorOperationalCommandEnvelope? envelope)
    {
        if (!IsValidReference(_settings.InstallationId))
            return Rejected(VendorCommandCodes.ConsumerNotConfigured, envelope?.KeyId);

        if (envelope is null)
            return Rejected(VendorCommandCodes.EnvelopeInvalid, null);

        // An unknown, malformed or revoked key identifier is a trust failure: the payload is
        // never looked at, and the failure never proves the envelope came from the Vendor.
        if (!_trustStore.TryGetPublicKey(envelope.KeyId, out var trustedPublicKey))
            return Rejected(VendorCommandCodes.TrustedKeyInvalid, envelope.KeyId);

        var now = _timeProvider.GetUtcNow();
        if (!VendorOperationalCommandValidator.TryValidateAndVerify(
                envelope,
                trustedPublicKey,
                now,
                out var payload,
                out var errorCode) || payload is null)
        {
            // The validator verifies the signature over the exact bytes before it parses anything,
            // so a payload-stage failure proves the envelope is authentic. Only then may the
            // consumer classify the reason (expiry in particular) from the authenticated bytes.
            // The refusal itself was already decided by the contract validator.
            if (errorCode == VendorCommandCodes.PayloadInvalid &&
                TryReadAuthenticatedPayload(envelope.PayloadJson, out var authenticatedPayload) &&
                authenticatedPayload.ExpiresAtUtc <= now)
            {
                // The payload travels with the expired outcome so the consumer can answer an
                // already accepted, byte-identical delivery from its stored row instead of
                // reporting a spurious expiry to the operator.
                return new CustomerVendorCommandVerificationResult(
                    false, authenticatedPayload, VendorCommandCodes.Expired, envelope.KeyId);
            }

            return Rejected(errorCode, envelope.KeyId);
        }

        // Binding to this installation and to the configured customer boundary. A valid Vendor
        // signature for another installation or customer is an authentic message that is not
        // addressed here, and applying it would be a cross-boundary action.
        if (!string.Equals(payload.InstallationId, _settings.InstallationId, StringComparison.Ordinal))
            return Rejected(VendorCommandCodes.BindingMismatch, envelope.KeyId);

        if (!_settings.AllowAnyCustomerReference &&
            !string.Equals(payload.CustomerReference, _settings.CustomerReference, StringComparison.Ordinal))
            return Rejected(VendorCommandCodes.BindingMismatch, envelope.KeyId);

        return new CustomerVendorCommandVerificationResult(true, payload, null, envelope.KeyId);
    }

    private static bool TryReadAuthenticatedPayload(
        string payloadJson,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out VendorOperationalCommandPayload? payload)
    {
        try
        {
            // Authenticated bytes only: the signature was verified over exactly these bytes before
            // the validator ever parsed them.
            payload = JsonSerializer.Deserialize<VendorOperationalCommandPayload>(payloadJson, StrictJsonOptions);
        }
        catch (JsonException)
        {
            payload = null;
        }

        return payload is not null;
    }

    private static CustomerVendorCommandVerificationResult Rejected(string errorCode, string? keyId) =>
        new(false, null, errorCode, keyId);

    private static bool IsValidReference(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        string.Equals(value, value.Trim(), StringComparison.Ordinal) &&
        value.Length <= 128 &&
        !value.Any(char.IsControl);
}
