using System;
using System.Linq;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Provisioning;

/// <summary>
/// Public keys the customer installation trusts for its own acknowledgement signatures.
/// A signature produced by the signing provider is verified against these keys before it is stored,
/// so a faulty, misconfigured or substituted provider can never persist an unverifiable acknowledgement.
/// </summary>
public interface ICustomerProvisioningAcknowledgementTrustStore
{
    bool TryGetPublicKey(string? keyId, out byte[] subjectPublicKeyInfo);
}

/// <summary>
/// Resolves acknowledgement key identifiers only against deployment configuration
/// (Provisioning:TrustedAcknowledgementKeys:&lt;keyId&gt; = Base64 SubjectPublicKeyInfo of an ECDSA P-256 key).
/// Revocation is explicit and independent from retaining the public key for historical audit.
/// </summary>
public sealed class ConfigurationCustomerProvisioningAcknowledgementTrustStore(
    IConfiguration configuration,
    Licensing.InstallationBindingStore? binding = null)
    : ICustomerProvisioningAcknowledgementTrustStore
{
    public const string SectionPath = "Provisioning:TrustedAcknowledgementKeys";
    public const string RevokedSectionPath = "Provisioning:RevokedAcknowledgementKeys";

    public bool TryGetPublicKey(string? keyId, out byte[] subjectPublicKeyInfo)
    {
        subjectPublicKeyInfo = Array.Empty<byte>();
        if (!IsValidKeyId(keyId))
            return false;

        var revocationValue = configuration[RevokedSectionPath + ":" + keyId];
        if (revocationValue is not null &&
            (!bool.TryParse(revocationValue, out var revoked) || revoked))
        {
            // A malformed revocation flag is a configuration error; never treat it as active trust.
            return false;
        }

        if (ConfigurationTrustedPublicKeys.TryRead(configuration, SectionPath, keyId, out subjectPublicKeyInfo))
            return true;

        // This installation's own acknowledgement key, created during its first activation. Configuration wins.
        if (configuration[SectionPath + ":" + keyId] is not null ||
            binding?.TryGetCurrent() is not { AcknowledgementPublicKey: { } local } current ||
            !string.Equals(current.AcknowledgementKeyId, keyId, StringComparison.Ordinal))
            return false;

        try
        {
            subjectPublicKeyInfo = System.Convert.FromBase64String(local);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static bool IsValidKeyId(string? keyId) =>
        !string.IsNullOrWhiteSpace(keyId) &&
        keyId.Length <= 128 &&
        keyId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
