using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Engine;

/// <summary>
/// Server-created orchestration request. Tool definitions are obtained from the registered catalog,
/// not accepted from the model; host identity and scope are never part of this request.
/// </summary>
public sealed record AiEngineRequest(
	AiProviderResolutionQuery Provider,
	IReadOnlyList<AiChatMessage> Messages,
	double? Temperature = null,
	int? MaxOutputTokens = null,
	string? CorrelationId = null,
	TimeSpan? Timeout = null,
	bool IncludeTools = false);
