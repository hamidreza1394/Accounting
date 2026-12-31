namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>Selection criteria for provider resolution. Null/None means not specified.</summary>
public sealed record AiProviderResolutionQuery(
	string? ProviderId = null,
	string? ModelId = null,
	AiProviderCapabilities RequiredCapabilities = AiProviderCapabilities.None);
