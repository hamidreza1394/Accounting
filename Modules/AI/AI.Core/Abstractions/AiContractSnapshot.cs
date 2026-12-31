namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>Creates read-only snapshots of trusted registration data before it is retained.</summary>
internal static class AiContractSnapshot
{
	internal static IReadOnlyList<T> List<T>(IEnumerable<T> values) => values.ToList().AsReadOnly();

	internal static IReadOnlyList<AiFieldDefinition> Fields(IReadOnlyList<AiFieldDefinition> fields) =>
		List(fields.Select(field => field with { Rules = Rules(field.Rules) }));

	internal static IReadOnlyList<AiFieldRule>? Rules(IReadOnlyList<AiFieldRule>? rules)
	{
		if (rules is null)
		{
			return null;
		}
		return List(rules.Select(rule => rule with
		{
			AllowedValues = AllowedValues(rule.AllowedValues),
		}));
	}

	private static IReadOnlyList<string>? AllowedValues(IReadOnlyList<string>? values) =>
		values is null ? null : List(values);
}
