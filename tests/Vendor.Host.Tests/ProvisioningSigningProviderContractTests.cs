using System.Text;
using Faranou.Vendor.Host.Signing;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class ProvisioningSigningProviderContractTests
{
    [Fact]
    public async Task DefaultProviderFailsClosedWithoutSigningMaterial()
    {
        var provider = new UnavailableProvisioningSigningProvider();

        var result = await provider.SignAsync(Encoding.UTF8.GetBytes("{\"schemaVersion\":1}"));

        Assert.False(result.Succeeded);
        Assert.Equal("signing_provider_unavailable", result.ErrorCode);
        Assert.Null(result.KeyId);
        Assert.Null(result.Algorithm);
        Assert.Empty(result.Signature.ToArray());
    }

    [Fact]
    public async Task DefaultProviderHonorsCancellation()
    {
        var provider = new UnavailableProvisioningSigningProvider();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAsync<OperationCanceledException>(async () =>
            await provider.SignAsync(Encoding.UTF8.GetBytes("{}"), cancellation.Token));
    }

    [Fact]
    public async Task SignerTimeoutCancelsProviderAndFailsClosed()
    {
        var provider = new BlockingProvider();

        var result = await ProvisioningSigningExecution.SignWithTimeoutAsync(
            provider, Encoding.UTF8.GetBytes("{}"),
            TimeSpan.FromMilliseconds(250));

        Assert.False(result.Succeeded);
        Assert.Equal("signing_provider_unavailable", result.ErrorCode);

        // Contract: the provider MUST observe the linked cancellation. The signal is awaited
        // (not polled) with a generous bound; the failure message carries diagnostics so a
        // recurrence under load identifies whether the provider ever started.
        var completed = await Task.WhenAny(provider.CancellationObservedTask, Task.Delay(TimeSpan.FromSeconds(30)));
        Assert.True(
            ReferenceEquals(completed, provider.CancellationObservedTask),
            $"Provider did not observe cancellation within 30s (providerStarted={provider.Started}).");
    }

    [Fact]
    public async Task CallerCancellationIsNotConvertedToSignerUnavailable()
    {
        var provider = new BlockingProvider();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await ProvisioningSigningExecution.SignWithTimeoutAsync(
                provider, Encoding.UTF8.GetBytes("{}"), TimeSpan.FromSeconds(2), cancellation.Token));
    }

    [Fact]
    public async Task InvalidTimeoutIsRejected()
    {
        var provider = new UnavailableProvisioningSigningProvider();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () =>
            await ProvisioningSigningExecution.SignWithTimeoutAsync(
                provider, Encoding.UTF8.GetBytes("{}"), TimeSpan.Zero));
    }

    private sealed class BlockingProvider : IProvisioningSigningProvider
    {
        private readonly TaskCompletionSource _observed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _started;

        public bool Started => Volatile.Read(ref _started) == 1;

        public Task CancellationObservedTask => _observed.Task;

        public async ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload,
            CancellationToken cancellationToken = default)
        {
            Volatile.Write(ref _started, 1);
            // Observation is recorded both by the registration callback and by the awaited
            // operation itself, so disposing the registration cannot lose the signal.
            using var registration = cancellationToken.Register(() => _observed.TrySetResult());
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                _observed.TrySetResult();
                throw;
            }

            return LicenseSigningResult.Unavailable();
        }
    }
}
