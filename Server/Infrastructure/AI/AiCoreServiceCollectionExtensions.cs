using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.ExternalApi;
using Faranou.Modules.AI.Core.Registry;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Infrastructure.AI;

/// <summary>
/// Minimal host composition for the Phase 1 contracts. Engine/tool/client services are deliberately
/// not registered here: they require a scoped, trusted IHostConnector implementation and explicit
/// adapter/tool registrations, which are outside this phase.
/// </summary>
public static class AiCoreServiceCollectionExtensions
{
	public static IServiceCollection AddFaranouAiCore(
		this IServiceCollection services,
		IConfiguration configuration)
	{
		ArgumentNullException.ThrowIfNull(services);
		ArgumentNullException.ThrowIfNull(configuration);

		services.AddOptions<AiCoreOptions>()
			.Bind(configuration.GetSection(AiCoreOptions.SectionName))
			.ValidateOnStart();
		services.AddSingleton<IValidateOptions<AiCoreOptions>, AiCoreOptionsValidateOptions>();

		services.TryAddSingleton<AiCoreOptions>(serviceProvider =>
			serviceProvider.GetRequiredService<IOptions<AiCoreOptions>>().Value);

		// Providers are registered explicitly by the host; do not capture scoped adapters in a singleton.
		services.TryAddSingleton<IAiProviderRegistry>(_ => new AiProviderRegistry());
		services.TryAddSingleton<IAiProviderResolver>(serviceProvider => new AiProviderResolver(
			serviceProvider.GetRequiredService<IAiProviderRegistry>(),
			serviceProvider.GetRequiredService<AiCoreOptions>()));
		services.TryAddSingleton<IExternalApiConnectionRegistry, ExternalApiConnectionRegistry>();
		return services;
	}

	private sealed class AiCoreOptionsValidateOptions : IValidateOptions<AiCoreOptions>
	{
		public ValidateOptionsResult Validate(string? name, AiCoreOptions options)
		{
			var errors = AiOptionsValidator.Validate(options);
			return errors.Count == 0
				? ValidateOptionsResult.Success
				: ValidateOptionsResult.Fail(string.Join(Environment.NewLine,
					errors.Select(error => $"{error.Property}: {error.Message}")));
		}
	}
}
