using Infrastructure.Licensing;
using Infrastructure.Provisioning;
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

    [Fact]
    public async Task Recovery_RetriesInTheBackgroundWhileTheDatabaseIsNotReady()
    {
        var scopes = new UnavailableScopes();
        var service = new InstallationIdentityRecoveryService(
            scopes,
            Options.Create(new CustomerProvisioningSettings()),
            Options.Create(new WindowsCngCustomerAcknowledgementSigningOptions()),
            Options.Create(new LicenseRuntimeGateOptions()),
            Store(),
            null!,
            Configuration(),
            NullLogger<InstallationIdentityRecoveryService>.Instance)
        {
            RetryDelays = [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero]
        };

        await service.StartAsync(TestContext.Current.CancellationToken);
        await service.Retries.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        await service.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(4, scopes.Attempts);
    }

    private sealed class UnavailableScopes : IServiceScopeFactory
    {
        public int Attempts { get; private set; }

        public IServiceScope CreateScope()
        {
            Attempts++;
            throw new InvalidOperationException("database not ready");
        }
    }
}
