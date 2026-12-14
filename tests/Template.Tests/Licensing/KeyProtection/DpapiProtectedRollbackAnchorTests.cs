using System;
using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing.KeyProtection;
using Xunit;

namespace Template.Tests.Licensing.KeyProtection;

/// <summary>
/// The automatic non-TPM rollback anchor must reproduce the exact NV-Extend chain math of the
/// existing TPM-anchored store, survive service restarts, reject rollback attempts and fail
/// closed on corruption without ever deleting or resetting activation state.
/// </summary>
public sealed class DpapiProtectedRollbackAnchorTests
{
    private sealed class FakeProtector : ILocalKeyProtector
    {
        private static readonly byte[] Magic = [0xFA, 0x12, 0x7C];

        public byte[]? TryProtect(byte[] plaintext)
        {
            var blob = new byte[Magic.Length + plaintext.Length];
            Buffer.BlockCopy(Magic, 0, blob, 0, Magic.Length);
            Buffer.BlockCopy(plaintext, 0, blob, Magic.Length, plaintext.Length);
            return blob;
        }

        public byte[]? TryUnprotect(byte[] ciphertext)
        {
            if (ciphertext.Length <= Magic.Length)
            {
                return null;
            }

            for (var index = 0; index < Magic.Length; index++)
            {
                if (ciphertext[index] != Magic[index])
                {
                    return null;
                }
            }

            var plaintext = new byte[ciphertext.Length - Magic.Length];
            Buffer.BlockCopy(ciphertext, Magic.Length, plaintext, 0, plaintext.Length);
            return plaintext;
        }
    }

    /// <summary>Byte-exact replica of the store's private BuildExtensionData algorithm.</summary>
    private static byte[] BuildExtensionData(long generation, string snapshotDigest)
    {
        var domainSeparator = Encoding.ASCII.GetBytes("FARANOU-OFFLINE-REVOCATION-V1\0");
        Span<byte> generationBytes = stackalloc byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(generationBytes, generation);
        var snapshotBytes = Convert.FromHexString(snapshotDigest);
        var result = new byte[domainSeparator.Length + generationBytes.Length + snapshotBytes.Length];
        Buffer.BlockCopy(domainSeparator, 0, result, 0, domainSeparator.Length);
        generationBytes.CopyTo(result.AsSpan(domainSeparator.Length));
        Buffer.BlockCopy(snapshotBytes, 0, result, domainSeparator.Length + generationBytes.Length, snapshotBytes.Length);
        return result;
    }

