namespace Faranou.Modules.AI.Core.Configuration;

/// <summary>
/// Root options bound by the host from the "Ai" configuration section. No operational secret or
/// provider-specific value is hard-coded in the core.
/// </summary>
public sealed class AiCoreOptions
{
	public const string SectionName = "Ai";

	public List<AiProviderOptions> Providers { get; set; } = [];
	public List<AiExternalApiConnectionOptions> ExternalApiConnections { get; set; } = [];

	public string? DefaultProviderId { get; set; }
	public string? DefaultModelId { get; set; }
	public TimeSpan DefaultProviderTimeout { get; set; } = TimeSpan.FromSeconds(30);
	public TimeSpan ToolTimeout { get; set; } = TimeSpan.FromSeconds(30);

	/// <summary>Maximum number of tool calls accepted in one orchestration turn.</summary>
	public int MaxToolCallBudget { get; set; } = 8;

	/// <summary>Remote provider endpoints must use HTTPS; loopback HTTP is only a development exception.</summary>
	public bool RequireHttpsEndpoints { get; set; } = true;

	public override string ToString() =>
		$"AiCoreOptions(Providers={Providers?.Count ?? 0}, ExternalApiConnections={ExternalApiConnections?.Count ?? 0}, " +
		$"DefaultProviderId={DefaultProviderId ?? "*"}, DefaultModelId={DefaultModelId ?? "*"}, " +
		$"DefaultProviderTimeout={DefaultProviderTimeout}, ToolTimeout={ToolTimeout}, " +
		$"MaxToolCallBudget={MaxToolCallBudget}, RequireHttpsEndpoints={RequireHttpsEndpoints})";
}
