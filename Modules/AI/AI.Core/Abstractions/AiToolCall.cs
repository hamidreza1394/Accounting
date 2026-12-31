namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>
/// A tool call proposed by a model. It contains no host identity, tenant, company, period or
/// permission values. The server resolves and re-checks those values before execution.
/// </summary>
public sealed record AiToolCall(string CallId, string ToolCode, string ToolVersion, string ArgumentsJson);
