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

    private sealed class BoundedDrainTestWriter(Func<ValueTask> onDispose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => onDispose();
    }
}