    private static (DpapiProtectedRollbackAnchor Anchor, string Directory) CreateAnchor()
    {
        var directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "faranou-anchor-tests", Guid.NewGuid().ToString("N"));
        return (new DpapiProtectedRollbackAnchor(new FakeProtector(), directory), directory);
    }

    private static string Initial => Data.TpmAnchoredOfflineRevocationStateStore.InitialAnchorDigest;

    private static string SnapshotDigest(int seed) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("snapshot-" + seed))).ToLowerInvariant();

    [Fact]
    public async Task FreshInstallation_ReadsTheInitialAnchorDigest()
    {
        var (anchor, directory) = CreateAnchor();
        try
        {
            var digest = await anchor.ReadDigestAsync();
            Assert.Equal(Initial, digest);
            Assert.False(System.IO.File.Exists(System.IO.Path.Combine(directory,
                DpapiProtectedRollbackAnchor.DefaultAnchorFileName)));
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExtendAsync_ReproducesTheTpmNvExtendChainMath_AndPersistsTheDigest()
    {
        var (anchor, directory) = CreateAnchor();
        try
        {
            var snapshot = SnapshotDigest(1);
            var extensionData = BuildExtensionData(generation: 1, snapshot);
            var expected = Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
                Initial, 1, snapshot);

            var actual = await anchor.ExtendAsync(Initial, extensionData, expected);
            Assert.Equal(expected, actual);
            Assert.Equal(expected, await anchor.ReadDigestAsync());
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AnchorState_SurvivesAServiceRestart_WithANewAnchorInstance()
    {
        var (anchor, directory) = CreateAnchor();
        try
        {
            var snapshot = SnapshotDigest(2);
            var extensionData = BuildExtensionData(1, snapshot);
            var expected = Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
                Initial, 1, snapshot);
            await anchor.ExtendAsync(Initial, extensionData, expected);

            var restarted = new DpapiProtectedRollbackAnchor(new FakeProtector(), directory);
            Assert.Equal(expected, await restarted.ReadDigestAsync());

            var nextSnapshot = SnapshotDigest(3);
            var nextExpected = Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
                expected, 2, nextSnapshot);
            await restarted.ExtendAsync(expected, BuildExtensionData(2, nextSnapshot), nextExpected);
            Assert.Equal(nextExpected, await restarted.ReadDigestAsync());
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task RollbackAttempt_IsRejected_AndTheStateStaysIntact()
    {
        var (anchor, directory) = CreateAnchor();
        try
        {
            var snapshot = SnapshotDigest(4);
            var expected = Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
                Initial, 1, snapshot);
            await anchor.ExtendAsync(Initial, BuildExtensionData(1, snapshot), expected);

            await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() =>
                anchor.ExtendAsync(Initial, BuildExtensionData(1, snapshot), expected));
            Assert.Equal(expected, await anchor.ReadDigestAsync());
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task WrongExpectedResultDigest_IsRejected_WithoutTouchingTheState()
    {
        var (anchor, directory) = CreateAnchor();
        try
        {
            var snapshot = SnapshotDigest(5);
            var expected = Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
                Initial, 1, snapshot);
            var wrongExpected = Convert.ToHexString(SHA256.HashData(new byte[] { 9, 9, 9 })).ToLowerInvariant();

            await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() =>
                anchor.ExtendAsync(Initial, BuildExtensionData(1, snapshot), wrongExpected));
            Assert.Equal(Initial, await anchor.ReadDigestAsync());

            var applied = await anchor.ExtendAsync(Initial, BuildExtensionData(1, snapshot), expected);
            Assert.Equal(expected, applied);
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task CorruptOrTamperedState_FailsClosed_AndIsNeverResetAutomatically()
    {
        var (anchor, directory) = CreateAnchor();
        try
        {
            // First anchor correctly, then corrupt the stored blob (simulated tampering).
            var snapshot = SnapshotDigest(6);
            var expected = Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
                Initial, 1, snapshot);
            await anchor.ExtendAsync(Initial, BuildExtensionData(1, snapshot), expected);

            var anchorPath = System.IO.Path.Combine(directory, DpapiProtectedRollbackAnchor.DefaultAnchorFileName);
            var blob = await System.IO.File.ReadAllBytesAsync(anchorPath);
            blob[^1] ^= 0xFF;
            await System.IO.File.WriteAllBytesAsync(anchorPath, blob);

            await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
                () => anchor.ReadDigestAsync());

            // The destructive-reset temptation (delete the file and start over) is exactly what
            // the implementation must never do: the corrupt file stays on disk for forensics.
            Assert.True(System.IO.File.Exists(anchorPath));
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MissingFileWithInitialDatabaseState_IsTheFreshInstallationState()
    {
        // The store compares the anchor digest with the DB row; an initial (all-zero) digest with
        // no row is the documented fresh-install state and must NOT fail closed.
        var (anchor, directory) = CreateAnchor();
        try
        {
            Assert.Equal(Initial, await anchor.ReadDigestAsync());
            var snapshot = SnapshotDigest(7);
            var expected = Data.TpmAnchoredOfflineRevocationStateStore.ComputeExpectedAnchorDigest(
                Initial, 1, snapshot);
            await anchor.ExtendAsync(Initial, BuildExtensionData(1, snapshot), expected);
            Assert.Equal(expected, await anchor.ReadDigestAsync());
        }
        finally
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task StorageDirectoryResolution_PrefersConfigured_ThenDefault()
    {
        // Compare through Path.GetFullPath so the expectation is correct on every platform's
        // drive-root normalization (the implementation itself must stay platform-native).
        Assert.Equal(System.IO.Path.GetFullPath("/configured/dir"),
            DpapiProtectedRollbackAnchor.ResolveStorageDirectory("/configured/dir", "/default/dir"));
        Assert.Equal(System.IO.Path.GetFullPath("/default/dir"),
            DpapiProtectedRollbackAnchor.ResolveStorageDirectory(null, "/default/dir"));
        var fallback = DpapiProtectedRollbackAnchor.ResolveStorageDirectory(null, null);
        Assert.Contains("Faranou", fallback, StringComparison.Ordinal);
        Assert.Contains("KeyProtection", fallback, StringComparison.Ordinal);
        await Task.CompletedTask;
    }
}
