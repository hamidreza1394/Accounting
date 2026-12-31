namespace Faranou.Modules.AI.Core.Host;

/// <summary>
/// Trusted, server-resolved work context. This type is not part of a model request or tool arguments.
/// A host connector must populate it from authenticated principal and validated work-context services.
/// </summary>
public sealed record AiHostContext(
	string TenantId,
	string CompanyId,
	string? FiscalPeriodId,
	string UserId,
	IReadOnlyList<string> Permissions,
	bool IsReadOnly);
