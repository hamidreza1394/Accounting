namespace Faranou.Modules.AI.Core.Tools;

/// <summary>
/// Arguments for a registered executor. Host context is passed separately by the catalog and is
/// deliberately absent here, so model arguments cannot carry TenantId/CompanyId/permissions.
/// </summary>
public sealed record AiToolExecutionRequest(
	string CallId,
	string ToolCode,
	string ToolVersion,
	string ArgumentsJson,
	string? CorrelationId);
