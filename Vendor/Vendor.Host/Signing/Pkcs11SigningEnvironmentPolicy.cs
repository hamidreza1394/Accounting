using Microsoft.Extensions.Hosting;
using Net.Pkcs11Interop.HighLevelAPI;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Separation of the Development software token from Staging and Production signing. The automatic
/// Development bootstrap uses SoftHSM2 and clearly marked <c>-dev-v</c> key identifiers; neither may ever
/// sign for a real environment. This is a deterministic runtime guard, not a documentation convention.
/// </summary>
public static class Pkcs11SigningEnvironmentPolicy
{
    /// <summary>Token label used by the Development bootstrap; rejected outside Development/Testing.</summary>
    public const string DevelopmentTokenLabelPrefix = "FaranouVendorDev";

    /// <summary>Marker embedded in every Development key identifier; rejected outside Development/Testing.</summary>
    public const string DevelopmentKeyIdMarker = "-dev-v";

    private const string SoftHsmMarker = "softhsm";

    /// <summary>
    /// Throws when the configured module/token/key identifiers are not allowed for the host environment.
    /// SoftHSM is forbidden in Production; Development artefacts are forbidden in Staging and Production.
    /// </summary>
    public static void EnsureAllowed(Pkcs11SigningOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);

        if (environment.IsProduction() && IsSoftHsmModule(options.ModulePath))
        {
            throw new InvalidOperationException(
                "SoftHSM is a development-only software token and is forbidden in Production; use a real HSM or KMS.");
        }

        if (IsDevelopmentOrTesting(environment))
        {
            return;
        }

        if (options.TokenLabel?.StartsWith(DevelopmentTokenLabelPrefix, StringComparison.Ordinal) == true ||
            ContainsDevelopmentKeyId(options))
        {
            throw new InvalidOperationException(
                "The Development signing token and '-dev-v' key identifiers are not allowed outside the Development environment.");
        }
    }

    /// <summary>
    /// Runtime check on the token actually selected by the module: a SoftHSM token never signs in Production,
    /// whatever the module file is called.
    /// </summary>
    public static bool IsTokenAllowed(ITokenInfo tokenInfo, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(tokenInfo);
        ArgumentNullException.ThrowIfNull(environment);

        if (!environment.IsProduction())
        {
            return true;
        }

        return !(tokenInfo.ManufacturerId ?? string.Empty).Contains(SoftHsmMarker, StringComparison.OrdinalIgnoreCase) &&
               !(tokenInfo.Model ?? string.Empty).Contains(SoftHsmMarker, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsSoftHsmModule(string? modulePath) =>
        !string.IsNullOrWhiteSpace(modulePath) &&
        Path.GetFileName(modulePath).Contains(SoftHsmMarker, StringComparison.OrdinalIgnoreCase);

    private static bool IsDevelopmentOrTesting(IHostEnvironment environment) =>
        environment.IsDevelopment() || environment.IsEnvironment("Testing");

    private static bool ContainsDevelopmentKeyId(Pkcs11SigningOptions options) =>
        new[]
        {
            options.LicenseKey?.KeyId,
            options.ProvisioningKey?.KeyId,
            options.OfflineRevocationKey?.KeyId,
            options.OperationalCommandKey?.KeyId
        }.Any(keyId => keyId?.Contains(DevelopmentKeyIdMarker, StringComparison.Ordinal) == true);
}
