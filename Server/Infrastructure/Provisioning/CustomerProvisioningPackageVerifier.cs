using System;
using System.Linq;
using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Options;

namespace Infrastructure.Provisioning;

/// <summary>
/// Verifies a Vendor package before any customer database mutation. Installation identity
/// comes from deployment configuration; neither customer nor installation is trusted from
/// the package merely because the package has a valid signature.
/// </summary>
public sealed class CustomerProvisioningPackageVerifier(
    ICustomerProvisioningTrustStore trustStore,
    IOptions<CustomerProvisioningSettings> options,
    TimeProvider timeProvider)
{
    public bool TryVerify(
        CustomerProvisioningPackage? package,
        out CustomerProvisioningPayload? payload,
        out string errorCode) =>
        TryVerify(package, options.Value, out payload, out errorCode);

    /// <summary>
    /// Trust, signature and content only, with no identity comparison: the first activation of an unconfigured
    /// server learns its identity from this and then runs the full check against it.
    /// </summary>
    public bool TryVerifySignature(
        CustomerProvisioningPackage? package,
        out CustomerProvisioningPayload? payload,
        out string errorCode)
    {
        payload = null;
        if (package is null)
        {
            errorCode = "provisioning_envelope_invalid";
            return false;
        }

        if (!trustStore.TryGetPublicKey(package.KeyId, out var trustedPublicKey))
        {
            errorCode = "provisioning_trusted_key_unknown";
            return false;
        }

        return CustomerProvisioningPackageValidator.TryValidateAndVerify(
            package,
            trustedPublicKey,
            timeProvider.GetUtcNow(),
            out payload,
            out errorCode,
            allowCompanyReference: true);
    }

    public bool TryVerify(
        CustomerProvisioningPackage? package,
        CustomerProvisioningSettings settings,
        out CustomerProvisioningPayload? payload,
        out string errorCode)
    {
        payload = null;
        errorCode = "provisioning_consumer_not_configured";

        if ((!settings.AllowAnyCustomerReference &&
             (!IsValidReference(settings.CustomerReference) || settings.CustomerBoundaryId == Guid.Empty)) ||
            !IsValidReference(settings.InstallationId))
            return false;

        if (!TryVerifySignature(package, out payload, out errorCode))
            return false;

        if (!settings.AllowAnyCustomerReference &&
            !string.Equals(payload!.CustomerReference, settings.CustomerReference, StringComparison.Ordinal))
        {
            payload = null;
            errorCode = "provisioning_customer_mismatch";
            return false;
        }

        if (!string.Equals(payload!.InstallationId, settings.InstallationId, StringComparison.Ordinal))
        {
            payload = null;
            errorCode = "provisioning_installation_mismatch";
            return false;
        }

        errorCode = string.Empty;
        return true;
    }

    private static bool IsValidReference(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        !value.Any(char.IsControl);
}
