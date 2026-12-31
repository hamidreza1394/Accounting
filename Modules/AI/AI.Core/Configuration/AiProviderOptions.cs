namespace Faranou.Modules.AI.Core.Configuration;

/// <summary>
/// Configuration of one provider adapter. <see cref="CredentialReference"/> is an opaque reference
/// to a User Secrets/Secret Store/Environment entry, never the credential value itself.
/// </summary>
public sealed class AiProviderOptions
{
	public string ProviderId { get; set; } = string.Empty;
	public string ModelId { get; set; } = string.Empty;
	public string BaseUrl { get; set; } = string.Empty;
	public string? CredentialReference { get; set; }
	public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
	public int? MaxOutputTokens { get; set; }
	public int Priority { get; set; }
	public bool Enabled { get; set; } = true;

	/// <summary>Redacts the endpoint and credential reference from accidental diagnostics.</summary>
	public override string ToString() =>
		$"AiProviderOptions(ProviderId={ProviderId}, ModelId={ModelId}, BaseUrl=[redacted], " +
		$"CredentialReference=[redacted], Timeout={Timeout}, MaxOutputTokens={MaxOutputTokens?.ToString() ?? "*"}, " +
		$"Priority={Priority}, Enabled={Enabled})";
}
