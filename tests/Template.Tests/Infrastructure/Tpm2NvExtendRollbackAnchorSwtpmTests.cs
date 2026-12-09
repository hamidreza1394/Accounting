using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.Extensions.Options;
using Tpm2Lib;
using Xunit;

namespace Template.Tests.Licensing;

/// <summary>
/// Integration tests of <see cref="Tpm2NvExtendRollbackAnchor"/> against a swtpm TPM 2.0 SIMULATOR over a local socket.
/// This is NOT a hardware TPM and does not exercise the production /dev/tpmrm0 or TBS transports; it validates the
/// anchor's TPM command logic (NV public check, WRITTEN-bit handling, extend/read sequence). Skipped if swtpm is absent.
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

        public void DefineIndex(uint offset, NvAttr attributes)
        {
            using var device = CreateDevice();
            device.Connect();
            using var tpm = new Tpm2(device);
            var handle = TpmHandle.NV(offset);
            tpm.NvDefineSpace(TpmRh.Platform, Auth, new NvPublic(handle, TpmAlgId.Sha256, attributes, [], 32));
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
