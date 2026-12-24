using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Stands for everything a restart keeps: the trusted keys and the TPM-like anchor.</summary>
internal sealed class DurableTrust : IDisposable
{
    /// <summary>Key id of the revocation signer (a public name, not a secret).</summary>
    public const string RevocationKeyId = "revocation-key-1";

    public ActivationMaterial Material { get; } = new();
    public ECDsa RevocationKey { get; } = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    public ChainAnchor Anchor { get; } = new();

    public void Dispose()
    {
        RevocationKey.Dispose();
        Material.Dispose();
    }

    internal sealed class ChainAnchor : IOfflineRevocationRollbackAnchor
    {
        private string _digest = Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;

        public Task<string> ReadDigestAsync(CancellationToken cancellationToken = default) => Task.FromResult(_digest);

        public Task<string> ExtendAsync(string expectedCurrentDigest, ReadOnlyMemory<byte> extensionData,
            string expectedResultDigest, CancellationToken cancellationToken = default)
        {
            var next = Convert.ToHexString(SHA256.HashData(
                [.. Convert.FromHexString(_digest), .. extensionData.Span])).ToLowerInvariant();
            if (_digest != expectedCurrentDigest || next != expectedResultDigest)
                throw new OfflineRevocationRollbackAnchorUnavailableException();
            return Task.FromResult(_digest = next);
        }
    }
}

/// <summary>The activation host with the production revocation step, state store and applier.</summary>
internal sealed class RealRevocationActivationFactory : ActivationFactory
{
    private readonly DurableTrust _trust;

    public RealRevocationActivationFactory(DurableTrust trust)
    {
        _trust = trust;
        Material = trust.Material;
    }

    protected override IDictionary<string, string?> Settings => new Dictionary<string, string?>(base.Settings)
    {
        ["Licensing:OfflineRevocation:TrustedKeys:" + DurableTrust.RevocationKeyId] =
            Convert.ToBase64String(_trust.RevocationKey.ExportSubjectPublicKeyInfo())
    };

    protected override void ConfigureServices(IServiceCollection services)
    {
        base.ConfigureServices(services);
        services.RemoveAll<IOfflineRevocationStateStore>();
        services.AddScoped<IOfflineRevocationStateStore, Data.TpmAnchoredOfflineRevocationStateStore>();
        services.RemoveAll<IOfflineRevocationRollbackAnchor>();
        services.AddSingleton<IOfflineRevocationRollbackAnchor>(_trust.Anchor);
        services.RemoveAll<IActivationRevocationStep>();
        services.AddScoped<IActivationRevocationStep, ApplierActivationRevocationStep>();
    }
}

