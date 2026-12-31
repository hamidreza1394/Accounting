namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>
/// The only contract the engine uses to talk to a model. Implementations are adapters owned by a
/// provider/host project; the core never references a vendor SDK. An adapter maps vendor request
/// and response shapes to the neutral contracts and is responsible for its own timeout handling
/// on top of the cancellation token it receives.
/// </summary>
public interface IAiProvider
{
    /// <summary>Stable provider identifier (configuration key, not a vendor SDK name).</summary>
    string ProviderId { get; }

    /// <summary>Model identifier resolved from host configuration.</summary>
    string ModelId { get; }

    /// <summary>Capabilities the adapter really implements.</summary>
    AiProviderCapabilities Capabilities { get; }

    /// <summary>
    /// Sends one request. Expected failures are reported as <see cref="Errors.AiProviderException"/>
    /// with a stable code; caller cancellation propagates as <see cref="OperationCanceledException"/>.
    /// </summary>
    Task<AiProviderResponse> SendAsync(AiProviderRequest request, CancellationToken cancellationToken = default);
}
