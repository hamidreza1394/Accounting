using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

public sealed class InstallationIdentityCompletionTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("faranou-binding-completion-").FullName;
    private static readonly InstallationBinding Binding =
        new(1, "installation-bound-0001", "bound-customer", Guid.NewGuid());

    private IConfiguration Configuration(string? installationId = null) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            [InstallationBindingStore.DirectoryKey] = _directory,
            ["Provisioning:InstallationId"] = installationId
        })
        .Build();

    private InstallationBindingStore Store() => new(Configuration());

    private CustomerProvisioningSettings PostConfigured(string installationId)
    {
        var settings = new CustomerProvisioningSettings { InstallationId = installationId };
        new InstallationBindingOptionsSetup(Store(), Configuration(installationId)).PostConfigure(null, settings);
        return settings;
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AConfiguredIdThatMatchesTheFile_TakesCustomerReferenceAndBoundaryFromIt()
    {
        Store().Save(Binding);

        var settings = PostConfigured(Binding.InstallationId);

        Assert.Equal(Binding.CustomerReference, settings.CustomerReference);
        Assert.Equal(Binding.CustomerBoundaryId, settings.CustomerBoundaryId);
        Assert.False(settings.InstallationIdFromBinding);
    }

    [Fact]
    public void AConfiguredIdOfAnotherInstallation_TakesNothingFromTheFile()
    {
        Store().Save(Binding);

        var settings = PostConfigured("installation-configured-1");

        Assert.Equal("installation-configured-1", settings.InstallationId);
        Assert.Empty(settings.CustomerReference);
        Assert.Equal(Guid.Empty, settings.CustomerBoundaryId);
    }

    [Fact]
    public void AnUnreadableFile_DoesNotDisableAConfiguredId()
    {
        File.WriteAllText(Path.Combine(_directory, InstallationBindingStore.FileName), "{ half");

        var settings = PostConfigured("installation-configured-1");
        var signing = new WindowsCngCustomerAcknowledgementSigningOptions();
        new InstallationBindingOptionsSetup(Store(), Configuration("installation-configured-1"))
            .PostConfigure(null, signing);

        Assert.Equal("installation-configured-1", settings.InstallationId);
        Assert.False(signing.Enabled);
        // Without a configured identity the same file still fails closed.
        Assert.Throws<InstallationBindingUnavailableException>(() => PostConfigured(string.Empty));
    }

    private InstallationIdentityRecoveryService Recovery(
        IServiceScopeFactory scopes, CustomerProvisioningSettings? settings = null, IActivationKeyProvisioner? keys = null) =>
        new(
            scopes,
            Options.Create(settings ?? new CustomerProvisioningSettings()),
            Options.Create(new WindowsCngCustomerAcknowledgementSigningOptions()),
            Options.Create(new LicenseRuntimeGateOptions()),
            Store(),
            keys ?? new NoKeys(),
            Configuration(),
            NullLogger<InstallationIdentityRecoveryService>.Instance)
        {
            // Short but real delays: a zero delay completes synchronously and would turn the retries into a busy loop.
            RetryDelays = [TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1), TimeSpan.FromMilliseconds(1)]
        };

    [Fact]
    public async Task Recovery_KeepsRetryingWithBoundedBackoff_UntilTheDatabaseAnswers()
    {
        // The database stays unavailable for more attempts than the back-off schedule has entries.
        using var material = new ActivationMaterial();
        var scopes = new LateScopes(unavailableAttempts: 6, Database(material, licensed: false));
        var service = Recovery(scopes);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await service.Retries.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(7, scopes.Attempts);
    }

    [Fact]
    public async Task Recovery_StopsOnlyWithTheHost_WhileTheDatabaseNeverAnswers()
    {
        var scopes = new LateScopes(unavailableAttempts: int.MaxValue, null);
        var service = Recovery(scopes);

        await service.StartAsync(TestContext.Current.CancellationToken);
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (scopes.Attempts < 8 && DateTime.UtcNow < deadline)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.False(service.Retries.IsCompleted);

        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(service.Retries.IsCompleted);
        Assert.True(scopes.Attempts >= 8, scopes.Attempts.ToString());
    }

    [Fact]
    public async Task Recovery_TakesTheIdFromTheSingleValidLicense()
    {
        using var material = new ActivationMaterial();
        var settings = new CustomerProvisioningSettings();
        var service = Recovery(new LateScopes(0, Database(material, licensed: true)), settings);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        var recovered = Store().Current;
        Assert.NotNull(recovered);
        Assert.Equal(ActivationHttp.InstallationId, recovered.InstallationId);
        Assert.Empty(recovered.CustomerReference);
        Assert.Equal(ActivationHttp.InstallationId, settings.InstallationId);
        Assert.True(settings.InstallationIdFromBinding);
    }

    [Fact]
    public async Task Recovery_NeverReplacesABindingAdoptedMeanwhile()
    {
        // An activation adopts and saves its (richer) binding between the recovery's first check and its save.
        using var material = new ActivationMaterial();
        var store = Store();
        var adopted = new InstallationBinding(1, ActivationHttp.InstallationId, "adopted-customer", Guid.NewGuid());
        var scopes = new LateScopes(0, Database(material, licensed: true), onScope: () => store.Save(adopted));
        var service = new InstallationIdentityRecoveryService(
            scopes,
            Options.Create(new CustomerProvisioningSettings()),
            Options.Create(new WindowsCngCustomerAcknowledgementSigningOptions()),
            Options.Create(new LicenseRuntimeGateOptions()),
            store,
            new NoKeys(),
            Configuration(),
            NullLogger<InstallationIdentityRecoveryService>.Instance);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(adopted, store.Current);
        Assert.Equal(adopted, Store().Current);
    }

    [Fact]
    public async Task Recovery_LeavesAnUnreadableBindingAlone()
    {
        File.WriteAllText(Path.Combine(_directory, InstallationBindingStore.FileName), "{ half");
        using var material = new ActivationMaterial();
        var scopes = new LateScopes(0, Database(material, licensed: true));
        var service = Recovery(scopes);

        await service.StartAsync(TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.True(service.Retries.IsCompleted);
        Assert.Equal(0, scopes.Attempts);
        Assert.Equal("{ half", File.ReadAllText(Path.Combine(_directory, InstallationBindingStore.FileName)));
    }

    /// <summary>A service provider with an in-memory database (optionally holding one valid current license) and
    /// everything <see cref="LicenseEnvelopeValidator"/> needs to verify it.</summary>
    private static IServiceScopeFactory Database(ActivationMaterial material, bool licensed)
    {
        var services = new ServiceCollection();
        // One name for every scope: the options action runs per scope, so a name chosen inside it would give the
        // seeding scope and the service's scope two different databases.
        var databaseName = Guid.NewGuid().ToString("N");
        services.AddDbContext<Data.DatabaseContext>(options => options.UseInMemoryDatabase(databaseName));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<LicenseEvaluator>();
        services.AddSingleton<ILicenseSignatureVerifier, EcdsaP256Sha256Verifier>();
        services.AddSingleton<ITrustedKeyResolver>(new StaticTrustedKeyResolver([
            new TrustedPublicKey("license-key-1", LicenseAlgorithms.EcdsaP256Sha256,
                material.LicenseKey.ExportSubjectPublicKeyInfo())
        ]));
        var provider = services.BuildServiceProvider();
        if (licensed)
        {
            var (envelope, payload) = material.SignLicense();
            using var scope = provider.CreateScope();
            var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
            database.InstalledLicenses.Add(new Domain.InstalledLicense
            {
                InstallationIdentityId = Guid.NewGuid(),
                InstallationId = payload.InstallationId,
                LicenseId = payload.LicenseId,
                Sequence = payload.Sequence,
                FormatVersion = envelope.FormatVersion,
                Kid = envelope.Kid,
                Algorithm = envelope.Algorithm,
                PayloadJson = envelope.PayloadJson,
                SignatureBase64 = envelope.SignatureBase64,
                EnvelopeJson = JsonSerializer.Serialize(envelope, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                PayloadDigest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(envelope.PayloadJson))).ToLowerInvariant(),
                State = Domain.InstalledLicense.StateCurrent
            });
            database.SaveChanges();
        }

        return provider.GetRequiredService<IServiceScopeFactory>();
    }

    private sealed class NoKeys : IActivationKeyProvisioner
    {
        public Task<ActivationKeyResult> EnsureAsync(
            string installationId, bool confirmSoftwareProviderRisk, bool createMissing = true,
            CancellationToken cancellationToken = default) => Task.FromResult(new ActivationKeyResult(true, null));
    }

    /// <summary>Throws "database not ready" for the first attempts, then hands out real scopes.</summary>
    private sealed class LateScopes(int unavailableAttempts, IServiceScopeFactory? ready, Action? onScope = null)
        : IServiceScopeFactory
    {
        public int Attempts { get; private set; }

        public IServiceScope CreateScope()
        {
            Attempts++;
            if (Attempts <= unavailableAttempts || ready is null)
                throw new InvalidOperationException("database not ready");
            onScope?.Invoke();
            return ready.CreateScope();
        }
    }
}
