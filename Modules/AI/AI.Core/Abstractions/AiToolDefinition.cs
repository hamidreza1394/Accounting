namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>
/// The provider-facing projection of a server-registered tool. Authorization metadata is deliberately
/// excluded; the model receives only the code, version, description and generated input schema.
/// </summary>
public sealed record AiToolDefinition(
	string ToolCode,
	string ToolVersion,
	string Description,
	string InputSchemaJson);
