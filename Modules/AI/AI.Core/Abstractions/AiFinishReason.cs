namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>Why the provider stopped producing output. Adapters normalise vendor values to these.</summary>
public enum AiFinishReason
{
    Stop = 0,
    ToolCalls = 1,
    Length = 2,
    ContentFiltered = 3,
}
