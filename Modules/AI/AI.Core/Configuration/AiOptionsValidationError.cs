namespace Faranou.Modules.AI.Core.Configuration;

/// <summary>One configuration validation failure: the offending property and a safe message.</summary>
public sealed record AiOptionsValidationError(string Property, string Message);
