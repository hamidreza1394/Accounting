using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Customer.ActivationProcessHost;

/// <summary>
/// TEST-ONLY separate OS process that runs the REAL Customer Host (Server) on a real Kestrel socket. It exists so a test can
/// SIGKILL the process at a precise durable boundary. Declared stand-ins (same as the in-process ActivationHost tests):
/// installation-identity proof / key metadata (Windows CNG hardware), the acknowledgement signer, and a FILE-backed revocation
/// state (so it survives the kill like the production durable store). Nothing here is shipped or referenced by production code.
/// </summary>
internal static class Entry
{
    private sealed record Options(
        int Port, int ParentProcessId, Dictionary<string, string?> Settings, string AckPrivateKeyPkcs8, string RevocationKid,
        string RevocationSpki, string StateFile, string? PauseMarkerFile);

    public static async Task<int> Main(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0])) { Console.Error.WriteLine("config path required"); return 64; }
        var options = JsonSerializer.Deserialize<Options>(File.ReadAllText(args[0]), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        using var ack = ECDsa.Create();
        ack.ImportPkcs8PrivateKey(Convert.FromBase64String(options.AckPrivateKeyPkcs8), out _);
        var revocationSpki = Convert.FromBase64String(options.RevocationSpki);
        var state = new FileRevocationState(options.StateFile);

        // Safety net so an aborted test run can never leave this process (and its SQL connections) behind.
        _ = Task.Run(async () =>
        {
            var started = DateTime.UtcNow;
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(2));
                var parentAlive = false;
                try { parentAlive = !System.Diagnostics.Process.GetProcessById(options.ParentProcessId).HasExited; } catch (ArgumentException) { }
                if (!parentAlive || DateTime.UtcNow - started > TimeSpan.FromMinutes(20)) Environment.Exit(70);
            }
        });

        await using var factory = new WebApplicationFactory<global::Program>().WithWebHostBuilder(webHost =>
        {
            foreach (var (name, value) in options.Settings) webHost.UseSetting(name, value);
            webHost.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(options.Settings));
            webHost.ConfigureTestServices(services =>
            {
                services.ConfigureDbContext<global::Data.DatabaseContext>(db =>
                    db.AddInterceptors(new PauseBeforeApplyInterceptor(options.PauseMarkerFile)));
                services.RemoveAll<IOfflineRevocationStateStore>();
                services.AddSingleton<IOfflineRevocationStateStore>(state);
                services.RemoveAll<IActivationRevocationStep>();
                services.AddScoped<IActivationRevocationStep>(_ =>
                {
                    var resolver = new FixedKeys(options.RevocationKid, revocationSpki);
                    return new ConsumerStep(new OfflineRevocationConsumer(resolver, state, TimeProvider.System), resolver, state);
                });
                services.RemoveAll<ILocalInstallationKeyMetadataProvider>();
                services.AddScoped<ILocalInstallationKeyMetadataProvider, KeyMetadata>();
                services.RemoveAll<IInstallationIdentityProofVerifier>();
                services.AddScoped<IInstallationIdentityProofVerifier, ValidProof>();
                services.RemoveAll<ICustomerProvisioningAcknowledgementSigningProvider>();
                services.AddSingleton<ICustomerProvisioningAcknowledgementSigningProvider>(new AckSigner(ack));
            });
        });
        factory.UseKestrel(options.Port);
        factory.StartServer();
        Console.Out.WriteLine("READY " + Environment.ProcessId + " " + factory.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.First());
        Console.Out.Flush();
        await Task.Delay(Timeout.Infinite);
        return 0;
    }

    /// <summary>
    /// Blocks forever at the FIRST write of the provisioning apply step (the claim insert). By then the license import has already
    /// committed in its own transaction. The marker file tells the test that boundary is reached; the test then kills this process.
    /// </summary>
    private sealed class PauseBeforeApplyInterceptor(string? markerFile) : SaveChangesInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (markerFile is not null && eventData.Context!.ChangeTracker.Entries().Any(entry =>
                    entry.State == EntityState.Added && entry.Metadata.ClrType.Name == "ProvisioningRequestClaim"))
            {
                await File.WriteAllTextAsync(markerFile, Environment.ProcessId.ToString(), CancellationToken.None);
                await Task.Delay(Timeout.Infinite, CancellationToken.None);
            }
            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed class FileRevocationState(string path) : IOfflineRevocationStateStore
    {
        private sealed record Stored(long Sequence, string Digest, DateTimeOffset ExpiresAtUtc, string[] Revoked);

        public long? Sequence => Read()?.Sequence;

        private Stored? Read() => File.Exists(path) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)) : null;

        public Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default)
        {
            var stored = Read();
            return Task.FromResult(stored is null
                ? null
                : new OfflineRevocationState(stored.Sequence, stored.Digest, stored.ExpiresAtUtc, new HashSet<string>(stored.Revoked)));
        }

        public Task<bool> TryApplyAsync(OfflineRevocationList list, OfflineRevocationListEnvelope envelope, string snapshotDigest,
            CancellationToken cancellationToken = default)
        {
            if (Read() is { } current && list.Sequence <= current.Sequence) return Task.FromResult(false);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(
                new Stored(list.Sequence, snapshotDigest, list.ExpiresAtUtc, list.RevokedLicenseIds.ToArray())));
            File.Move(temporary, path, overwrite: true);
            return Task.FromResult(true);
        }
    }

    private sealed class FixedKeys(string keyId, byte[] spki) : IOfflineRevocationKeyResolver
    {
        public bool TryResolve(string requestedKeyId, out ReadOnlyMemory<byte> trustedPublicKeySpki)
        {
            var known = string.Equals(requestedKeyId, keyId, StringComparison.Ordinal);
            trustedPublicKeySpki = known ? spki : ReadOnlyMemory<byte>.Empty;
            return known;
        }
    }

    private sealed class ConsumerStep(OfflineRevocationConsumer consumer, IOfflineRevocationKeyResolver keys, FileRevocationState state)
        : IActivationRevocationStep
    {
        public async Task<ActivationRevocationStepResult> VerifyAsync(OfflineRevocationListEnvelope snapshot, CancellationToken cancellationToken)
        {
            var verified = await new OfflineRevocationConsumer(keys, new ScratchState(), TimeProvider.System).ApplyAsync(snapshot, cancellationToken);
            return verified.Success ? ActivationRevocationStepResult.Applied()
                : ActivationRevocationStepResult.Failed(verified.ErrorCode ?? "offline_revocation_unavailable");
        }

        public async Task<ActivationRevocationStepResult> ApplyAsync(OfflineRevocationListEnvelope snapshot, CancellationToken cancellationToken)
        {
            using var probe = JsonDocument.Parse(snapshot.PayloadJson);
            if (state.Sequence is { } current && probe.RootElement.TryGetProperty("sequence", out var sequence) && sequence.GetInt64() <= current)
            {
                var verified = await new OfflineRevocationConsumer(keys, new ScratchState(), TimeProvider.System).ApplyAsync(snapshot, cancellationToken);
                return verified.Success ? ActivationRevocationStepResult.Applied()
                    : ActivationRevocationStepResult.Failed(verified.ErrorCode ?? "offline_revocation_unavailable");
            }

            var result = await consumer.ApplyAsync(snapshot, cancellationToken);
            return result.Success ? ActivationRevocationStepResult.Applied()
                : ActivationRevocationStepResult.Failed(result.ErrorCode ?? "offline_revocation_unavailable");
        }
    }

    private sealed class ScratchState : IOfflineRevocationStateStore
    {
        public Task<OfflineRevocationState?> GetCurrentAsync(CancellationToken cancellationToken = default) => Task.FromResult<OfflineRevocationState?>(null);
        public Task<bool> TryApplyAsync(OfflineRevocationList list, OfflineRevocationListEnvelope envelope, string snapshotDigest,
            CancellationToken cancellationToken = default) => Task.FromResult(true);
    }

    private sealed class KeyMetadata : ILocalInstallationKeyMetadataProvider
    {
        public Task<WindowsCngLicenseInstallationKeyProvisioningResult> ReadExistingAsync(string installationId,
            bool softwareProviderRiskConsentRecorded, CancellationToken cancellationToken = default) =>
            Task.FromResult<WindowsCngLicenseInstallationKeyProvisioningResult>(new("key-name", "identity-key-1", WindowsCngLicenseInstallationKeyProvisioner.TpmProviderName,
                LicenseInstallationKeyAssurance.HardwareTpm, new byte[] { 1, 2, 3 }, new string('b', 64), new string('a', 64), false));
    }

    private sealed class ValidProof : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(Domain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(InstallationIdentityProofStatus.Valid);
    }

    private sealed class AckSigner(ECDsa key) : ICustomerProvisioningAcknowledgementSigningProvider
    {
        public Task<CustomerProvisioningAcknowledgementSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalAcknowledgementUtf8, CancellationToken cancellationToken) =>
            Task.FromResult(new CustomerProvisioningAcknowledgementSigningResult(
                true, "customer-ack-test-key",
                Convert.ToBase64String(key.SignData(canonicalAcknowledgementUtf8.Span, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)), null));
    }
}
