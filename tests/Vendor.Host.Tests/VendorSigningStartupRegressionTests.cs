using System.Net;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Host.Signing.Development;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Regression: Vendor must start and serve the operator panel without any signing hardware, without
/// SoftHSM2, without a PKCS#11 module and without any Windows Installer (msiexec) step. Signing
/// problems stay controlled: the host never crashes and never blocks login; only signing operations
/// fail closed with an actionable Persian message.
/// </summary>
public sealed class VendorSigningStartupRegressionTests
{
    /// <summary>
    /// A syntactically valid but unreachable connection string: the schema guard answers
    /// Unavailable and lets anonymous health/shell endpoints through, which is all these startup
    /// regressions need. No database is used; signing behaviour is independent of persistence.
    /// </summary>
    private const string UnreachableVendorDb =
        "Server=127.0.0.1,1;Database=FaranouVendorSigningRegression;User Id=regression;Password=not-a-real-password;Connect Timeout=1;Encrypt=False";

    /// <summary>
    /// Scenario flags are supplied as early host settings: Program.cs reads the signing
    /// enablement configuration while it runs, before <c>Build()</c>, so a late
    /// <c>ConfigureAppConfiguration</c> source would be applied afterwards and the scenario would
    /// silently exercise the no-provider fallback instead of the enabled path. Every enabled
    /// scenario below therefore also asserts that the intended signing module is registered.
    /// </summary>
    private static WebApplicationFactory<Program> FactoryWith(params (string Key, string? Value)[] settings) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
        {
            // Deterministic environment: no test may change behaviour with the developer's ambient
            // environment or environment variables (the Production audit-checkpoint guard, the
            // PKCS#11 environment policy and CNG store policy are all environment-sensitive).
            webHost.UseEnvironment(Environments.Development);
            foreach (var (key, value) in settings)
            {
                // Visible to Program.cs while it builds (same pattern as VendorLoggingPrivacyHostWiringTests).
                webHost.UseSetting(key, value);
            }

            // Keep the same connection string in the late in-memory source as well: services that
            // read configuration after Build resolve identical values from either source.
            webHost.ConfigureAppConfiguration((_, configuration) =>
                configuration.AddInMemoryCollection(
                    new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = UnreachableVendorDb
                    }));
        });

    private static string MissingModulePath => Path.Combine(
        Path.GetTempPath(),
        "faranou-no-such-module",
        OperatingSystem.IsWindows() ? "softhsm2-x64.dll" : "libsofthsm2.so");

    [Fact]
    public async Task HostStartsWithNoSigningConfigurationAtAll()
    {
        await using var factory = FactoryWith();
        using var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        using var live = await client.GetAsync("/health/live", ct);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        // The operator reaches the login screen without any signing provider.
        using var shell = await client.GetAsync("/", ct);
        Assert.Equal(HttpStatusCode.OK, shell.StatusCode);
        Assert.Contains("<html", await shell.Content.ReadAsStringAsync(ct), StringComparison.OrdinalIgnoreCase);

        // And no signing module was wired at all: the fallback providers are the ones registered.
        using var fallbackScope = factory.Services.CreateScope();
        Assert.IsType<UnavailableLicenseSigningProvider>(fallbackScope.ServiceProvider.GetRequiredService<ILicenseSigningProvider>());
        Assert.IsType<UnavailableProvisioningSigningProvider>(fallbackScope.ServiceProvider.GetRequiredService<IProvisioningSigningProvider>());
        Assert.Throws<InvalidOperationException>(() => factory.Services.GetRequiredService<IPkcs11SigningModule>());
        Assert.Throws<InvalidOperationException>(() => factory.Services.GetRequiredService<IWindowsCngSigningModule>());
    }

    [Fact]
    public async Task SigningHealthEndpointFailsClosedWithoutAnyProvider()
    {
        await using var factory = FactoryWith();
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/signing", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("vendor-signing-provider", body, StringComparison.Ordinal);
        Assert.DoesNotContain("module path must be an absolute path", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task HostStartsWithDevelopmentSigningEnabledButNoSoftHsmInstalled()
    {
        // The launch-profile scenario on a machine without SoftHSM2: the bootstrap reports
        // module_not_found in a controlled way (no download, no msiexec, no UAC prompt, no crash).
        var stateDirectory = Path.Combine(Path.GetTempPath(), "faranou-regression-" + Guid.NewGuid().ToString("N")[..12]);
        await using var factory = FactoryWith(
            ("DevelopmentSigning:Enabled", "true"),
            ("DevelopmentSigning:StateDirectory", stateDirectory),
            ("DevelopmentSigning:ModulePath", MissingModulePath));
        using var client = factory.CreateClient();

        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        using var shell = await client.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, shell.StatusCode);

        // The scenario really enabled the Development bootstrap: the PKCS#11 signing module is
        // registered behind the fail-closed options (not the no-provider fallback).
        factory.Services.GetRequiredService<IPkcs11SigningModule>();
        using var developmentScope = factory.Services.CreateScope();
        Assert.IsType<Pkcs11LicenseSigningProvider>(developmentScope.ServiceProvider.GetRequiredService<ILicenseSigningProvider>());

        // The bootstrap really ran and failed at the module probe: "module_not_found" is returned
        // before the installer step, so this proves the installer/msiexec was never invoked and no
        // install phase was ever entered.
        var status = factory.Services.GetRequiredService<DevelopmentSigningStatus>();
        var snapshot = status.Snapshot();
        Assert.Equal("module_not_found", snapshot.LastErrorCode);
        Assert.Equal("Failed", snapshot.Phase);
        Assert.NotEqual("Installing", snapshot.Phase);
        Assert.False(snapshot.ToolInstalled);
        Assert.DoesNotContain("install_", snapshot.LastErrorCode, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HostStartsWithEnabledButIncompletePkcs11Configuration()
    {
        // Before the fix this crashed the host inside Pkcs11SigningAssuranceStartupService with
        // "PKCS#11 module path must be an absolute path."; now it stays a controlled 503.
        await using var factory = FactoryWith(("Signing:Pkcs11:Enabled", "true"));
        using var client = factory.CreateClient();

        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        // The enabled scenario must wire the real PKCS#11 signing module (not the fallback).
        factory.Services.GetRequiredService<IPkcs11SigningModule>();
        using var pkcs11Scope = factory.Services.CreateScope();
        Assert.IsType<Pkcs11LicenseSigningProvider>(pkcs11Scope.ServiceProvider.GetRequiredService<ILicenseSigningProvider>());

        using var signing = await client.GetAsync("/health/signing", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, signing.StatusCode);
    }

    [Fact]
    public async Task HostStartsWithInvalidPkcs11ConfigurationWhilePkcs11PathDisabled()
    {
        // Invalid PKCS#11 settings must have no effect while the provider is not enabled: the
        // disabled path is never validated and never instantiated.
        await using var factory = FactoryWith(
            ("Signing:Pkcs11:Enabled", "false"),
            ("Signing:Pkcs11:ModulePath", "relative-garbage.dll"),
            ("DevelopmentSigning:ModulePath", "also-not-absolute"));
        using var client = factory.CreateClient();

        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        using var shell = await client.GetAsync("/", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, shell.StatusCode);

        // The disabled path never instantiated a PKCS#11 module and never registered providers.
        Assert.Throws<InvalidOperationException>(() => factory.Services.GetRequiredService<IPkcs11SigningModule>());
        using var disabledScope = factory.Services.CreateScope();
        Assert.IsType<UnavailableLicenseSigningProvider>(disabledScope.ServiceProvider.GetRequiredService<ILicenseSigningProvider>());
    }

    [Fact]
    public async Task HostStartsWithCertificateStoreSignerEnabledAndNoCertificatesProvisioned()
    {
        // CNG enabled but the key ceremony has not happened yet: controlled unavailability, not a
        // crash (on Linux this also covers the non-Windows refusal of the D-107 signer).
        await using var factory = FactoryWith(
            ("Signing:CertificateStore:Enabled", "true"),
            ("Signing:CertificateStore:AssuranceLevel", "SoftwareProtected"),
            ("Signing:CertificateStore:StoreLocation", "CurrentUser"),
            ("Signing:CertificateStore:StoreName", "My"),
            ("Signing:CertificateStore:LicenseKey:KeyId", "vendor-license-v1"),
            ("Signing:CertificateStore:LicenseKey:Thumbprint", new string('A', 40)),
            ("Signing:CertificateStore:ProvisioningKey:KeyId", "vendor-provisioning-v1"),
            ("Signing:CertificateStore:ProvisioningKey:Thumbprint", new string('B', 40)));
        using var client = factory.CreateClient();

        using var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);

        // The enabled scenario must wire the real CNG certificate-store module and the CNG
        // license signer (not the no-provider fallback that would also answer 503).
        factory.Services.GetRequiredService<IWindowsCngSigningModule>();
        using var cngScope = factory.Services.CreateScope();
        Assert.IsType<WindowsCngLicenseSigningProvider>(cngScope.ServiceProvider.GetRequiredService<ILicenseSigningProvider>());

        using var signing = await client.GetAsync("/health/signing", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, signing.StatusCode);
    }

    [Fact]
    public async Task FailClosedEmptyPkcs11OptionsReportUnavailableWithoutThrowing()
    {
        // The fail-closed options registered after a failed Development bootstrap (empty module
        // path) must behave as "unavailable" and never surface
        // "PKCS#11 module path must be an absolute path." as an exception.
        var module = new Pkcs11SigningModule(
            Options.Create(new Pkcs11SigningOptions()),
            new TestHostEnvironment(Environments.Development),
            NullLogger<Pkcs11SigningModule>.Instance);

        var available = await module.IsAvailableAsync(TestContext.Current.CancellationToken);
        var signature = await module.SignAsync(
            new Pkcs11SigningKeyOptions { KeyId = "license-dev-v1" },
            new byte[] { 1 },
            TestContext.Current.CancellationToken);

        Assert.False(available);
        Assert.False(signature.Succeeded);
    }

    [Fact]
    public async Task BootstrapNeverAttemptsAnInstallWhenAutoInstallIsDisabled()
    {
        var installer = new RecordingInstaller();
        var stateDirectory = Path.Combine(Path.GetTempPath(), "faranou-regression-" + Guid.NewGuid().ToString("N")[..12]);
        var options = new DevelopmentSigningOptions
        {
            Enabled = true,
            AutoInstall = false, // the new default: Vendor startup never downloads or installs anything
            StateDirectory = stateDirectory,
            ModulePath = MissingModulePath
        };
        var bootstrap = new DevelopmentSigningBootstrap(
            options,
            DevelopmentSigningPaths.Resolve(options),
            DevelopmentSigningSecretStores.Create(DevelopmentSigningPaths.Resolve(options)),
            installer,
            new DevelopmentSigningStatus(TimeProvider.System),
            NullLogger.Instance);

        var result = await bootstrap.EnsureAsync(allowInstall: true, TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("module_not_found", result.Failure?.Code);
        Assert.False(installer.InstallRequested, "Vendor startup must never run a SoftHSM2 installer.");
    }

    [Fact]
    public void IncompletePkcs11OptionsAreNotConfiguredAndCompleteOnesAre()
    {
        var empty = new Pkcs11SigningOptions();
        Assert.False(empty.IsConfigured());

        var complete = new Pkcs11SigningOptions
        {
            ModulePath = Path.Combine(Path.GetTempPath(), "module.dll"),
            TokenLabel = "FaranouVendorDev",
            UserPin = "test-pin",
            AssuranceLevel = "Software",
            LicenseKey = new Pkcs11SigningKeyOptions { KeyId = "license-test-v1" },
            ProvisioningKey = new Pkcs11SigningKeyOptions { KeyId = "provisioning-test-v1" },
            OfflineRevocationKey = new Pkcs11SigningKeyOptions { KeyId = "offline-revocation-test-v1" }
        };
        Assert.True(complete.IsConfigured());

        complete.UserPin = string.Empty;
        Assert.False(complete.IsConfigured());
    }

    private sealed class RecordingInstaller : ISoftHsmInstaller
    {
        public bool InstallRequested { get; private set; }

        public Task<SoftHsmInstallResult> InstallAsync(CancellationToken cancellationToken)
        {
            InstallRequested = true;
            return Task.FromResult(SoftHsmInstallResult.Failure("install_attempted", "نصب در این سناریو نباید اجرا می‌شد."));
        }
    }

    private sealed class TestHostEnvironment(string environmentName) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "Faranou.Vendor.Tests";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
