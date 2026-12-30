namespace Faranou.Modules.AI.Core.ExternalApi;

/// <summary>Explicit registry of controlled external API connections and adapters.</summary>
public interface IExternalApiConnectionRegistry
{
	void Register(ExternalApiConnectionRegistration registration, IExternalApiAdapter adapter);

	IReadOnlyList<ExternalApiConnectionRegistration> GetRegistrations();

	ExternalApiConnectionRegistration Resolve(
		string connectionId,
		string operationId,
		out IExternalApiAdapter adapter);
}
