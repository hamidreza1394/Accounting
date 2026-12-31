using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Registry;

/// <summary>Thread-safe, explicitly populated provider registry.</summary>
public interface IAiProviderRegistry
{
	void Register(AiProviderRegistration registration, IAiProvider provider);

	IReadOnlyList<AiProviderRegistration> GetRegistrations();

	bool TryResolve(AiProviderResolutionQuery query, out AiProviderResolution resolution);
}
