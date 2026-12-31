using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Tools;

namespace Faranou.Modules.AI.Core.ExternalApi;

/// <summary>Validates the server-owned connection allowlist and typed mapping metadata.</summary>
public static class ExternalApiContractValidator
{
	public static bool IsValid(ExternalApiConnectionRegistration? registration)
	{
		if (registration is null ||
			!IsIdentifier(registration.ConnectionId) || !IsIdentifier(registration.ApiVersion) ||
			registration.AllowedOperations is null || registration.AllowedOperations.Count == 0 ||
			registration.AllowedOperations.Any(string.IsNullOrWhiteSpace) ||
			registration.AllowedOperations.Distinct(StringComparer.Ordinal).Count() != registration.AllowedOperations.Count ||
			!AiFieldValidator.AreValidDefinitions(registration.RequestFields) ||
			!AiFieldValidator.AreValidDefinitions(registration.ResponseFields) ||
			registration.RequiredPermissions is null || registration.RequiredPermissions.Count == 0 ||
			registration.RequiredPermissions.Any(string.IsNullOrWhiteSpace) ||
			registration.RequiredPermissions.Distinct(StringComparer.Ordinal).Count() != registration.RequiredPermissions.Count ||
			(registration.Scope & ~AiToolScope.All) != 0 ||
			(registration.Scope & (AiToolScope.Tenant | AiToolScope.Company)) == 0 ||
			!Enum.IsDefined(registration.SideEffect) ||
			registration.SideEffect is AiToolSideEffect.Draft or AiToolSideEffect.Write ||
			registration.Timeout <= TimeSpan.Zero || registration.Timeout > TimeSpan.FromSeconds(300))
		{
			return false;
		}

		return true;
	}

	private static bool IsIdentifier(string? value) =>
		!string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsWhiteSpace);
}
