using System.Collections.Frozen;

namespace Faranou.AI.Providers;

/// <summary>Capabilities an AI provider may advertise and an operation may require.</summary>
public enum AiCapability
{
    TextGeneration,
    StructuredOutput,
    ToolCalling,
    Streaming,
    SpeechToText,
    TextToSpeech
}

/// <summary>Stable, provider-neutral description of a registered provider.</summary>
public sealed record AiProviderDescriptor(
    string ProviderId,
    string DisplayName,
    IReadOnlySet<AiCapability> Capabilities);

public enum AiMessageRole
{
    System,
    User,
    Assistant,
    Tool
}

/// <summary>A provider-neutral conversation message. Content is untrusted model input/output.</summary>
public sealed record AiMessage(AiMessageRole Role, string Content, string? Name = null);

/// <summary>One inference request without vendor-specific SDK types or endpoint information.</summary>
public sealed record AiProviderRequest(
    IReadOnlyList<AiMessage> Messages,
    IReadOnlySet<AiCapability> RequiredCapabilities,
    string CorrelationId,
    int? MaxOutputTokens = null);

public sealed record AiTokenUsage(int InputTokens, int OutputTokens);

public sealed record AiProviderResponse(
    string Content,
    string? FinishReason = null,
    AiTokenUsage? Usage = null);

public enum AiErrorCode
{
    ProviderUnavailable,
    UnsupportedCapability,
    Timeout,
    Cancelled,
    InvalidRequest,
    InvalidResponse,
    RateLimited,
    ExternalServiceFailure
}

/// <summary>Safe, normalized failure metadata. Never store provider secrets or raw credentials here.</summary>
public sealed record AiFailure(AiErrorCode Code, bool IsRetryable, string SafeMessage);

/// <summary>A provider failure normalized into the shared AI contract.</summary>
public sealed class AiProviderException : Exception
{
    public AiFailure Failure { get; }

    public AiProviderException(AiFailure failure)
        : base(GetSafeMessage(failure))
    {
        Failure = failure;
    }

    private static string GetSafeMessage(AiFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        if (string.IsNullOrWhiteSpace(failure.SafeMessage))
            throw new ArgumentException("A safe provider failure message is required.", nameof(failure));

        return failure.SafeMessage;
    }
}

/// <summary>
/// Provider boundary. Implementations must honor cancellation, validate external responses,
/// and throw <see cref="AiProviderException"/> for normalized provider failures.
/// </summary>
public interface IAiProvider
{
    AiProviderDescriptor Descriptor { get; }

    ValueTask<AiProviderResponse> GenerateAsync(
        AiProviderRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>Resolves only providers registered by trusted application composition.</summary>
public sealed class AiProviderRegistry
{
    private readonly IReadOnlyDictionary<string, RegisteredProvider> _providers;

    public AiProviderRegistry(IEnumerable<IAiProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        var registered = new Dictionary<string, RegisteredProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            var descriptor = provider.Descriptor
                ?? throw new ArgumentException("A provider descriptor is required.", nameof(providers));

            if (string.IsNullOrWhiteSpace(descriptor.ProviderId))
                throw new ArgumentException("A provider ID is required.", nameof(providers));

            if (string.IsNullOrWhiteSpace(descriptor.DisplayName))
                throw new ArgumentException("A provider display name is required.", nameof(providers));

            if (descriptor.Capabilities is null)
                throw new ArgumentException("Provider capabilities are required.", nameof(providers));

            var descriptorSnapshot = descriptor with
            {
                Capabilities = descriptor.Capabilities.ToFrozenSet()
            };

            if (!registered.TryAdd(
                    descriptorSnapshot.ProviderId,
                    new RegisteredProvider(provider, descriptorSnapshot)))
            {
                throw new ArgumentException(
                    $"Duplicate AI provider ID: {descriptorSnapshot.ProviderId}.",
                    nameof(providers));
            }
        }

        _providers = registered;
    }

    public bool TryResolve(
        string providerId,
        IReadOnlySet<AiCapability>? requiredCapabilities,
        out IAiProvider? provider)
    {
        provider = null;

        if (string.IsNullOrWhiteSpace(providerId) ||
            !_providers.TryGetValue(providerId, out var candidate))
            return false;

        if (requiredCapabilities is not null &&
            !requiredCapabilities.IsSubsetOf(candidate.Descriptor.Capabilities))
            return false;

        provider = candidate.Provider;
        return true;
    }

    public IReadOnlyCollection<AiProviderDescriptor> GetRegisteredProviders() =>
        _providers.Values.Select(provider => provider.Descriptor).ToArray();

    private sealed record RegisteredProvider(
        IAiProvider Provider,
        AiProviderDescriptor Descriptor);
}
