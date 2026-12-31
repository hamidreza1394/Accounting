namespace Faranou.Modules.AI.Core.Errors;

/// <summary>A normalised, safe error: a stable code, a fixed message and a retry decision.</summary>
public sealed record AiNormalizedError(string Code, string Message, bool IsRetryable);
