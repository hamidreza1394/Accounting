using Faranou.Modules.AI.Core.Tools;

namespace Faranou.Modules.AI.Core.Host;

/// <summary>Fail-closed validation for versioned form metadata and authorized current values.</summary>
public static class AiFormContextValidator
{
	public static bool IsValid(AiFormContext? context)
	{
		return context is not null &&
			IsValidIdentifier(context.FormId) && IsValidIdentifier(context.FormVersion) &&
			context.Fields is not null && context.Fields.Count > 0 &&
			AiFieldValidator.AreValidDefinitions(context.Fields) &&
			AiFieldValidator.TryValidateCurrentValues(context.CurrentValues, context.Fields);
	}

	public static bool IsValidIdentifier(string? value) =>
		!string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsWhiteSpace);
}
