namespace Faranou.Modules.AI.Core.Tools;

/// <summary>A validated result from a registered tool executor.</summary>
public sealed record AiToolResult(
	string ToolCode,
	string ToolVersion,
	string OutputJson,
	bool RequiresConfirmation = false);
