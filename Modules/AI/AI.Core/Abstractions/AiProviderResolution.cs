namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>A resolved provider: its registration metadata plus the live adapter instance.</summary>
public sealed record AiProviderResolution(AiProviderRegistration Registration, IAiProvider Provider);
