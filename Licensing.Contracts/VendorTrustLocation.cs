namespace Faranou.Licensing.Contracts;

/// <summary>
/// Where the Vendor panel leaves its public keys for software on the same machine: the customer application
/// reads it in Development only, and the publish scripts package it.
/// </summary>
public static class VendorTrustLocation
{
    public static string DevelopmentPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify),
        "Faranou", "vendor-trust.json");
}
