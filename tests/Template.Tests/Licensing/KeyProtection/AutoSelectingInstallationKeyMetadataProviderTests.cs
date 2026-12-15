using System;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Data;
using Infrastructure.Licensing;
using Infrastructure.Licensing.KeyProtection;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Licensing.KeyProtection;

/// <summary>
/// The automatic provider selection for the installation identity key: an enrolled identity is
/// authoritative (no silent provider switch), a fresh installation goes through the central
/// ladder, and every failure is a distinct, reportable code.
/// </summary>
public sealed class AutoSelectingInstallationKeyMetadataProviderTests
{
    private const string InstallationId = "install-0001";

    private static Data.DatabaseContext CreateDatabase() =>
        new(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);

    private static Domain.InstallationIdentity Row(
        string providerName,
        string assurance,
        int keyVersion = 1,
        string state = Domain.InstallationIdentity.StateCurrent) => new()
    {
        InstallationId = InstallationId,
        KeyId = "license-install-" + keyVersion,
        KeyVersion = keyVersion,
        ProviderName = providerName,
        AssuranceLevel = assurance,
        OsInstallationMarkerDigest = new string('a', 64),
        PublicKeyFingerprint = new string('b', 64),
        PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String([1, 2, 3]),
        State = state,
        SoftwareProviderRiskAcceptedAtUtc =
            assurance == Domain.InstallationIdentity.AssuranceSoftwareProtected ? DateTime.UtcNow : null,
        SoftwareProviderRiskAcceptedBy =
            assurance == Domain.InstallationIdentity.AssuranceSoftwareProtected ? "system:test" : null,
    };

    [Theory]
    [InlineData("Microsoft Platform Crypto Provider", "Microsoft Platform Crypto Provider")]
    [InlineData("Microsoft Software Key Storage Provider", "Microsoft Software Key Storage Provider")]
    public void BuildOptionsForProvider_KeepsTheConfiguredVersionAndMachineScope(
        string providerName, string expectedProviderName)
    {
        var baseOptions = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            KeyVersion = 3,
            MachineKey = true,
        };

        var options = AutoSelectingInstallationKeyMetadataProvider.BuildOptionsForProvider(providerName, baseOptions);

        Assert.Equal(expectedProviderName, options.ProviderName);
        Assert.Equal(3, options.KeyVersion);
        Assert.True(options.MachineKey);
    }

    [Fact]
    public void BuildOptionsForProvider_RejectsUnapprovedProviderNames()
    {
        var baseOptions = new WindowsCngLicenseInstallationKeyOptions();

        Assert.Throws<InvalidOperationException>(() =>
            AutoSelectingInstallationKeyMetadataProvider.BuildOptionsForProvider("Unknown Provider", baseOptions));
    }

    [Fact]
    public async Task CurrentIdentityRow_IsAuthoritative_AndRetiredRowsAreIgnored()
    {
        await using var database = CreateDatabase();
        database.InstallationIdentities.Add(Row(
            WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName,
            Domain.InstallationIdentity.AssuranceSoftwareProtected, keyVersion: 2));
        database.InstallationIdentities.Add(Row(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Domain.InstallationIdentity.AssuranceHardwareTpm, keyVersion: 1,
            state: Domain.InstallationIdentity.StateRetired));
        await database.SaveChangesAsync();

        var provider = CreateProvider(database);

        var current = provider.ReadCurrentIdentityRow(InstallationId);

        Assert.NotNull(current);
        Assert.Equal(WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName, current.ProviderName);
        Assert.Equal(2, current.KeyVersion);
    }

    [Fact]
    public async Task FreshInstallation_HasNoCurrentIdentityRow()
    {
        await using var database = CreateDatabase();
        database.InstallationIdentities.Add(Row(
            WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
            Domain.InstallationIdentity.AssuranceHardwareTpm, keyVersion: 1,
            state: Domain.InstallationIdentity.StateRetired));
        await database.SaveChangesAsync();

        var provider = CreateProvider(database);

        Assert.Null(provider.ReadCurrentIdentityRow(InstallationId));
    }

    [Fact]
    public async Task NonWindowsHost_ThrowsPlatformNotSupported_WithoutChoosingAProvider()
    {
        if (OperatingSystem.IsWindows())
        {
            // The Windows behaviour is exercised by the dedicated Windows runtime tests.
            Assert.Skip("This scenario is only reachable on a non-Windows host.");
        }

        await using var database = CreateDatabase();
        var provider = CreateProvider(database);

        var exception = await Assert.ThrowsAsync<PlatformNotSupportedException>(
            () => Task.Run(() => provider.ReadExisting(InstallationId, false)));

        Assert.Contains("Windows CNG", exception.Message, StringComparison.Ordinal);
    }

    private static AutoSelectingInstallationKeyMetadataProvider CreateProvider(Data.DatabaseContext database) =>
        new(
            database,
            Options.Create(new WindowsCngLicenseInstallationKeyOptions
            {
                ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                KeyVersion = 1,
                MachineKey = true,
            }),
            Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
            new KeyProtectionProviderSelector(),
            new FixedProber(),
            Options.Create(new KeyProtectionOptions()),
            NullLogger<AutoSelectingInstallationKeyMetadataProvider>.Instance);

    /// <summary>A fake prober so selection decisions are testable without Windows.</summary>
    private sealed class FixedProber : IKeyProtectionRuntimeProber
    {
        public Tpm2ProbeReport ProbeTpm(string installationId) =>
            new(TpmAvailabilityState.Absent, null, null, false,
                KeyProtectionReasonCodes.TpmAbsent, "FixedProber");

        public DpapiProbeReport ProbeDpapi(string installationId, string storageDirectory) =>
            new(true, null, null);

        public CngSoftwareKspProbeReport ProbeCngSoftwareKsp(string installationId) =>
            new(true, null, null);

        public ServiceAccountProtectionReport ProbeServiceAccount(string keyStorageDirectory) =>
            new(true, true, null, null);
    }
}
