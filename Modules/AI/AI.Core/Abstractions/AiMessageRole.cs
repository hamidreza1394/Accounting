namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>Role of a single chat message. Provider-neutral; adapters map it to vendor roles.</summary>
public enum AiMessageRole
{
    System = 0,
    User = 1,
    Assistant = 2,
    Tool = 3,
}
