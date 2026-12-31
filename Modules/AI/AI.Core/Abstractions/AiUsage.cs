namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>Token usage reported by a provider, when the provider reports it.</summary>
public sealed record AiUsage(int PromptTokens, int CompletionTokens, int TotalTokens);
