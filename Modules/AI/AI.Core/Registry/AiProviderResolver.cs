using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.Errors;

namespace Faranou.Modules.AI.Core.Registry;

/// <summary>Default fail-closed resolver. It never creates an adapter or selects an unregistered endpoint.</summary>
public sealed class AiProviderResolver : IAiProviderResolver
{
	private readonly IAiProviderRegistry _registry;
	private readonly AiCoreOptions _options;

	public AiProviderResolver(IAiProviderRegistry registry, AiCoreOptions options)
	{
		_registry = registry ?? throw new ArgumentNullException(nameof(registry));
		_options = options ?? throw new ArgumentNullException(nameof(options));
	}

	public AiProviderResolution Resolve(AiProviderResolutionQuery query)
	{
		ArgumentNullException.ThrowIfNull(query);
		if (_registry.GetRegistrations().Count == 0)
		{
			throw new AiProviderNotConfiguredException();
		}

		var effective = EffectiveQuery(query);
		var candidates = _registry.GetRegistrations()
			.Where(r => r.Enabled)
			.Where(r => string.IsNullOrWhiteSpace(effective.ProviderId) ||
				string.Equals(r.ProviderId, effective.ProviderId, StringComparison.OrdinalIgnoreCase))
			.Where(r => string.IsNullOrWhiteSpace(effective.ModelId) ||
				string.Equals(r.ModelId, effective.ModelId, StringComparison.OrdinalIgnoreCase))
			.ToList();

		if (candidates.Count > 0 && query.RequiredCapabilities != AiProviderCapabilities.None &&
			candidates.All(r => (r.Capabilities & query.RequiredCapabilities) != query.RequiredCapabilities))
		{
			throw new AiProviderCapabilityUnsupportedException();
		}

		if (!_registry.TryResolve(effective, out var resolution))
		{
			throw new AiProviderNotFoundException();
		}

		return resolution;
	}

	public bool TryResolve(AiProviderResolutionQuery query, out AiProviderResolution resolution)
	{
		resolution = null!;
		if (query is null)
		{
			return false;
		}

		return _registry.TryResolve(EffectiveQuery(query), out resolution);
	}

	private AiProviderResolutionQuery EffectiveQuery(AiProviderResolutionQuery query)
	{
		var providerId = string.IsNullOrWhiteSpace(query.ProviderId) ? _options.DefaultProviderId : query.ProviderId;
		var useDefaultModel = string.IsNullOrWhiteSpace(query.ModelId) &&
			(string.IsNullOrWhiteSpace(query.ProviderId) || string.Equals(providerId, _options.DefaultProviderId,
				StringComparison.OrdinalIgnoreCase));
		return new AiProviderResolutionQuery(
			providerId,
			useDefaultModel ? _options.DefaultModelId : query.ModelId,
			query.RequiredCapabilities);
	}
}
