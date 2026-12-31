namespace Faranou.Modules.AI.Core.Configuration;

/// <summary>
/// Secure configuration of a registered external API connection. The request contract has no URL;
/// this server-owned option is the only source of a destination for a future adapter.
/// </summary>
public sealed class AiExternalApiConnectionOptions
{
	public string ConnectionId { get; set; } = string.Empty;
	public string BaseUrl { get; set; } = string.Empty;
	public string ApiVersion { get; set; } = string.Empty;
	public string? CredentialReference { get; set; }
	public List<string> AllowedOperations { get; set; } = [];
	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
	public bool Enabled { get; set; } = true;

	public override string ToString() =>
		$"AiExternalApiConnectionOptions(ConnectionId={ConnectionId}, ApiVersion={ApiVersion}, " +
		$"BaseUrl=[redacted], CredentialReference=[redacted], AllowedOperations={AllowedOperations?.Count ?? 0}, " +
		$"Timeout={Timeout}, Enabled={Enabled})";
}
