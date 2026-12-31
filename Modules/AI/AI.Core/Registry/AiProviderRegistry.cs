using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Errors;

namespace Faranou.Modules.AI.Core.Registry;

/// <summary>
/// Default registry. A provider/model pair is registered once; multiple models of one provider can
/// coexist. All public operations use a lock and return snapshots, so registration cannot race resolution.
/// </summary>
public sealed class AiProviderRegistry : IAiProviderRegistry
{
	private readonly object _sync = new();
	private readonly Dictionary<string, RegisteredProvider> _providers = new(StringComparer.OrdinalIgnoreCase);

	public AiProviderRegistry(IEnumerable<IAiProvider>? providers = null)
	{
		if (providers is null)
		{
			return;
		}

		foreach (var provider in providers)
		{
			ArgumentNullException.ThrowIfNull(provider);
			Register(
				new AiProviderRegistration(provider.ProviderId, provider.ModelId, provider.Capabilities),
				provider);
		}
	}

	public void Register(AiProviderRegistration registration, IAiProvider provider)
	{
		ArgumentNullException.ThrowIfNull(registration);
		ArgumentNullException.ThrowIfNull(provider);

		if (!IsIdentifier(registration.ProviderId) || !IsIdentifier(registration.ModelId) ||
			registration.Capabilities == AiProviderCapabilities.None ||
			(registration.Capabilities & ~AiProviderCapabilities.All) != 0 ||
			provider.Capabilities == AiProviderCapabilities.None ||
			(provider.Capabilities & ~AiProviderCapabilities.All) != 0 ||
			!string.Equals(provider.ProviderId, registration.ProviderId, StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(provider.ModelId, registration.ModelId, StringComparison.OrdinalIgnoreCase) ||
			(provider.Capabilities & registration.Capabilities) != registration.Capabilities)
		{
			throw new AiProviderRegistrationInvalidException();
		}

		var key = Key(registration.ProviderId, registration.ModelId);
		lock (_sync)
		{
			if (_providers.ContainsKey(key))
			{
				throw new AiProviderRegistrationConflictException();
			}

			_providers.Add(key, new RegisteredProvider(registration, provider));
		}
	}

	public IReadOnlyList<AiProviderRegistration> GetRegistrations()
	{
		lock (_sync)
		{
			return _providers.Values
				.Select(item => item.Registration)
				.OrderBy(r => r.ProviderId, StringComparer.OrdinalIgnoreCase)
				.ThenBy(r => r.ModelId, StringComparer.OrdinalIgnoreCase)
				.ToList();
		}
	}

	public bool TryResolve(AiProviderResolutionQuery query, out AiProviderResolution resolution)
	{
		resolution = null!;
		if (query is null)
		{
			return false;
		}

		lock (_sync)
		{
			var match = _providers.Values
				.Where(item => item.Registration.Enabled)
				.Where(item => query.RequiredCapabilities == AiProviderCapabilities.None ||
					(item.Registration.Capabilities & query.RequiredCapabilities) == query.RequiredCapabilities)
				.Where(item => string.IsNullOrWhiteSpace(query.ProviderId) ||
					string.Equals(item.Registration.ProviderId, query.ProviderId, StringComparison.OrdinalIgnoreCase))
				.Where(item => string.IsNullOrWhiteSpace(query.ModelId) ||
					string.Equals(item.Registration.ModelId, query.ModelId, StringComparison.OrdinalIgnoreCase))
				.OrderByDescending(item => item.Registration.Priority)
				.ThenBy(item => item.Registration.ProviderId, StringComparer.OrdinalIgnoreCase)
				.ThenBy(item => item.Registration.ModelId, StringComparer.OrdinalIgnoreCase)
				.FirstOrDefault();

			if (match is null)
			{
				return false;
			}

			resolution = new AiProviderResolution(match.Registration, match.Provider);
			return true;
		}
	}

	private static string Key(string providerId, string modelId) => providerId + "\n" + modelId;

	private static bool IsIdentifier(string? value) =>
		!string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsWhiteSpace);

	private sealed record RegisteredProvider(AiProviderRegistration Registration, IAiProvider Provider);
}
