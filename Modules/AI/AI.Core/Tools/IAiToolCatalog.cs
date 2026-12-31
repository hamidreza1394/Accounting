using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Tools;

/// <summary>Server-controlled tool catalog and execution boundary.</summary>
public interface IAiToolCatalog
{
	/// <summary>Returns only explicitly registered read-only tools for a provider request.</summary>
	IReadOnlyList<AiToolDefinition> GetProviderDefinitions();

	/// <summary>Validates, authorizes and executes one model-proposed tool call.</summary>
	Task<AiToolResult> ExecuteAsync(AiToolCall call, CancellationToken cancellationToken = default);
}
