using System;
using System.Linq;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.VendorCommands;

/// <summary>
/// Public keys this customer installation trusts for Vendor operational command signatures
/// (D-131). The command's KeyId is an untrusted lookup hint and never supplies key material.
/// </summary>
public interface ICustomerVendorCommandTrustStore
{
    bool TryGetPublicKey(string? keyId, out byte[] subjectPublicKeyInfo);
}

/// <summary>
/// Resolves command key identifiers only against customer-side deployment configuration
/// (<c>Provisioning:TrustedVendorCommandKeys:&lt;keyId&gt;</c> = Base64 SubjectPublicKeyInfo of an
/// ECDSA P-256 key). The set is deliberately separate from the provisioning package keys so the
/// purpose, rotation and revocation of operational command trust stay independent. Revocation is
/// explicit: <c>Provisioning:RevokedVendorCommandKeys:&lt;keyId&gt; = true</c> stops trusting a key
/// that may stay configured only for the audit trail of the commands it already signed.
/// </summary>
public sealed class ConfigurationCustomerVendorCommandTrustStore(IConfiguration configuration)
    : ICustomerVendorCommandTrustStore
{
    public const string SectionPath = "Provisioning:TrustedVendorCommandKeys";
    public const string RevokedSectionPath = "Provisioning:RevokedVendorCommandKeys";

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

        return ConfigurationTrustedPublicKeys.TryRead(configuration, SectionPath, keyId, out subjectPublicKeyInfo);
    }

    private static bool IsValidKeyId(string? keyId) =>
        !string.IsNullOrWhiteSpace(keyId) &&
        keyId.Length <= 128 &&
        keyId.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_');
}
