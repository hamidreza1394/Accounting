namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>
/// Deterministic validation rules for a field. Rules are data supplied by the trusted host;
/// they are never inferred from model text. <see cref="AllowedValues"/> is ordinal and case-sensitive.
/// </summary>
public sealed record AiFieldRule(
	int? MinLength = null,
	int? MaxLength = null,
	double? Minimum = null,
	double? Maximum = null,
	IReadOnlyList<string>? AllowedValues = null);
