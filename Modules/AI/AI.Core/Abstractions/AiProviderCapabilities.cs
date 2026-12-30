namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>Capabilities an adapter really implements; capabilities never grant host permissions.</summary>
[Flags]
public enum AiProviderCapabilities
{
	None = 0,
	Chat = 1,
	ToolCalling = 2,
	StructuredOutput = 4,
	All = Chat | ToolCalling | StructuredOutput,
}
