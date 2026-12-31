using Faranou.Modules.AI.Core.Host;

namespace Faranou.Modules.AI.Core.Tools;

/// <summary>
/// Contract implemented only by server-registered adapters over official host application services.
/// No SQL, shell, filesystem or arbitrary HTTP executor is part of this contract.
/// </summary>
public interface IAiToolExecutor
{
	string ToolCode { get; }
	string Version { get; }

	Task<AiToolResult> ExecuteAsync(
		AiToolExecutionRequest request,
		AiHostContext context,
		CancellationToken cancellationToken = default);
}
