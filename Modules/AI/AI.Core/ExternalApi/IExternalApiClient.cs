namespace Faranou.Modules.AI.Core.ExternalApi;

/// <summary>Controlled entry point for registered external API operations.</summary>
public interface IExternalApiClient
{
	Task<ExternalApiResult> SendAsync(
		ExternalApiRequest request,
		CancellationToken cancellationToken = default);
}
