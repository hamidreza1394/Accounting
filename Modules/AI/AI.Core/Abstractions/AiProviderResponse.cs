namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>
/// Provider-neutral response returned by an adapter after shape validation. Adapters must never
/// return raw vendor payloads; they map to this type and drop unknown fields.
/// </summary>
public sealed record AiProviderResponse(
    string ProviderId,
    string ModelId,
    string? Text,
    IReadOnlyList<AiToolCall> ToolCalls,
    AiFinishReason FinishReason,
    AiUsage? Usage,
    string? CorrelationId);
