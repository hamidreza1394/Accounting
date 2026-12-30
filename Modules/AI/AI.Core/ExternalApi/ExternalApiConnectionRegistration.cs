using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.ExternalApi;

/// <summary>
/// Server-owned operation allowlist and typed mapping contract for one registered connection.
/// The destination URL and credential reference live only in secure host options.
/// </summary>
public sealed record ExternalApiConnectionRegistration
{
	public required string ConnectionId { get; init; }
	public required string ApiVersion { get; init; }
	public required IReadOnlyList<string> AllowedOperations { get; init; }
	public required IReadOnlyList<AiFieldDefinition> RequestFields { get; init; }
	public required IReadOnlyList<AiFieldDefinition> ResponseFields { get; init; }
	public required IReadOnlyList<string> RequiredPermissions { get; init; }
	public required AiToolScope Scope { get; init; }
	public AiToolSideEffect SideEffect { get; init; } = AiToolSideEffect.External;
	public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
	public bool Enabled { get; init; } = true;
}
