using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Registry;

/// <summary>Selects a registered provider and applies host-configured defaults.</summary>
public interface IAiProviderResolver
{
	AiProviderResolution Resolve(AiProviderResolutionQuery query);

	bool TryResolve(AiProviderResolutionQuery query, out AiProviderResolution resolution);
}
