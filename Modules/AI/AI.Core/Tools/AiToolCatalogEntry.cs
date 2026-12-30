using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Tools;

/// <summary>
/// Server-owned tool metadata. Registration supplies policy; it never supplies a user permission.
/// Phase 1 exposes and executes only Read entries, while the other effect values make the future
/// draft/confirmation boundary explicit and fail closed.
/// </summary>
public sealed record AiToolCatalogEntry
{
	public required string ToolCode { get; init; }
	public required string Version { get; init; }
	public required string Description { get; init; }
	public required string Module { get; init; }
	public required string Resource { get; init; }
	public required IReadOnlyList<AiFieldDefinition> InputFields { get; init; }
	public required IReadOnlyList<AiFieldDefinition> OutputFields { get; init; }
	public required IReadOnlyList<string> RequiredPermissions { get; init; }
	public required AiToolScope Scope { get; init; }
	public AiToolSideEffect SideEffect { get; init; } = AiToolSideEffect.Read;
	public AiToolRiskClass RiskClass { get; init; } = AiToolRiskClass.R0;
	public AiToolConfirmationPolicy ConfirmationPolicy { get; init; } = AiToolConfirmationPolicy.None;
	public bool Idempotent { get; init; } = true;
	public string ConcurrencyControl { get; init; } = "none";
	public string AuditEvent { get; init; } = "ai.tool.read";
	public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
	public string? Compensation { get; init; }

	/// <summary>Convenience factory for a read-only contract; tests and host modules use the same shape.</summary>
	public static AiToolCatalogEntry ReadOnly(
		string toolCode,
		string version,
		string description,
		string module,
		string resource,
		IReadOnlyList<AiFieldDefinition> inputFields,
		IReadOnlyList<AiFieldDefinition> outputFields,
		IReadOnlyList<string> requiredPermissions,
		AiToolScope scope = AiToolScope.Company,
		TimeSpan? timeout = null) => new()
		{
			ToolCode = toolCode,
			Version = version,
			Description = description,
			Module = module,
			Resource = resource,
			InputFields = inputFields,
			OutputFields = outputFields,
			RequiredPermissions = requiredPermissions,
			Scope = scope,
			SideEffect = AiToolSideEffect.Read,
			RiskClass = AiToolRiskClass.R0,
			ConfirmationPolicy = AiToolConfirmationPolicy.None,
			Idempotent = true,
			ConcurrencyControl = "none",
			AuditEvent = "ai.tool.read",
			Timeout = timeout ?? TimeSpan.FromSeconds(30),
		};
}
