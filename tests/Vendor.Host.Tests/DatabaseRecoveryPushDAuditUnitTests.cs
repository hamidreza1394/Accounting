using Faranou.Vendor.Host.DatabaseRecovery;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Non-SQL unit regression tests for the bounded target audit helper (PR #1028 review follow-up, CodeAnt bounded-cleanup race).
/// Tests in this file are pure non-SQL tests and never call Assert.Skip.
/// </summary>
public sealed class DatabaseRecoveryPushDAuditUnitTests
{
    [Fact]
    public async Task AuditBudget_AppendCompletingAfterBudgetDuringBoundedDrainReturnsCommittedTrue()
    {
        var disposeCalls = 0;
        var targetCommits = 0;
        var writer = new BoundedDrainTestWriter(() =>
        {
            disposeCalls++;
            return ValueTask.CompletedTask;
        });

        // Simulates a slow target commit that finishes ~400ms after the 200ms budget expires
        // (e.g. commit lands while bounded cleanup is underway) rather than never completing.
        async Task SlowAppendAsync(CancellationToken _)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(600), CancellationToken.None).ConfigureAwait(false);
            targetCommits++;
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var committed = await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
            writer,
            SlowAppendAsync,
            TimeSpan.FromMilliseconds(200),
            CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(6)).ConfigureAwait(false);
        sw.Stop();

        Assert.True(committed, "slow-commit");
        Assert.Equal(1, targetCommits);
        Assert.Equal(1, disposeCalls);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), "budget");
    }

    [Fact]
    public async Task AuditBudget_TokenHonoringSlowCommitIsNotCancelledOrRolledBackAndWriterDisposedAfterCommit()
    {
        var budget = TimeSpan.FromMilliseconds(200);
        var appendInFlight = 0;
        var targetCommits = 0;
        var rollbacks = 0;
        var tokenCancelSignals = 0;
        var disposeCalls = 0;
        var disposedDuringAppend = 0;

        var writer = new BoundedDrainTestWriter(() =>
        {
            disposeCalls++;
            if (Volatile.Read(ref appendInFlight) > 0)
            {
                disposedDuringAppend++;
            }

            return ValueTask.CompletedTask;
        });

        // Token-honoring in-flight commit (like VendorAuditWriter CommitAsync(token)): completes ~350ms AFTER budget.
        // On the buggy budgetCts.Cancel()-before-drain code this token is cancelled at 200ms and rolls back.
        async Task TokenHonoringSlowCommitAsync(CancellationToken token)
        {
            Volatile.Write(ref appendInFlight, 1);
            token.Register(() => Interlocked.Increment(ref tokenCancelSignals));
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(550), token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                Interlocked.Increment(ref targetCommits);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref rollbacks);
                throw;
            }
            finally
            {
                Volatile.Write(ref appendInFlight, 0);
            }
        }

        var committed = false;
        Exception? caught = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            committed = await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
                writer,
                TokenHonoringSlowCommitAsync,
                budget,
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        sw.Stop();

        Assert.Equal(0, rollbacks);
        Assert.Equal(0, tokenCancelSignals);
        Assert.Equal(1, targetCommits);
        Assert.True(caught is null, caught?.GetType().FullName ?? "expected no exception");
        Assert.True(committed);
        Assert.Equal(0, disposedDuringAppend);
        Assert.Equal(1, disposeCalls);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AuditBudget_ExternalCallerCancellationStillCancelsAppendTokenAndPropagatesOperationCanceled()
    {
        var tokenCancels = 0;
        var disposeCalls = 0;
        var appendStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = new BoundedDrainTestWriter(() =>
        {
            disposeCalls++;
            return ValueTask.CompletedTask;
        });

        async Task AppendAsync(CancellationToken token)
        {
            token.Register(() => Interlocked.Increment(ref tokenCancels));
            appendStarted.TrySetResult(true);
            await Task.Delay(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
        }

        using var callerCts = new CancellationTokenSource();
        var committed = false;
        Exception? caught = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var runTask = RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
                writer,
                AppendAsync,
                TimeSpan.FromSeconds(30),
                callerCts.Token);
            await appendStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromMilliseconds(50)).ConfigureAwait(false);
            callerCts.Cancel();
            committed = await runTask.WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        sw.Stop();

        Assert.True(caught is OperationCanceledException, caught?.GetType().FullName ?? "expected OperationCanceledException");
        Assert.True(tokenCancels >= 1);
        Assert.False(committed);
        Assert.Equal(1, disposeCalls);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AuditBudget_TokenIgnoringHungAppendAndHangingDisposeShareBoundedPostBudgetWindow()
    {
        var disposeCalls = 0;
        var neverAppend = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var neverDispose = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var writer = new BoundedDrainTestWriter(() =>
        {
            disposeCalls++;
            return new ValueTask(neverDispose.Task);
        });

        Exception? caught = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
                writer,
                _ => neverAppend.Task,
                TimeSpan.FromMilliseconds(400),
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        sw.Stop();

        Assert.True(caught is TimeoutException, caught?.GetType().FullName ?? "expected TimeoutException");
        Assert.Equal(1, disposeCalls);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4));
    }

    [Fact]
    public async Task AuditBudget_AppendFailingAfterBudgetIsNotCancelledByBudgetAndNeverReportedCommitted()
    {
        var tokenCancelledAtEnd = 1;
        var reachedFaultPoint = 0;
        var disposeCalls = 0;
        var writer = new BoundedDrainTestWriter(() =>
        {
            disposeCalls++;
            return ValueTask.CompletedTask;
        });

        async Task FaultingLateAppendAsync(CancellationToken token)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(400), token).ConfigureAwait(false);
                Interlocked.Increment(ref reachedFaultPoint);
                throw new InvalidOperationException("simulated-late-audit-failure");
            }
            finally
            {
                tokenCancelledAtEnd = token.IsCancellationRequested ? 1 : 0;
            }
        }

        Exception? caught = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await RecoveryAuditRecorder.RunTargetAuditWithBoundedCleanupAsync(
                writer,
                FaultingLateAppendAsync,
                TimeSpan.FromMilliseconds(150),
                CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            caught = exception;
        }

        sw.Stop();

        Assert.Equal(0, tokenCancelledAtEnd);
        Assert.Equal(1, reachedFaultPoint);
        Assert.True(caught is not null);
        Assert.Equal(1, disposeCalls);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
    }

    private sealed class BoundedDrainTestWriter(Func<ValueTask> onDispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => onDispose();
    }
}
