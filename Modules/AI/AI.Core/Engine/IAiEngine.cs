using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Engine;

/// <summary>Provider-independent orchestration boundary for one request.</summary>
public interface IAiEngine
{
	Task<AiProviderResponse> SendAsync(
		AiEngineRequest request,
		CancellationToken cancellationToken = default);
}
