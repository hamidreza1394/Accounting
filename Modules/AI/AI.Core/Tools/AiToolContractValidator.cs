using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Tools;

/// <summary>Validates the mandatory server-owned metadata of a tool registration.</summary>
public static class AiToolContractValidator
{
	public static bool IsValid(AiToolCatalogEntry? entry)
	{
		if (entry is null ||
			!IsIdentifier(entry.ToolCode) || !IsIdentifier(entry.Version) ||
			string.IsNullOrWhiteSpace(entry.Description) ||
			!IsIdentifier(entry.Module) || !IsIdentifier(entry.Resource) ||
			!AiFieldValidator.AreValidDefinitions(entry.InputFields) ||
			!AiFieldValidator.AreValidDefinitions(entry.OutputFields) ||
			entry.RequiredPermissions is null || entry.RequiredPermissions.Count == 0 ||
			entry.RequiredPermissions.Any(string.IsNullOrWhiteSpace) ||
			entry.RequiredPermissions.Distinct(StringComparer.Ordinal).Count() != entry.RequiredPermissions.Count ||
			!Enum.IsDefined(entry.SideEffect) || !Enum.IsDefined(entry.RiskClass) ||
			!Enum.IsDefined(entry.ConfirmationPolicy) || entry.RiskClass == AiToolRiskClass.R4 ||
			(entry.Scope & ~AiToolScope.All) != 0 ||
			(entry.Scope & (AiToolScope.Tenant | AiToolScope.Company)) == 0 ||
			entry.Timeout <= TimeSpan.Zero || entry.Timeout > TimeSpan.FromSeconds(300) ||
			string.IsNullOrWhiteSpace(entry.ConcurrencyControl) || string.IsNullOrWhiteSpace(entry.AuditEvent) ||
			(entry.Compensation is not null && string.IsNullOrWhiteSpace(entry.Compensation)))
		{
			return false;
		}

		// Draft/write/external effects are metadata for a later phase and must never be
		// registered without an explicit confirmation or the host's existing approval flow.
		return entry.SideEffect == AiToolSideEffect.Read ||
			entry.ConfirmationPolicy != AiToolConfirmationPolicy.None;
	}

	private static bool IsIdentifier(string? value) =>
		!string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsWhiteSpace);
}
