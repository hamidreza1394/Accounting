namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>
/// Provider-neutral request handed to an adapter. It carries no tenant/company/period or
/// permission values: those are resolved by the host connector and never travel through the model.
/// </summary>
public sealed record AiProviderRequest(
    IReadOnlyList<AiChatMessage> Messages,
    IReadOnlyList<AiToolDefinition> Tools,
    double? Temperature,
    int? MaxOutputTokens,
    string? CorrelationId,
    TimeSpan Timeout);
