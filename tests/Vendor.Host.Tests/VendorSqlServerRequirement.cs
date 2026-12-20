namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Decides whether a missing SQL Server connection must fail a Vendor integration test instead of
/// skipping it. CI sets <see cref="FlagName"/>. The older, misspelled <see cref="LegacyFlagName"/>
/// was documented in Vendor/docs and may still be set in a private integration environment, so it
/// keeps the same meaning and a missing connection never skips silently there.
/// </summary>
internal static class VendorSqlServerRequirement
{
    internal const string FlagName = "FARANO_REQUIRE_VENDOR_SQLSERVER";

    internal const string LegacyFlagName = "FARANOU_REQUIRE_VENDOR_SQLSERVER";

    internal static bool IsRequired => IsSet(FlagName) || IsSet(LegacyFlagName);

    private static bool IsSet(string name) =>
        string.Equals(Environment.GetEnvironmentVariable(name), "1", StringComparison.Ordinal);
}
