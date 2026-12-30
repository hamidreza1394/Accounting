namespace Faranou.Modules.AI.Core.Configuration;

/// <summary>
/// Pure options validation. The host can adapt these errors to IValidateOptions<T>; no configured
/// value is copied into a validation message, and no secret is read or logged here.
/// </summary>
public static class AiOptionsValidator
{
	public static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(300);
	private const int MaxIdentifierLength = 128;

	public static IReadOnlyList<AiOptionsValidationError> Validate(AiCoreOptions? options)
	{
		if (options is null)
		{
			return [new AiOptionsValidationError(string.Empty, "AI options must not be null.")];
		}

		var errors = new List<AiOptionsValidationError>();
		ValidateTimeout(options.DefaultProviderTimeout, nameof(AiCoreOptions.DefaultProviderTimeout), errors);
		ValidateTimeout(options.ToolTimeout, nameof(AiCoreOptions.ToolTimeout), errors);

		if (options.MaxToolCallBudget is < 1 or > 64)
		{
			errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.MaxToolCallBudget),
				"The tool call budget must be between 1 and 64."));
		}

		if (options.Providers is null)
		{
			errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.Providers), "Providers must not be null."));
		}
		else
		{
			ValidateProviders(options, errors);
		}

		if (options.ExternalApiConnections is null)
		{
			errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.ExternalApiConnections),
				"External API connections must not be null."));
		}
		else
		{
			ValidateExternalConnections(options.ExternalApiConnections, errors);
		}

		if (options.Providers is not null)
		{
			ValidateDefaults(options, errors);
		}
		return errors;
	}

	private static void ValidateProviders(AiCoreOptions options, List<AiOptionsValidationError> errors)
	{
		var providerPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var provider in options.Providers)
		{
			if (provider is null)
			{
				errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.Providers), "A provider entry must not be null."));
				continue;
			}

			ValidateIdentifier(provider.ProviderId, nameof(AiProviderOptions.ProviderId), errors);
			ValidateIdentifier(provider.ModelId, nameof(AiProviderOptions.ModelId), errors);
			ValidateCredentialReference(provider.CredentialReference, nameof(AiProviderOptions.CredentialReference), errors);
			ValidateTimeout(provider.Timeout, nameof(AiProviderOptions.Timeout), errors);

			if (provider.MaxOutputTokens is < 1)
			{
				errors.Add(new AiOptionsValidationError(nameof(AiProviderOptions.MaxOutputTokens),
					"MaxOutputTokens must be null (unlimited) or a positive integer."));
			}

			if (!AiEndpointValidator.TryValidateProviderEndpoint(
				provider.BaseUrl, options.RequireHttpsEndpoints, out var endpointError))
			{
				errors.Add(new AiOptionsValidationError(nameof(AiProviderOptions.BaseUrl), endpointError!));
			}

			if (!string.IsNullOrWhiteSpace(provider.ProviderId) && !string.IsNullOrWhiteSpace(provider.ModelId) &&
				!providerPairs.Add(provider.ProviderId + "\n" + provider.ModelId))
			{
				errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.Providers),
					"Provider/model pairs must be unique."));
			}
		}
	}

	private static void ValidateExternalConnections(
		IEnumerable<AiExternalApiConnectionOptions> connections,
		List<AiOptionsValidationError> errors)
	{
		var connectionIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var connection in connections)
		{
			if (connection is null)
			{
				errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.ExternalApiConnections),
					"An external API connection must not be null."));
				continue;
			}

			ValidateIdentifier(connection.ConnectionId, nameof(AiExternalApiConnectionOptions.ConnectionId), errors);
			ValidateIdentifier(connection.ApiVersion, nameof(AiExternalApiConnectionOptions.ApiVersion), errors);
			ValidateCredentialReference(connection.CredentialReference,
				nameof(AiExternalApiConnectionOptions.CredentialReference), errors);
			ValidateTimeout(connection.Timeout, nameof(AiExternalApiConnectionOptions.Timeout), errors);

			if (!AiEndpointValidator.TryValidateExternalEndpoint(connection.BaseUrl, out var endpointError))
			{
				errors.Add(new AiOptionsValidationError(nameof(AiExternalApiConnectionOptions.BaseUrl), endpointError!));
			}

			if (connection.AllowedOperations is null || connection.AllowedOperations.Count == 0 ||
				connection.AllowedOperations.Any(string.IsNullOrWhiteSpace) ||
				connection.AllowedOperations.Distinct(StringComparer.Ordinal).Count() != connection.AllowedOperations.Count)
			{
				errors.Add(new AiOptionsValidationError(nameof(AiExternalApiConnectionOptions.AllowedOperations),
					"AllowedOperations must contain unique, non-empty operation identifiers."));
			}

			if (!string.IsNullOrWhiteSpace(connection.ConnectionId) && !connectionIds.Add(connection.ConnectionId))
			{
				errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.ExternalApiConnections),
					"External API connection identifiers must be unique."));
			}
		}
	}

	private static void ValidateDefaults(AiCoreOptions options, List<AiOptionsValidationError> errors)
	{
		var hasDefaultProvider = !string.IsNullOrWhiteSpace(options.DefaultProviderId);
		var hasDefaultModel = !string.IsNullOrWhiteSpace(options.DefaultModelId);
		if (hasDefaultProvider && !options.Providers.Any(provider => provider is not null &&
			string.Equals(provider.ProviderId, options.DefaultProviderId, StringComparison.OrdinalIgnoreCase)))
		{
			errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.DefaultProviderId),
				"DefaultProviderId must reference a configured provider."));
		}

		if (!hasDefaultModel)
		{
			return;
		}

		var defaultPairExists = options.Providers.Any(provider => provider is not null &&
			string.Equals(provider.ModelId, options.DefaultModelId, StringComparison.OrdinalIgnoreCase) &&
			(!hasDefaultProvider || string.Equals(provider.ProviderId, options.DefaultProviderId,
				StringComparison.OrdinalIgnoreCase)));
		if (!defaultPairExists)
		{
			errors.Add(new AiOptionsValidationError(nameof(AiCoreOptions.DefaultModelId),
				hasDefaultProvider
					? "DefaultModelId must match a model of DefaultProviderId."
					: "DefaultModelId must reference a configured provider model."));
		}
	}

	private static void ValidateIdentifier(
		string? value,
		string property,
		List<AiOptionsValidationError> errors)
	{
		if (string.IsNullOrWhiteSpace(value) || value.Length > MaxIdentifierLength || value.Any(char.IsWhiteSpace))
		{
			errors.Add(new AiOptionsValidationError(property,
				"The identifier is required, at most 128 characters long, and contains no whitespace."));
		}
	}

	private static void ValidateCredentialReference(
		string? value,
		string property,
		List<AiOptionsValidationError> errors)
	{
		if (value is not null && string.IsNullOrWhiteSpace(value))
		{
			errors.Add(new AiOptionsValidationError(property,
				"A credential reference must not be empty; omit it when no credential is used."));
		}
	}

	private static void ValidateTimeout(
		TimeSpan value,
		string property,
		List<AiOptionsValidationError> errors)
	{
		if (value <= TimeSpan.Zero || value > MaxTimeout)
		{
			errors.Add(new AiOptionsValidationError(property,
				"The timeout must be greater than zero and at most 300 seconds."));
		}
	}
}
