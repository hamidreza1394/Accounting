using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.Extensions.Logging;
using Tpm2Lib;
using Xunit;

namespace Template.Tests.Licensing;

/// <summary>
/// Integration tests of <see cref="Tpm2NvExtendRollbackAnchor"/> against a swtpm TPM 2.0 SIMULATOR over a local socket.
/// This is NOT a hardware TPM and does not exercise the production /dev/tpmrm0 or TBS transports; it validates the
/// anchor's TPM command logic (NV public check, WRITTEN-bit handling, extend/read sequence) and the dictionary-attack
/// guard (one failed authorization must never cascade into the lockout). Skipped if swtpm is absent.
/// </summary>
public sealed class Tpm2NvExtendRollbackAnchorSwtpmTests
{
    private const uint NvOffset = 0x2000;
    private static readonly byte[] Auth = [1, 2, 3, 4];
    private const string ZeroDigest = "0000000000000000000000000000000000000000000000000000000000000000";

    private static TpmNvExtendOptions Options() => new()
    {
        NvIndexOffset = NvOffset,
        NvIndexAuthValueBase64 = Convert.ToBase64String(Auth)
    };

    [Fact]
    public async Task FreshInstall_UnwrittenIndex_ReturnsInitialDigest_ThenExtendChangesDigest()
    {
        using var host = SwtpmHost.StartOrSkip();
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate);
        var anchor = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);

        var initial = await anchor.ReadDigestAsync(TestContext.Current.CancellationToken);
        Assert.Equal(ZeroDigest, initial);

        var data = new byte[] { 9, 9, 9 };
        var expected = Convert.ToHexString(SHA256.HashData([.. new byte[32], .. data])).ToLowerInvariant();
        var extended = await anchor.ExtendAsync(initial, (ReadOnlyMemory<byte>)data, expected, TestContext.Current.CancellationToken);
        Assert.Equal(expected, extended);
        Assert.NotEqual(ZeroDigest, extended);

        // A new connection (fresh ReadDigest) observes the persisted digest, not the initial one.
        Assert.Equal(expected, await anchor.ReadDigestAsync(TestContext.Current.CancellationToken));

        var data2 = new byte[] { 1 };
        var expected2 = Convert.ToHexString(SHA256.HashData([.. Convert.FromHexString(expected), .. data2])).ToLowerInvariant();
        Assert.Equal(expected2, await anchor.ExtendAsync(expected, (ReadOnlyMemory<byte>)data2, expected2, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Extend_WithStaleExpectedDigest_IsRejected_AndDigestUnchanged()
    {
        using var host = SwtpmHost.StartOrSkip();
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate);
        var anchor = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);
        var wrong = new string('a', 64);

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() =>
            anchor.ExtendAsync(wrong, new byte[] { 1 }, wrong, TestContext.Current.CancellationToken));
        Assert.Equal(ZeroDigest, await anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task IndexWithWrongAttributes_FailsClosed_AsUnavailable()
    {
        using var host = SwtpmHost.StartOrSkip();
        // Missing AUTHREAD (PPREAD instead): must never be treated as the initial digest even though it is unwritten.
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Ppread | NvAttr.Platformcreate);
        var anchor = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() =>
            anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(NvAttr.ClearStclear)]
    [InlineData(NvAttr.Orderly)]
    public async Task IndexWithExtraResetCapableAttribute_FailsClosed_AsUnavailable(NvAttr extra)
    {
        using var host = SwtpmHost.StartOrSkip();
        // CLEAR_STCLEAR / ORDERLY can reset an extend index to zero after a TPM reset; the unwritten shortcut
        // must never return the initial digest for such an index (rollback protection).
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate | extra);
        var anchor = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() =>
            anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task NonExtendIndex_FailsClosed_AsUnavailable()
    {
        using var host = SwtpmHost.StartOrSkip();
        host.DefineIndex(NvOffset, NvAttr.Ordinary | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate);
        var anchor = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() =>
            anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task MissingIndex_FailsClosed_AsUnavailable()
    {
        using var host = SwtpmHost.StartOrSkip();
        var anchor = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() =>
            anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
    }

    // ---- Dictionary-attack guard (TPM lockout root-cause fix) ----------------------------------

    [Fact]
    public async Task AuthMismatch_FirstAuthorizedAttemptFails_ThenDaGuardRefusesBeforeBurningMoreFailures()
    {
        using var host = SwtpmHost.StartOrSkip();
        // The index stores auth X; the anchor is configured with auth Y: the first authorized
        // command of a fresh index (NV_Extend) reaches the TPM and is rejected with a real TPM
        // response code (BAD_AUTH family), which increments the dictionary-attack counter.
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate, [0x11, 0x22, 0x33, 0x44]);
        var mismatched = new TpmNvExtendOptions
        {
            NvIndexOffset = NvOffset,
            NvIndexAuthValueBase64 = Convert.ToBase64String([0x99, 0x88, 0x77, 0x66])
        };
        var clock = new ManualTimeProvider();
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(mismatched),
            host.CreateDevice,
            null,
            clock);
        var ct = TestContext.Current.CancellationToken;
        var data = new byte[] { 9, 9, 9 };
        var impossibleResult = new string('a', 64);

        var first = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, data, impossibleResult, ct));
        Assert.IsType<TpmException>(first.InnerException);
        var responseCode = TpmFailureDiagnostics.TryGetTpmResponseCode(first);
        Assert.True(responseCode.HasValue, "the first failure must expose the raw TPM response code");
        Assert.NotEqual(0u, responseCode.Value);

        // Layer 1 (in-process cooldown): while the authorization-failure cooldown runs, further
        // callers are paused without touching the TPM at all.
        var second = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, data, impossibleResult, ct));
        Assert.Equal("paused_after_tpm_authorization_failure", second.FailureDetail);

        // Layer 2 (state-based DA guard): once the cooldown has passed, the guard reads the real
        // dictionary-attack state and refuses BEFORE sending the authorization, so the counter
        // cannot reach maxAuthFail and the lockout never engages. ONE failing operation can no
        // longer cascade into a full dictionary-attack lockout of the installation.
        clock.Advance(Tpm2NvExtendRollbackAnchor.AuthorizationFailureCooldown + TimeSpan.FromSeconds(1));
        var third = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, data, impossibleResult, ct));
        Assert.IsType<TpmDictionaryAttackGuardRefusalException>(third.InnerException);
        Assert.Equal("refused_by_dictionary_attack_guard", third.FailureDetail);

        // And a fourth caller is refused again by the guard without any clock advance: the
        // refusal itself burned no authorization (and starts no pause), so the counter is
        // unchanged and the state keeps being measured before every send.
        var fourth = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, data, impossibleResult, ct));
        Assert.IsType<TpmDictionaryAttackGuardRefusalException>(fourth.InnerException);

        // Exactly ONE failed authorization was burned (the first attempt); every later attempt
        // was refused before it could reach the TPM.
        var da = ReadDaState(host);
        Assert.True(da.LockoutCounter <= 1,
            $"lockoutCounter={da.LockoutCounter}: an extra authorized attempt reached the TPM after the guard refused");
        if (da.MaxAuthFail > 1)
        {
            Assert.False(da.InLockout);
        }
    }

    [Fact]
    public async Task AuthMismatch_NeverLogsTheAuthorizationValue()
    {
        using var host = SwtpmHost.StartOrSkip();
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate, [0x11, 0x22, 0x33, 0x44]);
        var configuredAuth = new byte[] { 0x99, 0x88, 0x77, 0x66 };
        var mismatched = new TpmNvExtendOptions
        {
            NvIndexOffset = NvOffset,
            NvIndexAuthValueBase64 = Convert.ToBase64String(configuredAuth)
        };
        var recorder = new RecordingLogger();
        var clock = new ManualTimeProvider();
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(mismatched),
            host.CreateDevice,
            recorder,
            clock);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, new byte[] { 1 }, new string('a', 64), ct));
        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, new byte[] { 1 }, new string('a', 64), ct));

        // After the cooldown the state-based guard refuses before sending, so the refusal
        // diagnostics are also scanned for the secret.
        clock.Advance(Tpm2NvExtendRollbackAnchor.AuthorizationFailureCooldown + TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, new byte[] { 1 }, new string('a', 64), ct));

        Assert.True(recorder.Messages.Count > 0, "the diagnostics must log the failure shape");
        foreach (var message in recorder.Messages)
        {
            Assert.DoesNotContain(Convert.ToBase64String(configuredAuth), message);
            Assert.DoesNotContain(Convert.ToHexString(configuredAuth), message, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task DaGuardRefusal_LogsOperationAndDictionaryAttackState()
    {
        using var host = SwtpmHost.StartOrSkip();
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate, [0x11, 0x22, 0x33, 0x44]);
        var mismatched = new TpmNvExtendOptions
        {
            NvIndexOffset = NvOffset,
            NvIndexAuthValueBase64 = Convert.ToBase64String([0x99, 0x88, 0x77, 0x66])
        };
        var recorder = new RecordingLogger();
        var clock = new ManualTimeProvider();
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(mismatched),
            host.CreateDevice,
            recorder,
            clock);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, new byte[] { 1 }, new string('a', 64), ct));

        // The refusal happens after the in-process cooldown, once the guard can measure the
        // risky state again.
        clock.Advance(Tpm2NvExtendRollbackAnchor.AuthorizationFailureCooldown + TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ExtendAsync(ZeroDigest, new byte[] { 1 }, new string('a', 64), ct));

        // The refusal is logged with the operation, the response-code phase and the DA state, so
        // CI logs name the cause instead of a bare offline_revocation_unavailable.
        Assert.Contains(recorder.Messages, static message => message.Contains("dictionary-attack guard refused", StringComparison.Ordinal));
        Assert.Contains(recorder.Messages, static message => message.Contains("Operation=nv_extend", StringComparison.Ordinal));
        Assert.Contains(recorder.Messages, static message => message.Contains("LockoutCounter=1", StringComparison.Ordinal));
    }

    // ---- Process-wide gate (open PR #1015 review finding): serialization across adapter instances
    //      and cancellable acquisition ---------------------------------------------------------------

    [Fact]
    public async Task ConcurrentAuthFailures_AcrossAdapterInstances_CannotEscalateDictionaryAttackCounter()
    {
        using var host = SwtpmHost.StartOrSkip();
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate, [0x11, 0x22, 0x33, 0x44]);
        var mismatched = new TpmNvExtendOptions
        {
            NvIndexOffset = NvOffset,
            NvIndexAuthValueBase64 = Convert.ToBase64String([0x99, 0x88, 0x77, 0x66])
        };
        var ct = TestContext.Current.CancellationToken;
        var data = new byte[] { 4, 5, 6 };
        var impossibleResult = new string('b', 64);

        // A distinct adapter instance per request mirrors the production scoping (one scoped instance per
        // request): only a process-wide gate can keep the DA check and the authorized command of concurrent
        // requests from racing each other.
        var attempts = Enumerable.Range(0, 6)
            .Select(_ => new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(mismatched), host.CreateDevice))
            .Select(anchor => Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
                () => anchor.ExtendAsync(ZeroDigest, data, impossibleResult, ct)))
            .ToArray();
        var failures = await Task.WhenAll(attempts);

        // Exactly ONE real authorization failure happened; every other request was refused BEFORE its
        // authorization could reach the TPM (the state-based DA guard; the cooldown pause belongs to the
        // failing instance only, so these refusals come from measuring the real risky state).
        Assert.Single(failures, failure => failure.InnerException is TpmException);
        Assert.Equal(5, failures.Count(failure =>
            failure.InnerException is TpmDictionaryAttackGuardRefusalException &&
            failure.FailureDetail == "refused_by_dictionary_attack_guard"));

        var da = ReadDaState(host);
        Assert.True(da.LockoutCounter <= 1,
            $"lockoutCounter={da.LockoutCounter}: concurrent requests sent more than one failed authorization");
        if (da.MaxAuthFail > 1)
        {
            Assert.False(da.InLockout);
        }
    }

    [Fact]
    public async Task CancelledWhileWaitingForTheProcessGate_NeverEntersTpmExecution()
    {
        using var host = SwtpmHost.StartOrSkip();
        host.DefineIndex(NvOffset, NvAttr.Extend | NvAttr.Authwrite | NvAttr.Authread | NvAttr.Platformcreate);
        var ct = TestContext.Current.CancellationToken;
        var holderData = new byte[] { 7 };
        var holderExpected = Convert.ToHexString(SHA256.HashData([.. new byte[32], .. holderData])).ToLowerInvariant();

        // The holder blocks inside its device factory — i.e. inside the process-wide gate — so the waiter
        // below is really waiting on the gate, not on TPM I/O.
        using var blocker = new GateBlocker(host.CreateDevice);
        var holder = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), blocker.CreateBlocking);
        var holderTask = holder.ExtendAsync(ZeroDigest, holderData, holderExpected, ct);
        await blocker.WaitStartedAsync();

        var waiterData = new byte[] { 8 };
        var waiterExpected = Convert.ToHexString(SHA256.HashData([.. new byte[32], .. waiterData])).ToLowerInvariant();
        var waiter = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);
        using var cancellation = new CancellationTokenSource();
        var waiterTask = waiter.ExtendAsync(ZeroDigest, waiterData, waiterExpected, cancellation.Token);

        // Let the waiter reach the gate wait, then cancel it while the holder still owns the gate.
        await Task.Delay(300, ct);
        cancellation.Cancel();

        // The cancelled waiter abandons the gate and never runs: OperationCanceledException, not a TPM command.
        var cancelled = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiterTask);
        Assert.Equal(cancellation.Token, cancelled.CancellationToken);

        blocker.Release();
        var holderDigest = await holderTask;

        // The holder's extend is the only durable change: the cancelled waiter's extend never reached the TPM.
        var observer = new Tpm2NvExtendRollbackAnchor(Microsoft.Extensions.Options.Options.Create(Options()), host.CreateDevice);
        Assert.Equal(holderDigest, await observer.ReadDigestAsync(ct));

        var da = ReadDaState(host);
        Assert.Equal(0u, da.LockoutCounter);
    }

    /// <summary>Blocks the first device creation so a test can hold the process-wide TPM gate open.</summary>
    private sealed class GateBlocker(Func<Tpm2Device> inner) : IDisposable
    {
        private readonly SemaphoreSlim _started = new(0, 1);
        private readonly SemaphoreSlim _release = new(0, 1);

        public Tpm2Device CreateBlocking()
        {
            _started.Release();
            if (!_release.Wait(TimeSpan.FromSeconds(30)))
            {
                throw new TimeoutException("the test gate blocker was never released");
            }

            return inner();
        }

        public async Task WaitStartedAsync()
        {
            // WaitAsync(TimeSpan) answers false on timeout; the test must fail (not silently
            // continue) unless the holder really started and owns the gate.
            if (!await _started.WaitAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false))
            {
                throw new TimeoutException("the test gate blocker never started holding the gate");
            }
        }

        public void Release() => _release.Release();

        public void Dispose()
        {
            try
            {
                _release.Release();
            }
            catch (SemaphoreFullException)
            {
                // Already released by the test body.
            }

            _release.Dispose();
            _started.Dispose();
        }
    }

    private static TpmDaState ReadDaState(SwtpmHost host)
    {
        using var device = host.CreateDevice();
        device.Connect();
        using var tpm = new Tpm2(device);
        var permanent = ReadProperty(tpm, Pt.Permanent);
        var counter = ReadProperty(tpm, Pt.LockoutCounter);
        var maxAuthFail = ReadProperty(tpm, Pt.MaxAuthFail);
        var interval = ReadProperty(tpm, Pt.LockoutInterval);
        return new TpmDaState(
            (permanent & TpmFailureDiagnostics.InLockoutBit) != 0,
            counter,
            maxAuthFail,
            interval);
    }

    // DA properties are read through TSS.MSR's own Pt enum helpers, exactly like the anchor does.
    private static uint ReadProperty(Tpm2 tpm, Pt property) => Tpm2.GetProperty(tpm, property);

    /// <summary>Monotonic manual clock so tests can move past the authorization-failure cooldown.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks = TimeSpan.TicksPerDay; // a stable, non-epoch start

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public override DateTimeOffset GetUtcNow() => new(_ticks, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    private sealed class RecordingLogger : ILogger<Tpm2NvExtendRollbackAnchor>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            if (exception is not null)
            {
                Messages.Add(exception.GetType().FullName ?? exception.GetType().Name);
            }
        }
    }

    private sealed class SwtpmHost : IDisposable
    {
        private readonly Process _process;
        private readonly string _stateDir;
        private readonly int _port;

        private SwtpmHost(Process process, string stateDir, int port)
        {
            _process = process;
            _stateDir = stateDir;
            _port = port;
        }

        public static SwtpmHost StartOrSkip()
        {
            var swtpm = FindOnPath("swtpm");
            Assert.SkipWhen(swtpm is null || !OperatingSystem.IsLinux(), "swtpm is not available in PATH (Linux only); swtpm integration tests skipped.");

            var stateDir = Path.Combine(Path.GetTempPath(), "swtpm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stateDir);
            var port = FreePort();
            var ctrl = FreePort();
            var info = new ProcessStartInfo(swtpm!)
            {
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false
            };
            foreach (var arg in new[]
            {
                "socket", "--tpm2", "--tpmstate", $"dir={stateDir}",
                "--server", $"type=tcp,bindaddr=127.0.0.1,port={port}",
                "--ctrl", $"type=tcp,bindaddr=127.0.0.1,port={ctrl}",
                "--flags", "not-need-init"
            })
            {
                info.ArgumentList.Add(arg);
            }

            var process = Process.Start(info) ?? throw new InvalidOperationException("swtpm failed to start.");
            var host = new SwtpmHost(process, stateDir, port);
            try
            {
                host.WaitUntilListening();
                using var device = host.CreateDevice();
                device.Connect();
                using var tpm = new Tpm2(device);
                tpm.Startup(Su.Clear);
                return host;
            }
            catch
            {
                host.Dispose();
                throw;
            }
        }

        public Tpm2Device CreateDevice() => new SocketTpmDevice(_port);

        public void DefineIndex(uint offset, NvAttr attributes) => DefineIndex(offset, attributes, Auth);

        public void DefineIndex(uint offset, NvAttr attributes, byte[] auth)
        {
            using var device = CreateDevice();
            device.Connect();
            using var tpm = new Tpm2(device);
            var handle = TpmHandle.NV(offset);
            tpm.NvDefineSpace(TpmRh.Platform, auth, new NvPublic(handle, TpmAlgId.Sha256, attributes, [], 32));
        }

        private void WaitUntilListening()
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < deadline)
            {
                if (_process.HasExited)
                {
                    throw new InvalidOperationException("swtpm exited early: " + _process.StandardError.ReadToEnd());
                }

                try
                {
                    using var probe = new TcpClient();
                    probe.Connect(IPAddress.Loopback, _port);
                    return;
                }
                catch (SocketException)
                {
                    System.Threading.Thread.Sleep(50);
                }
            }

            throw new TimeoutException("swtpm did not start listening in time.");
        }

        public void Dispose()
        {
            try
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(5000);
                }
            }
            catch (InvalidOperationException)
            {
                // Process already gone.
            }
            finally
            {
                _process.Dispose();
                try
                {
                    Directory.Delete(_stateDir, recursive: true);
                }
                catch (IOException)
                {
                    // Best-effort temp cleanup.
                }
            }
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }

        private static string? FindOnPath(string name)
        {
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator))
            {
                if (dir.Length == 0) continue;
                var candidate = Path.Combine(dir, name);
                if (File.Exists(candidate)) return candidate;
            }

            return null;
        }
    }

    /// <summary>Raw TPM command transport over swtpm's socket server (test-only).</summary>
    private sealed class SocketTpmDevice(int port) : Tpm2Device
    {
        private TcpClient? _client;
        private NetworkStream? _stream;

        public override void Connect()
        {
            _client = new TcpClient();
            _client.Connect(IPAddress.Loopback, port);
            _stream = _client.GetStream();
        }

        public override void DispatchCommand(CommandModifier modifier, byte[] command, out byte[] response)
        {
            var stream = _stream ?? throw new InvalidOperationException("Not connected.");
            stream.Write(command, 0, command.Length);
            var header = new byte[10];
            ReadExactly(stream, header, 0, 10);
            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(2, 4));
            var buffer = new byte[size];
            header.CopyTo(buffer, 0);
            ReadExactly(stream, buffer, 10, size - 10);
            response = buffer;
        }

        private static void ReadExactly(NetworkStream stream, byte[] buffer, int offset, int count) =>
            stream.ReadExactly(buffer, offset, count);

        public override void Close()
        {
            _stream?.Dispose();
            _client?.Dispose();
            _stream = null;
            _client = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) Close();
        }

        public override bool UsesTbs() => false;
        public override bool HasRM() => false;
    }
}