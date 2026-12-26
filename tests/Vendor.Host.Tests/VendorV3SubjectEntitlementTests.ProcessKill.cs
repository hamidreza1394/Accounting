extern alias CustomerServer;

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;
using CLic = CustomerServer::Infrastructure.Licensing;
using CProv = CustomerServer::Infrastructure.Provisioning;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Mission D: a REAL operating-system process kill at the Import/Apply boundary. The Customer Host runs as a separate OS process
/// (<c>tests/Customer.ActivationProcessHost</c>, real Kestrel socket, real SQL Server). Host A is parked at the first write of the
/// provisioning apply step (the license import has already committed in its own transaction) and is then SIGKILLed. Hosts B and C
/// are brand-new processes over the same database.
/// Declared stand-ins (hardware / durable-store edges, identical to the in-process suite): installation-identity proof and key
/// metadata, acknowledgement signer, and a file-backed revocation state that survives the kill.
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private sealed class ChildHost : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _stderr;
        private readonly HttpClient _client;
        private readonly string _bootstrapTokenDirectory;
        public int ProcessId => _process.Id;
        public bool HasExited => _process.HasExited;
        public int ExitCode => _process.ExitCode;

        private ChildHost(Process process, int port, string address, StringBuilder stderr, string bootstrapTokenDirectory)
        {
            _process = process;
            _stderr = stderr;
            _bootstrapTokenDirectory = bootstrapTokenDirectory;
            Address = address;
            _client = new HttpClient(new HttpClientHandler { UseCookies = true, AllowAutoRedirect = false })
            {
                BaseAddress = new Uri(address), Timeout = TimeSpan.FromMinutes(2)
            };
        }

        public string Address { get; }

        private static string HelperDll()
        {
            var configuration = Directory.GetParent(AppContext.BaseDirectory.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.Name ?? "Release";
            var project = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../Customer.ActivationProcessHost"));
            foreach (var candidate in new[] { configuration, "Release", "Debug" })
            {
                var dll = Path.Combine(project, "bin", candidate, "net10.0", "Customer.ActivationProcessHost.dll");
                if (File.Exists(dll)) return dll;
            }

            throw new FileNotFoundException("Customer.ActivationProcessHost was not built: " + project);
        }

        public static async Task<ChildHost> StartAsync(
            string directory, CustomerDatabase database, ActivationKeys keys, string installationId, string? pauseMarker, CancellationToken ct)
        {
            const int port = 0; // the child binds an OS-assigned free port and reports the real address (no allocate-then-bind race)
            // D-173: the one-time bootstrap credential lives in a directory shared by hosts A, B and C of
            // this test: the file outlives the SIGKILLed process (that is its whole point), so every new
            // process re-ensures and presents the same credential, exactly as in production.
            var bootstrapTokenDirectory = Path.Combine(directory, "bootstrap-token");
            var settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:ConnectionString"] = database.ConnectionString,
                ["Licensing:RuntimeGate:Enabled"] = "true",
                ["Licensing:DeploymentMode"] = "Dedicated",
                ["Licensing:SubjectEntitlementEnforcement:Enabled"] = "true",
                ["Licensing:FirstActivation:Enabled"] = "true",
                ["Licensing:FirstActivation:BootstrapTokenDirectory"] = bootstrapTokenDirectory,
                ["Licensing:TrustedLicenseKeys:" + ImportKid] = Convert.ToBase64String(keys.License.ExportSubjectPublicKeyInfo()),
                ["Provisioning:InstallationId"] = installationId,
                ["Provisioning:CustomerReference"] = ActivationCustomerReference,
                ["Provisioning:CustomerBoundaryId"] = "11111111-2222-3333-4444-555555555555",
                ["Provisioning:TrustedVendorKeys:" + ActivationProvisioningKid] = Convert.ToBase64String(keys.Provisioning.ExportSubjectPublicKeyInfo()),
                [CProv.ConfigurationCustomerProvisioningAcknowledgementTrustStore.SectionPath + ":customer-ack-test-key"] =
                    Convert.ToBase64String(keys.Acknowledgement.ExportSubjectPublicKeyInfo()),
                ["RateLimiting:Activation:PermitLimit"] = "100000",
                ["RateLimiting:ActivationGlobal:PermitLimit"] = "100000",
                ["RateLimiting:Api:PermitLimit"] = "100000",
                ["RateLimiting:ApiSensitive:PermitLimit"] = "100000",
                ["RateLimiting:Login:PermitLimit"] = "100000"
            };
            var config = Path.Combine(directory, $"host-{Guid.NewGuid():N}.json");
            await File.WriteAllTextAsync(config, JsonSerializer.Serialize(new
            {
                port, parentProcessId = Environment.ProcessId, settings,
                ackPrivateKeyPkcs8 = Convert.ToBase64String(keys.Acknowledgement.ExportPkcs8PrivateKey()),
                revocationKid = ActivationRevocationKid,
                revocationSpki = Convert.ToBase64String(keys.Revocation.ExportSubjectPublicKeyInfo()),
                stateFile = Path.Combine(directory, "revocation-state.json"),
                pauseMarkerFile = pauseMarker
            }, JsonSerializerOptions.Web), ct);

            var info = new ProcessStartInfo("dotnet")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true
            };
            info.ArgumentList.Add(HelperDll());
            info.ArgumentList.Add(config);
            info.Environment["ASPNETCORE_URLS"] = "";
            var process = Process.Start(info) ?? throw new InvalidOperationException("Customer host process did not start.");
            ChildHost? host = null;
            var diagnostics = new StringBuilder();
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (diagnostics) diagnostics.AppendLine(e.Data); };
            process.BeginErrorReadLine();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            while (true)
            {
                var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
                if (line is null) throw new InvalidOperationException("Customer host exited before READY: " + diagnostics);
                if (line.StartsWith("READY ", StringComparison.Ordinal))
                {
                    host = new ChildHost(process, port, line.Split(' ')[2], diagnostics, bootstrapTokenDirectory);
                    break;
                }
            }

            // Drain stdout so the pipe never blocks the child.
            _ = Task.Run(async () => { while (await process.StandardOutput.ReadLineAsync() is not null) { } }, CancellationToken.None);
            return host!;
        }

        public string Diagnostics()
        {
            lock (_stderr) return _stderr.Length > 2000 ? _stderr.ToString(0, 2000) : _stderr.ToString();
        }

        /// <summary>SIGKILL (Process.Kill): no shutdown hooks, no finally blocks, no graceful SQL disconnect.</summary>
        public async Task KillAsync(CancellationToken ct)
        {
            _process.Kill(entireProcessTree: true);
            await _process.WaitForExitAsync(ct);
        }

        public async Task<string> PhaseAsync(CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/licensing/activation/state");
            // D-173: an OPEN bootstrap window reveals the phase only with the one-time credential;
            // the file outlives the killed process, so every host reads and presents it.
            var bootstrap = ReadBootstrapCredential();
            if (bootstrap is not null)
                request.Headers.Add(CLic.FirstActivationBootstrapToken.HeaderName, bootstrap);
            using var response = await _client.SendAsync(request, ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var state = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement;
            // A closed bootstrap window is answered by the phase-free minimal payload (the phase is
            // not revealed to a credential-less caller; /api/v1/licensing/status publishes it
            // without credentials anyway), so a closed installation reads as "closed" here.
            return state.TryGetProperty("phase", out var phase)
                ? phase.GetString()!
                : state.TryGetProperty("bootstrapWindowClosed", out var closed) && closed.GetBoolean()
                    ? "closed"
                    : "local-only";
        }

        public async Task<(HttpStatusCode Status, string Body)> ActivateAsync(string bundleJson, CancellationToken ct)
        {
            using var antiforgery = await _client.GetAsync("/api/v1/provisioning/enrollment/antiforgery", ct);
            Assert.Equal(HttpStatusCode.OK, antiforgery.StatusCode);
            var token = JsonDocument.Parse(await antiforgery.Content.ReadAsStringAsync(ct)).RootElement;
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/licensing/activation")
            {
                Content = JsonContent.Create(new { bundleJson, confirmSoftwareProviderRisk = false })
            };
            request.Headers.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("requestToken").GetString()!);
            // D-173: a real local first-activation client reads the one-time bootstrap credential from its
            // file and presents it in the call; once the file is gone (the credential was consumed) the
            // activation phase rule decides, so this client never fabricates a credential.
            var bootstrap = ReadBootstrapCredential();
            if (bootstrap is not null)
                request.Headers.Add(CLic.FirstActivationBootstrapToken.HeaderName, bootstrap);
            using var response = await _client.SendAsync(request, ct);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }

        private string? ReadBootstrapCredential()
        {
            try
            {
                var path = new CLic.FirstActivationBootstrapToken(
                    Options.Create(new CLic.FirstActivationOptions
                    {
                        BootstrapTokenDirectory = _bootstrapTokenDirectory
                    }),
                    new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()).FilePath!;
                return File.Exists(path) ? File.ReadAllText(path).Trim() : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync(CancellationToken.None);
            }

            _process.Dispose();
        }
    }

    private sealed record ActivationDbSnapshot(
        int Licenses, int Users, int Companies, int Claims, string[] LicenseIds, string[] UserIds, string[] CompanyIds,
        Dictionary<string, int> AuditByType, string[] RejectionCodes);

    private static async Task<ActivationDbSnapshot> SnapshotAsync(CustomerDatabase database, CancellationToken ct)
    {
        await using var context = database.NewContext();
        var audit = await context.SecurityAuditEvents.AsNoTracking().OrderBy(item => item.OccurredAtUtc).ToListAsync(ct);
        return new ActivationDbSnapshot(
            await context.InstalledLicenses.CountAsync(ct), await context.Users.CountAsync(ct), await context.Companies.CountAsync(ct),
            await context.ProvisioningRequestClaims.CountAsync(ct),
            (await context.InstalledLicenses.AsNoTracking().Select(item => item.Id.ToString()).ToListAsync(ct)).Order().ToArray(),
            (await context.Users.AsNoTracking().Select(item => item.Id.ToString()).ToListAsync(ct)).Order().ToArray(),
            (await context.Companies.AsNoTracking().Select(item => item.Id.ToString()).ToListAsync(ct)).Order().ToArray(),
            audit.GroupBy(item => item.EventType).ToDictionary(group => group.Key, group => group.Count()),
            audit.Where(item => item.EventType == "InstallationActivationRejected")
                .Select(item => JsonDocument.Parse(item.DetailsJson!).RootElement.GetProperty("errorCode").GetString()!).ToArray());
    }

    private static int Audit(ActivationDbSnapshot snapshot, string type) =>
        snapshot.AuditByType.TryGetValue(type, out var count) ? count : 0;

    [Fact]
    public async Task FirstActivation_RealProcessKillBetweenImportAndApply_RecoversOnANewProcess_IsIdempotent_AndRejectsAnotherBundle()
    {
        await using var customer = await CustomerDatabase.TryCreateAsync();
        if (customer is null) return;
        using var keys = new ActivationKeys();
        var material = await IssueActivationMaterialAsync(keys);
        var other = await IssueActivationMaterialAsync(keys, sequence: 2);
        var installationId = material.License.InstallationId;
        var ct = TestContext.Current.CancellationToken;
        var directory = Path.Combine(Path.GetTempPath(), "faranou-process-kill-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var marker = Path.Combine(directory, "apply-reached.marker");

        try
        {
            var initial = await SnapshotAsync(customer, ct);
            Assert.Equal((0, 0, 0, 0), (initial.Licenses, initial.Users, initial.Companies, initial.Claims));

            // ---- Host A: parked at the first write of the apply step, then SIGKILLed ----
            ActivationDbSnapshot beforeKill;
            int killedProcessId;
            int hostAExit;
            await using (var hostA = await ChildHost.StartAsync(directory, customer, keys, installationId, marker, ct))
            {
                killedProcessId = hostA.ProcessId;
                Assert.Equal("unlicensed", await hostA.PhaseAsync(ct));
                var inFlight = hostA.ActivateAsync(material.Bundle(), ct);

                var deadline = DateTime.UtcNow.AddSeconds(90);
                while (!File.Exists(marker) && DateTime.UtcNow < deadline && !hostA.HasExited)
                    await Task.Delay(100, ct);
                Assert.True(File.Exists(marker), "The apply boundary was not reached: " + hostA.Diagnostics());
                Assert.False(inFlight.IsCompleted, "The activation request must still be in flight at the boundary.");

                beforeKill = await SnapshotAsync(customer, ct);
                // Import committed, Apply wrote nothing, no success audit exists yet.
                Assert.Equal((1, 0, 0, 0), (beforeKill.Licenses, beforeKill.Users, beforeKill.Companies, beforeKill.Claims));
                Assert.Equal(0, Audit(beforeKill, "InstallationActivationApplied"));
                Assert.Empty(beforeKill.RejectionCodes);

                await hostA.KillAsync(ct);
                Assert.True(hostA.HasExited);
                hostAExit = hostA.ExitCode;
                Assert.NotEqual(0, hostA.ExitCode); // killed, not a clean shutdown (SIGKILL = 137 on Linux)
                // SIGKILL (not a clean exit): the request never completes with a response.
                await Assert.ThrowsAnyAsync<Exception>(() => inFlight);
            }

            var afterKill = await SnapshotAsync(customer, ct);
            Assert.Equal(beforeKill.LicenseIds, afterKill.LicenseIds);
            Assert.Equal((1, 0, 0, 0), (afterKill.Licenses, afterKill.Users, afterKill.Companies, afterKill.Claims));
            Assert.Equal(beforeKill.AuditByType, afterKill.AuditByType);

            // ---- Host B: a different OS process over the same database ----
            await using var hostB = await ChildHost.StartAsync(directory, customer, keys, installationId, null, ct);
            Assert.NotEqual(killedProcessId, hostB.ProcessId);
            Assert.Equal("bootstrap_pending", await hostB.PhaseAsync(ct));

            var takeover = await hostB.ActivateAsync(other.Bundle(), ct);
            Assert.Equal(HttpStatusCode.Conflict, takeover.Status);
            Assert.Contains("activation_closed", takeover.Body);
            var afterTakeover = await SnapshotAsync(customer, ct);
            Assert.Equal((1, 0, 0, 0), (afterTakeover.Licenses, afterTakeover.Users, afterTakeover.Companies, afterTakeover.Claims));
            Assert.Equal(afterKill.LicenseIds, afterTakeover.LicenseIds);

            var recovered = await hostB.ActivateAsync(material.Bundle(), ct);
            Assert.True(recovered.Status == HttpStatusCode.OK, recovered.Body + hostB.Diagnostics());
            using (var body = JsonDocument.Parse(recovered.Body))
            {
                Assert.False(body.RootElement.GetProperty("alreadyActivated").GetBoolean());
                Assert.Single(body.RootElement.GetProperty("companies").EnumerateArray());
            }

            var recoveredState = await SnapshotAsync(customer, ct);
            Assert.Equal((1, 1, 1, 1), (recoveredState.Licenses, recoveredState.Users, recoveredState.Companies, recoveredState.Claims));
            Assert.Equal(afterKill.LicenseIds, recoveredState.LicenseIds);
            Assert.Equal(1, Audit(recoveredState, "InstallationActivationApplied"));

            // ---- Replay on the same process, then on a third process after a second SIGKILL ----
            var replay = await hostB.ActivateAsync(material.Bundle(), ct);
            Assert.True(replay.Status == HttpStatusCode.OK, replay.Body);
            Assert.True(JsonDocument.Parse(replay.Body).RootElement.GetProperty("alreadyActivated").GetBoolean());
            var afterReplay = await SnapshotAsync(customer, ct);
            Assert.Equal(recoveredState.LicenseIds, afterReplay.LicenseIds);
            Assert.Equal(recoveredState.UserIds, afterReplay.UserIds);
            Assert.Equal(recoveredState.CompanyIds, afterReplay.CompanyIds);
            Assert.Equal((1, 1, 1, 1), (afterReplay.Licenses, afterReplay.Users, afterReplay.Companies, afterReplay.Claims));
            Assert.Equal(1, Audit(afterReplay, "InstallationActivationApplied"));

            await hostB.KillAsync(ct);
            await using var hostC = await ChildHost.StartAsync(directory, customer, keys, installationId, null, ct);
            Assert.Equal("bootstrap_pending", await hostC.PhaseAsync(ct));
            var replayC = await hostC.ActivateAsync(material.Bundle(), ct);
            Assert.True(replayC.Status == HttpStatusCode.OK, replayC.Body);
            Assert.True(JsonDocument.Parse(replayC.Body).RootElement.GetProperty("alreadyActivated").GetBoolean());

            var rejectedAgain = await hostC.ActivateAsync(other.Bundle(), ct);
            Assert.Equal(HttpStatusCode.Conflict, rejectedAgain.Status);
            Assert.Contains("activation_closed", rejectedAgain.Body);

            var final = await SnapshotAsync(customer, ct);
            Assert.Equal(recoveredState.LicenseIds, final.LicenseIds);
            Assert.Equal(recoveredState.UserIds, final.UserIds);
            Assert.Equal(recoveredState.CompanyIds, final.CompanyIds);
            Assert.Equal((1, 1, 1, 1), (final.Licenses, final.Users, final.Companies, final.Claims));
            // Audit consistency: exactly one success event for the whole story, one rejection per refused different bundle.
            Assert.Equal(1, Audit(final, "InstallationActivationApplied"));
            Assert.Equal(["activation_closed", "activation_closed"], final.RejectionCodes);
            // Import-side events were written exactly once (by the killed process) and never duplicated by recovery or replay.
            Assert.Equal(1, Audit(beforeKill, "LicenseImported"));
            Assert.Equal(1, Audit(final, "LicenseImported"));
            Assert.Equal(1, Audit(final, "InstallationIdentityEnrolled"));
            Assert.Equal(0, Audit(afterKill, "ProvisioningApplied"));
            Assert.Equal(1, Audit(final, "ProvisioningApplied"));
            if (Environment.GetEnvironmentVariable("FARANO_PROCESS_KILL_EVIDENCE") is { Length: > 0 } evidencePath)
                File.WriteAllText(evidencePath, JsonSerializer.Serialize(new
                {
                    killedProcessId, killedExitCode = hostAExit, beforeKill, afterKill, afterTakeover, recoveredState, afterReplay, final
                }, new JsonSerializerOptions { WriteIndented = true }));
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }
    }
}