[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationExpiredSnapshotTests
{
    private static readonly string Password = "Aa1!" + Guid.NewGuid().ToString("N");

    private static string Bundle(DurableTrust trust, string? deploymentModel)
    {
        var now = DateTimeOffset.UtcNow;
        var license = trust.Material.SignLicense().Payload with
        {
            IssuedAtUtc = now.AddDays(-20),
            DeploymentModel = deploymentModel
        };
        var json = OfflineRevocationListValidator.Serialize(
            new OfflineRevocationList(1, "list-expired", 1, now.AddDays(-10), now.AddDays(-1), []));
        var snapshot = new OfflineRevocationListEnvelope(1, DurableTrust.RevocationKeyId, LicenseAlgorithms.EcdsaP256Sha256, json,
            Convert.ToBase64String(trust.RevocationKey.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        return trust.Material.Bundle(
            envelope: trust.Material.SignPayload(CanonicalJson.SerializePayload(license)),
            package: trust.Material.SignLocalAdministratorPackage(),
            snapshot: snapshot);
    }

    private static async Task<(HttpStatusCode Status, string Body)> ActivateAsync(
        ActivationFactory factory, string bundle)
    {
        var client = factory.CreateLocalBrowser();
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/activation")
        {
            Content = JsonContent.Create(new
            {
                bundleJson = bundle,
                confirmSoftwareProviderRisk = false,
                administrator = new { userName = "local.admin", email = "local.admin@example.test", password = Password }
            })
        };
        var (name, value) = await factory.GetAntiforgeryAsync(client);
        request.Headers.Add(name, value);
        var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<LicenseRuntimeStateSnapshot> StateAsync(ActivationFactory factory)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ILicenseRuntimeStateService>()
            .ResolveAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task PerpetualDedicatedV2_WithAnExpiredSnapshot_Activates_AndSurvivesARestart()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        using var trust = new DurableTrust();
        using var factory = new RealRevocationActivationFactory(trust);
        await factory.InitializeAsync();
        await factory.ResetAsync();

        var activated = await ActivateAsync(factory, Bundle(trust, LicenseDeploymentModels.Dedicated));

        Assert.True(activated.Status == HttpStatusCode.OK, activated.Body);
        Assert.Equal((1, 1, 1, 1, 1), await factory.CountsAsync());
        Assert.Equal(LicenseRuntimeState.Active, (await StateAsync(factory)).State);
        // The acceptance of an expired snapshot is never silent: the log and the activation audit both say so.
        Assert.Contains(factory.Logs.Messages, message => message.Contains("EXPIRED offline revocation snapshot", StringComparison.Ordinal));
        var audit = await factory.WithDatabaseAsync(db => db.SecurityAuditEvents
            .Where(item => item.EventType == "InstallationActivationApplied").ToListAsync());
        Assert.Contains("\"expiredSnapshotAccepted\":true", Assert.Single(audit).DetailsJson);

        using var restarted = new RealRevocationActivationFactory(trust);
        await restarted.InitializeAsync();
        var state = await StateAsync(restarted);
        Assert.True(state.State == LicenseRuntimeState.Active, state.ErrorCode);
    }

    [Fact]
    public async Task TheSameFileWithoutTheSignedDeploymentModel_IsRefused_AndWritesNoLicense()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        using var trust = new DurableTrust();
        using var factory = new RealRevocationActivationFactory(trust);
        await factory.InitializeAsync();
        await factory.ResetAsync();

        var refused = await ActivateAsync(factory, Bundle(trust, deploymentModel: null));

        Assert.Contains("offline_revocation_payload_invalid", refused.Body);
        Assert.Equal((0, 0, 0, 0, 0), await factory.CountsAsync());
    }

    [Fact]
    public async Task ANewerExpiredSnapshot_WithNothingElseNew_IsAcceptedAndAudited()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        using var trust = new DurableTrust();
        using var factory = new RealRevocationActivationFactory(trust);
        await factory.InitializeAsync();
        await factory.ResetAsync();
        var now = DateTimeOffset.UtcNow;
        var license = trust.Material.SignLicense().Payload with
        {
            IssuedAtUtc = now.AddDays(-20),
            DeploymentModel = LicenseDeploymentModels.Dedicated
        };
        var envelope = trust.Material.SignPayload(CanonicalJson.SerializePayload(license));
        var package = trust.Material.SignPackage();

        string File(long sequence, DateTimeOffset issued)
        {
            var json = OfflineRevocationListValidator.Serialize(
                new OfflineRevocationList(1, "list-expired-" + sequence, sequence, issued, now.AddDays(-1), []));
            return trust.Material.Bundle(envelope: envelope, package: package, snapshot: new OfflineRevocationListEnvelope(
                1, DurableTrust.RevocationKeyId, LicenseAlgorithms.EcdsaP256Sha256, json,
                Convert.ToBase64String(trust.RevocationKey.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation))));
        }

        async Task<int> AuditsAsync() => await factory.WithDatabaseAsync(db =>
            db.SecurityAuditEvents.CountAsync(item => item.EventType == "InstallationActivationApplied"));

        var first = File(1, now.AddDays(-10));
        var response = await factory.PostActivationAsync(factory.CreateLocalBrowser(), first);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, await AuditsAsync());

        // The identical file changes nothing and adds no record.
        Assert.True((await factory.PostActivationAsync(factory.CreateLocalBrowser(), first)).IsSuccessStatusCode);
        Assert.Equal(1, await AuditsAsync());

        var newer = await factory.PostActivationAsync(factory.CreateLocalBrowser(), File(2, now.AddDays(-5)));
        Assert.True(newer.IsSuccessStatusCode, await newer.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, await AuditsAsync());
    }
}
