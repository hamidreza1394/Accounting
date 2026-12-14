using Infrastructure.Licensing;
using Xunit;

namespace Template.Tests.Licensing;

public sealed class ActivationChallengeRegistryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
    private const string InstallationId = "FAR-0123456789abcdef0123456789abcdef";
    private const string CallerSid = "S-1-5-21-1000";
    private const string Bundle = "{\"formatVersion\":1,\"opaque\":\"bundle-content\"}";

    [Fact]
    public void Challenge_IsBoundToInstallationBundleCallerAndRequest_AndCanOnlyBeConsumedOnce()
    {
        var registry = new ActivationChallengeRegistry();
        var requestId = Guid.NewGuid();
        Assert.True(registry.TryIssue(requestId, InstallationId, Bundle, CallerSid, Now, out var issued));
        Assert.NotNull(issued);

        Assert.False(registry.TryConsume(Guid.NewGuid(), InstallationId, Bundle, CallerSid, issued!.Token, Now));
        Assert.False(registry.TryConsume(requestId, InstallationId, Bundle + " ", CallerSid, issued.Token, Now));
        Assert.False(registry.TryConsume(requestId, "FAR-another-installation-000000000000", Bundle, CallerSid, issued.Token, Now));
        Assert.False(registry.TryConsume(requestId, InstallationId, Bundle, "S-1-5-21-2000", issued.Token, Now));
        Assert.True(registry.TryConsume(requestId, InstallationId, Bundle, CallerSid, issued.Token, Now));
        Assert.False(registry.TryConsume(requestId, InstallationId, Bundle, CallerSid, issued.Token, Now));
    }

    [Fact]
    public void Challenge_ExpiresAndCannotBeReplayedAfterRegistryRestart()
    {
        var first = new ActivationChallengeRegistry();
        var requestId = Guid.NewGuid();
        Assert.True(first.TryIssue(requestId, InstallationId, Bundle, CallerSid, Now, out var issued));
        Assert.NotNull(issued);

        Assert.False(first.TryConsume(requestId, InstallationId, Bundle, CallerSid, issued!.Token,
            Now.Add(ActivationChallengeRegistry.Lifetime)));
        Assert.False(new ActivationChallengeRegistry().TryConsume(requestId, InstallationId, Bundle, CallerSid, issued.Token, Now));
    }

    [Fact]
    public void DuplicateRequestCannotMintTwoOutstandingChallenges()
    {
        var registry = new ActivationChallengeRegistry();
        var requestId = Guid.NewGuid();
        Assert.True(registry.TryIssue(requestId, InstallationId, Bundle, CallerSid, Now, out _));
        Assert.False(registry.TryIssue(requestId, InstallationId, Bundle, CallerSid, Now, out _));
    }

    [Fact]
    public void ConcurrentConsumesHaveExactlyOneWinner()
    {
        var registry = new ActivationChallengeRegistry();
        var requestId = Guid.NewGuid();
        Assert.True(registry.TryIssue(requestId, InstallationId, Bundle, CallerSid, Now, out var issued));
        Assert.NotNull(issued);
        var successes = 0;
        Parallel.For(0, 32, _ =>
        {
            if (registry.TryConsume(requestId, InstallationId, Bundle, CallerSid, issued!.Token, Now))
                Interlocked.Increment(ref successes);
        });
        Assert.Equal(1, successes);
    }

    [Fact]
    public void OutstandingChallengesAreBounded()
    {
        var registry = new ActivationChallengeRegistry();
        for (var index = 0; index < ActivationChallengeRegistry.MaximumOutstanding; index++)
            Assert.True(registry.TryIssue(Guid.NewGuid(), InstallationId, Bundle, CallerSid, Now, out _));
        Assert.False(registry.TryIssue(Guid.NewGuid(), InstallationId, Bundle, CallerSid, Now, out _));
    }

}
