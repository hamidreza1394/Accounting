using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>A host with no configured identity, exactly as a fresh server.</summary>
internal sealed class UnboundActivationFactory : ActivationFactory
{
    public UnboundActivationFactory(string? directory = null, ActivationMaterial? material = null)
    {
        DataDirectory = directory ?? Directory.CreateTempSubdirectory("faranou-binding-").FullName;
        if (material is not null)
            Material = material;
    }

    public string DataDirectory { get; }
    public string BindingFile => Path.Combine(DataDirectory, InstallationBindingStore.FileName);
    public RecordingKeyProvisioner Keys { get; private set; } = null!;

    protected override IDictionary<string, string?> Settings
    {
        get
        {
            var settings = new Dictionary<string, string?>(base.Settings);
            settings.Remove("Provisioning:InstallationId");
            settings.Remove("Provisioning:CustomerReference");
            settings.Remove("Provisioning:CustomerBoundaryId");
            // The acknowledgement key is trusted only through what activation persisted.
            settings.Remove(ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":customer-ack-test-key");
            settings[InstallationBindingStore.DirectoryKey] = DataDirectory;
            return settings;
        }
    }

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        Keys = new RecordingKeyProvisioner(Material.AcknowledgementKey);
        services.RemoveAll<IActivationKeyProvisioner>();
        services.AddSingleton<IActivationKeyProvisioner>(Keys);
    }

    internal sealed class RecordingKeyProvisioner(ECDsa key) : IActivationKeyProvisioner
    {
        public List<string> Calls { get; } = [];

        public List<bool> CreateMissing { get; } = [];
        public bool TpmUnusable { get; set; }
        public List<bool> ConsentFlags { get; } = [];

        public Task<ActivationKeyResult> EnsureAsync(
            string installationId, bool confirmSoftwareProviderRisk, bool createMissing = true,
            CancellationToken cancellationToken = default)
        {
            Calls.Add(installationId);
            CreateMissing.Add(createMissing);
            ConsentFlags.Add(confirmSoftwareProviderRisk);
            // D-168: a TPM-less machine provisions the audited software fallback WITHOUT a consent
            // flag; the flag is only a pass-through for the legacy explicit-provider path.
            return Task.FromResult(new ActivationKeyResult(true, null, "customer-ack-test-key",
                Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())));
        }
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationIdentityAdoptionTests
{
    private const string UserName = "local.admin";
    private static readonly string Password = "Aa1!" + Guid.NewGuid().ToString("N");

    private static async Task<UnboundActivationFactory> PristineAsync()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        var factory = new UnboundActivationFactory();
        await factory.InitializeAsync();
        await factory.ResetAsync();
        return factory;
    }

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(
        ActivationFactory factory, HttpClient client, string url, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        var (name, value) = await factory.GetAntiforgeryAsync(client);
        request.Headers.Add(name, value);
        var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<(HttpStatusCode Status, string Body)> ActivateAsync(
        ActivationFactory factory, HttpClient client, string bundle) =>
        PostAsync(factory, client, "/api/v1/licensing/activation", new
        {
            bundleJson = bundle,
            confirmSoftwareProviderRisk = false,
            administrator = new { userName = UserName, email = "local.admin@example.test", password = Password }
        });

    private static string Bundle(ActivationFactory factory, string installationId = ActivationHttp.InstallationId) =>
        factory.Material.Bundle(
            envelope: factory.Material.SignLicense(installationId: installationId).Envelope,
            package: factory.Material.SignLocalAdministratorPackage(installationId: installationId));

    private static CustomerProvisioningSettings Settings(ActivationFactory factory) =>
        factory.Services.GetRequiredService<IOptions<CustomerProvisioningSettings>>().Value;

    [Fact]
    public async Task FreshServer_AdoptsTheSignedIdentity_WithoutRestart_AndKeepsItAfterOne()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        var bundle = Bundle(factory);

        var inspected = await PostAsync(factory, client, "/api/v1/licensing/activation/inspect", new { bundleJson = bundle });
        Assert.Equal(HttpStatusCode.OK, inspected.Status);
        Assert.Contains("requiresAdministrator", inspected.Body);
        Assert.False(File.Exists(factory.BindingFile));
        Assert.Empty(factory.Keys.Calls);
        Assert.Empty(Settings(factory).InstallationId);

        var activated = await ActivateAsync(factory, client, bundle);

        Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
        Assert.Equal([ActivationHttp.InstallationId], factory.Keys.Calls);
        var binding = JsonSerializer.Deserialize<InstallationBinding>(
            await File.ReadAllTextAsync(factory.BindingFile, TestContext.Current.CancellationToken), ActivationHttp.Web)!;
        Assert.Equal(ActivationHttp.InstallationId, binding.InstallationId);
        Assert.Equal(ActivationHttp.CustomerReference, binding.CustomerReference);
        Assert.NotEqual(Guid.Empty, binding.CustomerBoundaryId);
        Assert.Equal(ActivationHttp.InstallationId, Settings(factory).InstallationId);
        Assert.Equal((1, 1, 1, 1, 1), await factory.CountsAsync());

        using var restarted = new UnboundActivationFactory(factory.DataDirectory);
        await restarted.InitializeAsync();
        var settings = Settings(restarted);
        Assert.Equal(ActivationHttp.InstallationId, settings.InstallationId);
        Assert.Equal(binding.CustomerBoundaryId, settings.CustomerBoundaryId);
        Assert.True(restarted.Services.GetRequiredService<ICustomerProvisioningAcknowledgementTrustStore>()
            .TryGetPublicKey("customer-ack-test-key", out _));
    }

    [Fact]
    public async Task FilesThatFailAnySignature_AdoptNothing()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        using var forger = new ActivationMaterial();

        var forgedPackage = await ActivateAsync(factory, client,
            factory.Material.Bundle(package: forger.SignLocalAdministratorPackage()));
        var forgedLicense = await ActivateAsync(factory, client, factory.Material.Bundle(
            envelope: forger.SignLicense().Envelope,
            package: factory.Material.SignLocalAdministratorPackage()));
        var otherInstallation = await ActivateAsync(factory, client, factory.Material.Bundle(
            package: factory.Material.SignLocalAdministratorPackage(installationId: "installation-other-0002")));

        Assert.Contains("provisioning_signature_invalid", forgedPackage.Body);
        Assert.Contains("signature_invalid", forgedLicense.Body);
        Assert.Contains("evaluation_invalid", otherInstallation.Body);
        Assert.False(File.Exists(factory.BindingFile));
        Assert.Empty(factory.Keys.Calls);
        Assert.Empty(Settings(factory).InstallationId);
        Assert.Equal((0, 0, 0, 0, 0), await factory.CountsAsync());
    }

    [Fact]
    public async Task UntilALicenseRowExists_AnotherGenuineFileMayReplaceTheAdoptedIdentity()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        factory.AcknowledgementSignerUnavailable = true;

        var failed = await ActivateAsync(factory, client, Bundle(factory, "installation-first-0001"));
        Assert.Contains("provisioning_acknowledgement_signer_unavailable", failed.Body);
        Assert.Equal("installation-first-0001", Settings(factory).InstallationId);

        factory.AcknowledgementSignerUnavailable = false;
        var activated = await ActivateAsync(factory, client, Bundle(factory));

        Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
        Assert.Equal(ActivationHttp.InstallationId, Settings(factory).InstallationId);
        // Once licensed the identity is final.
        var other = await ActivateAsync(factory, client, Bundle(factory, "installation-first-0001"));
        Assert.Equal(HttpStatusCode.Conflict, other.Status);
        Assert.Equal(ActivationHttp.InstallationId, Settings(factory).InstallationId);
    }

    [Fact]
    public async Task OnceARevocationStateExists_OnlyTheSameInstallationMayRetry()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        factory.AcknowledgementSignerUnavailable = true;
        await ActivateAsync(factory, client, Bundle(factory));
        using (var scope = factory.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
            database.CustomerOfflineRevocationStates.Add(new Domain.CustomerOfflineRevocationState());
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        factory.AcknowledgementSignerUnavailable = false;
        var before = await File.ReadAllTextAsync(factory.BindingFile, TestContext.Current.CancellationToken);

        var other = await ActivateAsync(factory, client, Bundle(factory, "installation-other-0002"));

        Assert.Contains("provisioning_installation_mismatch", other.Body);
        Assert.Equal(before, await File.ReadAllTextAsync(factory.BindingFile, TestContext.Current.CancellationToken));
        Assert.Equal(ActivationHttp.InstallationId, Settings(factory).InstallationId);
        var retried = await ActivateAsync(factory, client, Bundle(factory));
        Assert.True(retried.Status == HttpStatusCode.OK, retried.Body);
    }

    [Fact]
    public async Task ARevocationStateWithoutAnyBinding_PinsTheIdentity_UntilTheBindingIsRestored()
    {
        // The data directory of an installation that accepted a revocation state is lost: no file proves which
        // installation the state (and its rollback anchor) belongs to, so no file may adopt the identity.
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        using (var scope = factory.Services.CreateScope())
        {
            var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
            database.CustomerOfflineRevocationStates.Add(new Domain.CustomerOfflineRevocationState());
            await database.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var genuine = await ActivateAsync(factory, client, Bundle(factory));
        var other = await ActivateAsync(factory, client, Bundle(factory, "installation-other-0002"));

        Assert.Equal(HttpStatusCode.Conflict, genuine.Status);
        Assert.Contains("installation_binding_missing", genuine.Body);
        Assert.Contains("installation_binding_missing", other.Body);
        Assert.False(File.Exists(factory.BindingFile));
        Assert.Empty(factory.Keys.Calls);
        Assert.Empty(Settings(factory).InstallationId);
        Assert.Equal((0, 0, 0, 0, 0), await factory.CountsAsync());

        // The binding restored from the data-directory backup names the installation the state belongs to.
        new InstallationBindingStore(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                    { [InstallationBindingStore.DirectoryKey] = factory.DataDirectory })
                .Build())
            .Save(new InstallationBinding(1, ActivationHttp.InstallationId, ActivationHttp.CustomerReference, Guid.NewGuid()));
        using var restored = new UnboundActivationFactory(factory.DataDirectory, factory.Material);
        await restored.InitializeAsync();

        var activated = await ActivateAsync(restored, restored.CreateLocalBrowser(), Bundle(restored));

        Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
    }

    [Fact]
    public async Task ASnapshotThatRevokesItsOwnLicense_IsRefusedBeforeAnyWrite()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();

        var refused = await ActivateAsync(factory, client, factory.Material.Bundle(
            package: factory.Material.SignLocalAdministratorPackage(),
            snapshot: ActivationMaterial.Snapshot(revoked: ActivationHttp.LicenseId)));

        Assert.Contains("license_revoked", refused.Body);
        Assert.False(File.Exists(factory.BindingFile));
        Assert.Empty(factory.Keys.Calls);
        Assert.Equal((0, 0, 0, 0, 0), await factory.CountsAsync());
    }

    [Fact]
    public async Task LostDataDirectory_RecoversTheInstallationIdFromTheInstalledLicense()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        var activated = await ActivateAsync(factory, client, Bundle(factory));
        Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);

        using var recovered = new UnboundActivationFactory(material: factory.Material);
        await recovered.InitializeAsync();

        var settings = Settings(recovered);
        Assert.Equal(ActivationHttp.InstallationId, settings.InstallationId);
        Assert.Empty(settings.CustomerReference);
        Assert.Equal(Guid.Empty, settings.CustomerBoundaryId);
        Assert.Equal([false], recovered.Keys.CreateMissing);
        Assert.True(File.Exists(recovered.BindingFile));
    }

    [Fact]
    public async Task WithoutAUsableTpm_TheAuditedSoftwareFallbackActivatesWithoutAConsentFlag()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        factory.Keys.TpmUnusable = true;

        // D-168: the automatic selection decision is the audited consent record — a TPM-less
        // machine activates with one file and no confirmation round-trip.
        var activated = await ActivateAsync(factory, client, Bundle(factory));

        Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
        Assert.All(factory.Keys.ConsentFlags, flag => Assert.False(flag));
        Assert.True(File.Exists(factory.BindingFile));
        Assert.Equal((1, 1, 1, 1, 1), await factory.CountsAsync());

        // The REAL decision core behind that fallback (not the RecordingKeyProvisioner stand-in):
        // with automatic selection and a usable-TPM-absent report, the ladder's software fallback
        // resolves without a consent flag, while the same configured provider without automatic
        // selection still fails closed. This keeps the HTTP-level success above tied to the actual
        // D-168 provider contract instead of only to the stand-in's unconditional success.
        var selection = new Infrastructure.Licensing.KeyProtection.KeyProtectionSelection(
            true, Infrastructure.Licensing.KeyProtection.KeyProtectionMethod.DpapiCng,
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            Infrastructure.Licensing.KeyProtection.KeyProtectionReasonCodes.TpmAbsent,
            new Infrastructure.Licensing.KeyProtection.Tpm2ProbeReport(
                Infrastructure.Licensing.KeyProtection.TpmAvailabilityState.Absent, null, null, false, null, null),
            new Infrastructure.Licensing.KeyProtection.DpapiProbeReport(true, null, null),
            new Infrastructure.Licensing.KeyProtection.CngSoftwareKspProbeReport(true, null, null),
            new Infrastructure.Licensing.KeyProtection.ServiceAccountProtectionReport(true, true, null, null),
            DateTimeOffset.UtcNow);
        Assert.Equal(
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            WindowsCngActivationKeyProvisioner.ResolveProvider(
                autoSelect: true,
                configuredProvider: WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                selection: selection,
                consented: false));
        Assert.Throws<SoftwareKeyConsentRequiredException>(() =>
            WindowsCngActivationKeyProvisioner.ResolveProvider(
                autoSelect: false,
                configuredProvider: WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
                selection: null,
                consented: false));
    }

    [Fact]
    public void ConfiguredValuesAlwaysWinOverTheBindingFile()
    {
        var binding = new InstallationBinding(1, "installation-bound-0001", "bound-customer", Guid.NewGuid());
        var configured = new CustomerProvisioningSettings { InstallationId = "installation-configured-1" };
        var partly = new CustomerProvisioningSettings { CustomerReference = "configured-customer" };

        InstallationBindingOptionsSetup.Apply(configured, binding);
        InstallationBindingOptionsSetup.Apply(partly, binding);

        Assert.Equal("installation-configured-1", configured.InstallationId);
        Assert.Empty(configured.CustomerReference);
        Assert.Equal("installation-bound-0001", partly.InstallationId);
        Assert.Equal("configured-customer", partly.CustomerReference);
        Assert.False(partly.CustomerReferenceFromBinding);
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationIdentityCasePinTests
{
    [Fact]
    public async Task AnEnrolledIdDifferingOnlyInLetterCase_IsAnotherInstallation_OnSqlServer()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        using var factory = new UnboundActivationFactory();
        await factory.InitializeAsync();
        await factory.ResetAsync();
        await factory.WithDatabaseAsync(async db =>
        {
            db.InstallationIdentities.Add(new Domain.InstallationIdentity
            {
                InstallationId = ActivationHttp.InstallationId.ToUpperInvariant(),
                KeyId = "license-install-1",
                KeyVersion = 1,
                ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                AssuranceLevel = Domain.InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String([1, 2, 3]),
                State = Domain.InstallationIdentity.StateCurrent
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var response = await factory.PostActivationAsync(factory.CreateLocalBrowser(), factory.Material.Bundle());

        Assert.Equal("provisioning_installation_mismatch", await ActivationFactory.ErrorCodeAsync(response));
        Assert.Equal((0, 1, 0, 0, 0), await factory.CountsAsync());
        Assert.False(File.Exists(factory.BindingFile));
        Assert.Empty(factory.Keys.Calls);
    }
}
