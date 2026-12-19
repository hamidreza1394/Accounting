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

    [Fact]
    public async Task ConcurrentCallers_WhileAFailingCommandIsInFlight_DoNotRepeatTheAuthorization()
    {
        // Eight callers race on one anchor while its single TPM conversation fails authorization.
        // The gate is held until the pause is recorded, so exactly ONE device (and one TPM
        // command stream) can exist no matter how the threads interleave.
        var created = 0;
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () => { created++; return new FixedResponseDevice(0x000001A2u); });

        var callerTasks = Enumerable.Range(0, 8)
            .Select(_ => anchor.ReadDigestAsync(TestContext.Current.CancellationToken))
            .ToArray();
        var failures = await Task.WhenAll(callerTasks.Select(async task =>
        {
            try
            {
                await task;
            }
            catch (OfflineRevocationRollbackAnchorUnavailableException failure)
            {
                return failure;
            }

            throw new InvalidOperationException(
                "A concurrent read unexpectedly succeeded while the authorization was failing.");
        }));

        Assert.Equal(1, created);
        var reportedResponseCode = failures.Count(f =>
            f.FailureDetail is not null && f.FailureDetail.StartsWith("tpm_rc=0x000001A2", StringComparison.Ordinal));
        var observedPause = failures.Count(f =>
            f.FailureDetail == "paused_after_tpm_authorization_failure");
        Assert.Equal(1, reportedResponseCode);
        Assert.Equal(7, observedPause);
    }

    [Fact]
    public async Task CallerCancelledWhileWaitingForTheGate_NeverReachesTheDevice_AndTheGateStaysSingleSlot()
    {
        var created = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var anchor = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () => { created++; return new GateBlockingDevice(entered, release); });

        // The first caller occupies the gate inside its first TPM command.
        var inFlight = anchor.ReadDigestAsync(TestContext.Current.CancellationToken);
        Assert.True(entered.Task.Wait(TimeSpan.FromSeconds(15)), "the first caller never reached the TPM device.");

        // The second caller waits on the held gate; cancelling during that wait must abort it
        // before it can reach the device, whatever phase the cancellation lands in.
        using var cancelled = new CancellationTokenSource();
        var waiter = anchor.ReadDigestAsync(cancelled.Token);
        await Task.Delay(50); // typically lets the waiter arrive at the gate; either phase yields the same verdict
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiter);
        Assert.Equal(1, created);

        // Release the first command; its authorization failure is reported and starts the pause.
        release.TrySetResult();
        var failure = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(() => inFlight);
        Assert.StartsWith("tpm_rc=0x000001A2", failure.FailureDetail);

        // A further caller observes the pause instead of repeating the failing authorization.
        var paused = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => anchor.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.Equal("paused_after_tpm_authorization_failure", paused.FailureDetail);
        Assert.Equal(1, created);
    }

    [Fact]
    public async Task AfterARestart_AFreshAnchorIsAllowedOneAttemptAgain()
    {
        // One process: the failing authorization is reported, then repeated calls hit the pause.
        var first = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () => new FixedResponseDevice(0x000001A2u));
        var failure = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => first.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.StartsWith("tpm_rc=0x000001A2", failure.FailureDetail);
        var paused = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => first.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.Equal("paused_after_tpm_authorization_failure", paused.FailureDetail);

        // Restart (fresh process state): the pause is deliberately not persisted, so the fresh
        // anchor attempts again and reaches the TPM exactly once.
        var created = 0;
        var restarted = new Tpm2NvExtendRollbackAnchor(
            Microsoft.Extensions.Options.Options.Create(ConfiguredOptions()),
            () => { created++; return new FixedResponseDevice(0x000001A2u); });
        var afterRestart = await Assert.ThrowsAsync<OfflineRevocationRollbackAnchorUnavailableException>(
            () => restarted.ReadDigestAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, created);
        Assert.StartsWith("tpm_rc=0x000001A2", afterRestart.FailureDetail);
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

    /// <summary>A transport that holds its first command (and with it the TPM gate) until the test releases it.</summary>
    private sealed class GateBlockingDevice(TaskCompletionSource entered, TaskCompletionSource release) : Tpm2Device
    {
        public override void Connect()
        {
        }

        public override void DispatchCommand(CommandModifier modifier, byte[] command, out byte[] response)
        {
            entered.TrySetResult();
            release.Task.Wait(TimeSpan.FromSeconds(15));
            response = new byte[10];
            BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(0, 2), 0x8001); // TPM_ST_NO_SESSIONS
            BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(2, 4), 10);
            BinaryPrimitives.WriteUInt32BigEndian(response.AsSpan(6, 4), 0x000001A2u); // BadAuth with first handle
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
