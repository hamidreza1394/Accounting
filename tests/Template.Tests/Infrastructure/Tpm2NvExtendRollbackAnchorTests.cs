using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Microsoft.Extensions.Options;
using Tpm2Lib;
using Xunit;

namespace Template.Tests.Licensing;

public sealed class Tpm2NvExtendRollbackAnchorTests
{
    [Fact]
    public void Constructor_RejectsMissingNvIndexConfiguration()
    {
        var options = Options.Create(new TpmNvExtendOptions
        {
            NvIndexOffset = 0,
            NvIndexAuthValueBase64 = Convert.ToBase64String([1, 2, 3])
        });

        Assert.Throws<InvalidOperationException>(() => new Tpm2NvExtendRollbackAnchor(options));
    }

    [Fact]
    public void Constructor_RejectsMissingAuthorization()
    {
        var options = Options.Create(new TpmNvExtendOptions
        {
            NvIndexOffset = 0x1234,
            NvIndexAuthValueBase64 = null
        });

        Assert.Throws<InvalidOperationException>(() => new Tpm2NvExtendRollbackAnchor(options));
    }

    [Fact]
    public void Constructor_RejectsInvalidAuthorizationEncoding()
    {
        var options = Options.Create(new TpmNvExtendOptions
        {
            NvIndexOffset = 0x1234,
            NvIndexAuthValueBase64 = "not-base64"
        });

        Assert.Throws<InvalidOperationException>(() => new Tpm2NvExtendRollbackAnchor(options));
    }

    [Fact]
    public void Constructor_RejectsAuthorizationLongerThanSha256Digest()
    {
        var options = Options.Create(new TpmNvExtendOptions
        {
            NvIndexOffset = 0x1234,
            NvIndexAuthValueBase64 = Convert.ToBase64String(new byte[33])
        });

        Assert.Throws<InvalidOperationException>(() => new Tpm2NvExtendRollbackAnchor(options));
    }

    [Fact]
    public void Constructor_RejectsNonLocalLinuxDevicePath()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        var options = Options.Create(new TpmNvExtendOptions
        {
            NvIndexOffset = 0x1234,
            NvIndexAuthValueBase64 = Convert.ToBase64String([1, 2, 3]),
            LinuxDevicePath = "tcp://127.0.0.1:2321"
        });

        Assert.Throws<InvalidOperationException>(() => new Tpm2NvExtendRollbackAnchor(options));
    }

    // ---- Authorization-failure pause (TPM dictionary-attack protection) ------------------------------------

    private static TpmNvExtendOptions ConfiguredOptions() => new()
    {
        NvIndexOffset = 0x1234,
        NvIndexAuthValueBase64 = Convert.ToBase64String([1, 2, 3, 4])
    };

    [Theory]
    [InlineData(0x000001A2u, "BadAuth")]   // TPM_RC_BAD_AUTH with handle 1 at fault
    [InlineData(0x0000098Eu, "AuthFail")]  // TPM_RC_AUTH_FAIL
    [InlineData(0x00000921u, "Lockout")]   // TPM_RC_LOCKOUT
    public async Task AuthorizationFailure_ReportsResponseCode_AndStopsFurtherTpmCommandsUntilTheCooldownEnds(
        uint responseCode,
        string expectedName)
    {
        var created = 0;
        var clock = new ManualTimeProvider(new DateTimeOffset(2026, 12, 19, 10, 0, 0, TimeSpan.Zero));
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () => { created++; return new FixedResponseDevice(responseCode); },
            timeProvider: clock);

        var first = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, created);
        Assert.NotNull(first.FailureDetail);
        Assert.Contains($"tpm_rc=0x{responseCode:X8}", first.FailureDetail);
        Assert.Contains($"code={expectedName}", first.FailureDetail);
        Assert.IsType<TpmException>(first.InnerException);

        // The TPM is not asked again: a repeated wrong authorization would raise the DA counter towards lockout.
        var second = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, created);
        Assert.Equal("paused_after_tpm_authorization_failure", second.FailureDetail);

        // After the cooldown the anchor tries again (and, being fail-closed, still reports the failure).
        clock.Advance(Tpm2NvExtendRollbackAnchor.AuthorizationFailureCooldown + TimeSpan.FromSeconds(1));
        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, created);
    }

    [Fact]
    public async Task NonAuthorizationFailure_ReportsResponseCode_ButDoesNotPauseTheAnchor()
    {
        var created = 0;
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () => { created++; return new FixedResponseDevice(0x00000101u); }, // TPM_RC_FAILURE (TSS.MSR resends on TPM_RC_RETRY itself)
            timeProvider: new ManualTimeProvider(DateTimeOffset.UnixEpoch));

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var failure = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
                () => anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
            Assert.Contains("code=Failure", failure.FailureDetail);
            Assert.Equal(attempt, created);
        }
    }

    [Fact]
    public async Task CancelledCaller_NeverReachesTheTpmDevice()
    {
        var created = 0;
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () => { created++; return new FixedResponseDevice(0x00000101u); },
            timeProvider: new ManualTimeProvider(DateTimeOffset.UnixEpoch));
        using var cancelled = new System.Threading.CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => anchor.ReadDigestAsync(cancelled.Token));
        Assert.Equal(0, created);
    }

    [Fact]
    public async Task Pause_StartsWhenTheFailureIsObserved_NotWhenTheCallBegan()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.UnixEpoch);
        var created = 0;
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () =>
            {
                created++;
                clock.Advance(TimeSpan.FromMinutes(4)); // a slow command that then fails authorization
                return new FixedResponseDevice(0x000001A2u);
            },
            timeProvider: clock);

        await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ReadDigestAsync(TestContext.Current.CancellationToken));

        // 4 minutes after the call began but at the moment of the failure: the pause is still fully ahead.
        clock.Advance(Tpm2NvExtendRollbackAnchor.AuthorizationFailureCooldown - TimeSpan.FromSeconds(1));
        var paused = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.Equal("paused_after_tpm_authorization_failure", paused.FailureDetail);
        Assert.Equal(1, created);
    }

    [Fact]
    public void DescribeFailure_NeverContainsTheAuthorizationValue()
    {
        var detail = Tpm2NvExtendRollbackAnchor.DescribeFailure(new TpmException((TpmRc)0x000001A2u, "bad", null!));
        Assert.DoesNotContain(Convert.ToBase64String([1, 2, 3, 4]), detail);
        Assert.Equal("tpm_rc=0x000001A2 code=BadAuth command=<unknown>", detail);
        Assert.StartsWith("exception=InvalidOperationException hresult=0x",
            Tpm2NvExtendRollbackAnchor.DescribeFailure(new InvalidOperationException()));
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private long _ticks;

        public ManualTimeProvider(DateTimeOffset start)
        {
            _ticks = start.UtcTicks;
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _ticks;

        public override DateTimeOffset GetUtcNow() => new(_ticks, TimeSpan.Zero);

        public void Advance(TimeSpan by) => _ticks += by.Ticks;
    }

    /// <summary>A transport that answers every TPM command with one fixed response code.</summary>
    private sealed class FixedResponseDevice(uint responseCode) : Tpm2Device
    {
        public override void Connect()
        {
        }

        public override void DispatchCommand(CommandModifier modifier, byte[] command, out byte[] response)
        {
            response = new byte[10];
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(0, 2), 0x8001); // TPM_ST_NO_SESSIONS
            BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(2, 4), 10);
            BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(6, 4), responseCode);
        }

        public override void Close()
        {
        }

        protected override void Dispose(bool disposing)
        {
        }

        public override bool UsesTbs() => false;
        public override bool HasRM() => true;
    }
}
