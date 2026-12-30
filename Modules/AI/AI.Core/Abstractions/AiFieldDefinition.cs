namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>A typed field in a tool schema or a server-owned form metadata contract.</summary>
public sealed record AiFieldDefinition(
	string Name,
	string Title,
	AiFieldType Type,
	bool Required = false,
	IReadOnlyList<AiFieldRule>? Rules = null);
