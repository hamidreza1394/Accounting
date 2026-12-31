namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>A single provider-neutral chat message. Content is untrusted model or user text.</summary>
public sealed record AiChatMessage(AiMessageRole Role, string Content);
