using System;
using System.IO;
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
/// Real Windows runtime checks (DPAPI, the Windows CNG software KSP, the TBS-backed TPM probe and
/// the full automatic metadata provider). They run in the dedicated Windows CI job; on other
/// platforms they are reported as skipped instead of pretending to be green.
/// </summary>
public sealed class KeyProtectionWindowsRuntimeTests
{
    private const string InstallationId = "e2e-install-00000001";

    [Fact]
    public async Task WindowsDpapiLocalKeyProtector_RoundTripsRealDpapi()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the real Windows DPAPI (Windows CI job).");
        await Task.Yield();

        var protector = new WindowsDpapiLocalKeyProtector(InstallationId);
        var nonce = RandomNumberGenerator.GetBytes(48);
        var blob = protector.TryProtect(nonce);
        Assert.NotNull(blob);
        Assert.NotEqual(nonce, blob);

        var opened = protector.TryUnprotect(blob!);
        Assert.NotNull(opened);
        Assert.True(CryptographicOperations.FixedTimeEquals(nonce, opened!));

        // A blob from another installation (different entropy) must fail closed.
        var other = new WindowsDpapiLocalKeyProtector("other-" + InstallationId);
        Assert.Null(other.TryUnprotect(blob!));
    }

    [Fact]
    public async Task WindowsTpm2Probe_ReportsAStateWithoutThrowing_AndNeverSharesProbeKeys()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the real Windows TBS/TPM stack (Windows CI job).");
        await Task.Yield();

        var probe = new WindowsTpm2CapabilityProbe();
        var report = probe.Probe(InstallationId);

        // Any of the defined states is a valid outcome (runners usually have no TPM); the probe
        // itself must never throw and must keep access errors apart from absence.
        Assert.True(Enum.IsDefined(report.State));
        if (report.State != TpmAvailabilityState.Operational)
        {
            Assert.False(string.IsNullOrWhiteSpace(report.FailureReasonCode));
        }

        // The probe key name is installation-derived: never a fixed key shared between customers.
        Assert.NotEqual(
            WindowsTpm2CapabilityProbe.GetProbeKeyName("installation-a"),
            WindowsTpm2CapabilityProbe.GetProbeKeyName("installation-b"));
    }

    [Fact]
    public async Task WindowsCngSoftwareKspProbe_CreatesUsesAndDeletesARealKey()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the real Windows CNG software KSP (Windows CI job).");
        await Task.Yield();

        var prober = new WindowsKeyProtectionRuntimeProber();
        var report = prober.ProbeCngSoftwareKsp(InstallationId);
        Assert.True(report.IsUsable, report.FailureDetail ?? "unknown CNG failure");
    }

    [Fact]
    public async Task WindowsServiceAccountProbe_ReportsTheInteractiveRunnerHonestly()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the real Windows identity (Windows CI job).");
        await Task.Yield();

        var directory = Path.Combine(Path.GetTempPath(), "faranou-kp-probe", Guid.NewGuid().ToString("N"));
        try
        {
            var prober = new WindowsKeyProtectionRuntimeProber();
            var report = prober.ProbeServiceAccount(directory);
            // A CI runner is interactive, not the dedicated service account; the report must say so.
            Assert.False(report.IsDedicatedServiceAccount);
            Assert.True(report.KeyStorageDirectoryUsable, report.FailureDetail ?? "unknown ACL failure");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task FullAutomaticSelection_OnAWindowsRunner_SelectsTheProbedProvider_AndReadsTheKeyBack()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires a real Windows runner (Windows CI job).");
        await Task.Yield();

        // Mirror the real one-time ceremony: the central probe decides the provider; on a
        // TPM-less runner the software provider must be selected automatically (no manual
        // customer configuration), on a TPM-equipped runner the TPM provider is used.
        var probe = new WindowsTpm2CapabilityProbe().Probe(InstallationId);
        var providerName = probe.State == TpmAvailabilityState.Operational
            ? WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName
            : WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName;
        var ceremonyOptions = new WindowsCngLicenseInstallationKeyOptions
        {
            ProviderName = providerName,
            KeyVersion = 1,
            MachineKey = true,
        };
        var created = WindowsCngLicenseInstallationKeyProvisioner.Create(
            ceremonyOptions,
            InstallationId,
            confirmSoftwareProviderRisk: providerName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName);

        try
        {
            await using var database = new DatabaseContext(new DbContextOptionsBuilder<DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);
            var provider = new AutoSelectingInstallationKeyMetadataProvider(
                database,
                Options.Create(new WindowsCngLicenseInstallationKeyOptions
                {
                    ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                    KeyVersion = 1,
                    MachineKey = true,
                }),
                Options.Create(new CustomerProvisioningSettings { InstallationId = InstallationId }),
                new KeyProtectionProviderSelector(),
                new WindowsKeyProtectionRuntimeProber(),
                Options.Create(new KeyProtectionOptions()),
                NullLogger<AutoSelectingInstallationKeyMetadataProvider>.Instance);

            var software = providerName == WindowsCngLicenseInstallationKeyProvisioner.SoftwareProviderName;
            // Automatic selection is never the consent: a software key is refused without it.
            if (software)
                await Assert.ThrowsAsync<SoftwareKeyConsentRequiredException>(
                    () => provider.ReadExistingAsync(InstallationId, softwareProviderRiskConsentRecorded: false));
            var metadata = await provider.ReadExistingAsync(InstallationId, software);

            // The automatic provider must find the exact key the ceremony created.
            Assert.Equal(created.KeyId, metadata.KeyId);
            Assert.Equal(created.ProviderName, metadata.ProviderName);
            Assert.Equal(created.Assurance, metadata.Assurance);
            Assert.True(CryptographicOperations.FixedTimeEquals(
                created.PublicKeySubjectPublicKeyInfo, metadata.PublicKeySubjectPublicKeyInfo));
        }
        finally
        {
            try
            {
                using var key = CngKey.Open(
                    WindowsCngLicenseInstallationKeyProvisioner.GetKeyName(InstallationId, 1),
                    new CngProvider(created.ProviderName),
                    CngKeyOpenOptions.MachineKey);
                key.Delete();
            }
            catch
            {
                // The cleanup must never change the test verdict.
            }
        }
    }

    [Fact]
    public async Task MissingInstallationKey_AutoSelection_FailsClosedWithADistinctCode()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires a real Windows runner (Windows CI job).");
        await Task.Yield();

        await using var database = new DatabaseContext(new DbContextOptionsBuilder<DatabaseContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
            .Options);
        var provider = new AutoSelectingInstallationKeyMetadataProvider(
            database,
            Options.Create(new WindowsCngLicenseInstallationKeyOptions
            {
                ProviderName = WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                KeyVersion = 1,
                MachineKey = true,
            }),
            Options.Create(new CustomerProvisioningSettings { InstallationId = "e2e-install-missing-key" }),
            new KeyProtectionProviderSelector(),
            new WindowsKeyProtectionRuntimeProber(),
            Options.Create(new KeyProtectionOptions()),
            NullLogger<AutoSelectingInstallationKeyMetadataProvider>.Instance);

        // No ceremony ever created a key for this installation: the automatic provider must fail
        // closed with its reason code instead of silently creating or repairing a key.
        var exception = await Assert.ThrowsAsync<CryptographicException>(
            () => provider.ReadExistingAsync("e2e-install-missing-key", true));

        Assert.StartsWith("key_protection_", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DpapiProtectedRollbackAnchor_RunsTheRealDpapiChainAcrossRestarts()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Requires the real Windows DPAPI (Windows CI job).");
        await Task.Yield();

        var directory = Path.Combine(Path.GetTempPath(), "faranou-kp-anchor", Guid.NewGuid().ToString("N"));
        var protector = new WindowsDpapiLocalKeyProtector(InstallationId);
        try
        {
            var anchor = new DpapiProtectedRollbackAnchor(protector, directory);
            var extensionData = System.Text.Encoding.ASCII.GetBytes("FARANOU-OFFLINE-REVOCATION-V1\0test");
            var current = await anchor.ReadDigestAsync();
            Assert.Equal(Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest, current);

            // The same chain math the store uses: SHA-256(current || extensionData).
            var currentBytes = Convert.FromHexString(current);
            var input = new byte[currentBytes.Length + extensionData.Length];
            Buffer.BlockCopy(currentBytes, 0, input, 0, currentBytes.Length);
            Buffer.BlockCopy(extensionData, 0, input, currentBytes.Length, extensionData.Length);
            var expected = Convert.ToHexString(SHA256.HashData(input)).ToLowerInvariant();

            var applied = await anchor.ExtendAsync(current, extensionData, expected);
            Assert.Equal(expected, applied);

            // Restart: a new anchor instance must read the same chain value.
            var restarted = new DpapiProtectedRollbackAnchor(
                new WindowsDpapiLocalKeyProtector(InstallationId), directory);
            Assert.Equal(expected, await restarted.ReadDigestAsync());

            // A different installation (different entropy) must fail closed, never open the blob.
            var foreign = new DpapiProtectedRollbackAnchor(
                new WindowsDpapiLocalKeyProtector("other-" + InstallationId), directory);
            await Assert.ThrowsAsync<Faranou.Licensing.Contracts.OfflineRevocationRollbackAnchorUnavailableException>(
                () => foreign.ReadDigestAsync());
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }
}
