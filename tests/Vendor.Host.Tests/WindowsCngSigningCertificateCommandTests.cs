using System.Text.Json;
using Faranou.Vendor.Host.Signing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class WindowsCngSigningCertificateCommandTests
{
    private static readonly IConfigurationRoot EmptyConfiguration =
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();

    [Fact]
    public async Task UnknownOrMissingActionPrintsUsageAndExits2()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await WindowsCngSigningCertificateCommand.RunAsync(
            new[] { WindowsCngSigningCertificateCommand.CommandName, "sign-private" },
            EmptyConfiguration,
            output,
            error);

        Assert.Equal(2, exitCode);
        Assert.Empty(output.ToString());
        Assert.Contains("Usage", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("private", error.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task InvalidConfigurationExits2WithoutStoreAccess()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await WindowsCngSigningCertificateCommand.RunAsync(
            new[] { WindowsCngSigningCertificateCommand.CommandName, WindowsCngSigningCertificateCommand.ExportPublicAction },
            EmptyConfiguration,
            output,
            error);

        Assert.Equal(2, exitCode);
        Assert.Empty(output.ToString());
        Assert.Contains("configuration is invalid", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonWindowsHostWithValidConfigurationExits2()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "This guard behaviour applies to non-Windows hosts only.");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["Signing:CertificateStore:AssuranceLevel"] = "SoftwareProtected",
                ["Signing:CertificateStore:StoreLocation"] = "LocalMachine",
                ["Signing:CertificateStore:StoreName"] = "My",
                ["Signing:CertificateStore:LicenseKey:KeyId"] = "vendor-license-v1",
                ["Signing:CertificateStore:LicenseKey:Thumbprint"] = new string('A', 40),
                ["Signing:CertificateStore:ProvisioningKey:KeyId"] = "vendor-provisioning-v1",
                ["Signing:CertificateStore:ProvisioningKey:Thumbprint"] = new string('B', 40)
            }).Build();
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await WindowsCngSigningCertificateCommand.RunAsync(
            new[] { WindowsCngSigningCertificateCommand.CommandName, WindowsCngSigningCertificateCommand.ExportPublicAction },
            configuration,
            output,
            error);

        Assert.Equal(2, exitCode);
        Assert.Empty(output.ToString());
        Assert.Contains("Windows host", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void IsRequestedOnlyMatchesTheExactCommandName()
    {
        Assert.True(WindowsCngSigningCertificateCommand.IsRequested(new[] { "--signing-certificate", "export-public" }));
        Assert.False(WindowsCngSigningCertificateCommand.IsRequested(Array.Empty<string>()));
        Assert.False(WindowsCngSigningCertificateCommand.IsRequested(new[] { "bootstrap-admin" }));
    }

    [Fact]
    public async Task CreateSelfSignedAcceptsTheOfflineRevocationKeyIdArgument()
    {
        // Argument parsing happens before the platform guard, so the new optional
        // --offline-revocation-key-id must be accepted (not reported as unknown) on every host; on
        // non-Windows the run then stops at the OS guard, on Windows the real creation test takes over.
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await WindowsCngSigningCertificateCommand.RunAsync(
        [
            WindowsCngSigningCertificateCommand.CommandName,
            WindowsCngSigningCertificateCreation.CreateSelfSignedAction,
            "--license-key-id", "vendor-license-selftest-v1",
            "--provisioning-key-id", "vendor-provisioning-selftest-v1",
            "--offline-revocation-key-id", "vendor-revocation-selftest-v1",
        ],
            EmptyConfiguration,
            output,
            error);

        _ = exitCode;

        // Parse must succeed: no "unknown argument" refusal. The exit code itself is platform
        // dependent (non-Windows stops at the OS guard with exit 2, Windows proceeds to the real
        // creation guarded by its own tests), so only the argument acceptance is asserted here.
        Assert.DoesNotContain("Unknown or incomplete argument", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CreateSelfSignedStillRefusesUnknownArguments()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        var exitCode = await WindowsCngSigningCertificateCommand.RunAsync(
        [
            WindowsCngSigningCertificateCommand.CommandName,
            WindowsCngSigningCertificateCreation.CreateSelfSignedAction,
            "--license-key-id", "vendor-license-selftest-v1",
            "--provisioning-key-id", "vendor-provisioning-selftest-v1",
            "--revocation-key-id", "vendor-revocation-selftest-v1",
        ],
            EmptyConfiguration,
            output,
            error);

        Assert.Equal(2, exitCode);
        Assert.Contains("Unknown or incomplete argument '--revocation-key-id'", error.ToString(), StringComparison.Ordinal);
    }
}
