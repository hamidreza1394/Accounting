namespace Faranou.Modules.AI.Core.Errors;

/// <summary>One fixed outward meaning per stable error code.</summary>
public sealed record AiErrorCatalogEntry(string Code, string Message, bool IsRetryable);

public static class AiErrorCatalog
{
	private static readonly IReadOnlyDictionary<string, AiErrorCatalogEntry> Entries =
		new Dictionary<string, AiErrorCatalogEntry>(StringComparer.Ordinal)
		{
			[AiErrorCodes.ProviderNotConfigured] = new(AiErrorCodes.ProviderNotConfigured,
				"No AI provider is registered.", false),
			[AiErrorCodes.ProviderNotFound] = new(AiErrorCodes.ProviderNotFound,
				"The requested AI provider or model is not registered.", false),
			[AiErrorCodes.ProviderRegistrationConflict] = new(AiErrorCodes.ProviderRegistrationConflict,
				"An AI provider with the same identifier is already registered.", false),
			[AiErrorCodes.ProviderRegistrationInvalid] = new(AiErrorCodes.ProviderRegistrationInvalid,
				"The AI provider registration is not valid.", false),
			[AiErrorCodes.ProviderCapabilityUnsupported] = new(AiErrorCodes.ProviderCapabilityUnsupported,
				"The selected AI provider does not support the required capability.", false),
			[AiErrorCodes.ProviderRequestInvalid] = new(AiErrorCodes.ProviderRequestInvalid,
				"The AI request is not valid.", false),
			[AiErrorCodes.ProviderResponseInvalid] = new(AiErrorCodes.ProviderResponseInvalid,
				"The AI provider returned a malformed response.", false),
			[AiErrorCodes.ProviderTimeout] = new(AiErrorCodes.ProviderTimeout,
				"The AI provider did not answer within the configured timeout.", true),
			[AiErrorCodes.ProviderCallFailed] = new(AiErrorCodes.ProviderCallFailed,
				"The AI provider call failed.", true),
			[AiErrorCodes.ToolUnknown] = new(AiErrorCodes.ToolUnknown,
				"The requested tool is not registered.", false),
			[AiErrorCodes.ToolDefinitionInvalid] = new(AiErrorCodes.ToolDefinitionInvalid,
				"The tool definition is not valid.", false),
			[AiErrorCodes.ToolInputInvalid] = new(AiErrorCodes.ToolInputInvalid,
				"The tool arguments do not match the registered tool schema.", false),
			[AiErrorCodes.ToolNotAuthorized] = new(AiErrorCodes.ToolNotAuthorized,
				"The host did not authorize this tool for the current context.", false),
			[AiErrorCodes.ToolExecutionFailed] = new(AiErrorCodes.ToolExecutionFailed,
				"The tool execution failed.", true),
			[AiErrorCodes.ToolTimeout] = new(AiErrorCodes.ToolTimeout,
				"The tool did not finish within its configured timeout.", true),
			[AiErrorCodes.ToolSideEffectUnsupported] = new(AiErrorCodes.ToolSideEffectUnsupported,
				"This tool effect is not enabled in Phase 1.", false),
			[AiErrorCodes.HostContextUnavailable] = new(AiErrorCodes.HostContextUnavailable,
				"The host could not resolve a trusted user or work context.", false),
			[AiErrorCodes.HostDenied] = new(AiErrorCodes.HostDenied,
				"The host refused the operation.", false),
			[AiErrorCodes.ExternalConnectionNotFound] = new(AiErrorCodes.ExternalConnectionNotFound,
				"The requested external API connection is not registered.", false),
			[AiErrorCodes.ExternalRequestInvalid] = new(AiErrorCodes.ExternalRequestInvalid,
				"The external API request is not valid.", false),
			[AiErrorCodes.ExternalOperationNotAllowed] = new(AiErrorCodes.ExternalOperationNotAllowed,
				"The requested external API operation is not allowed.", false),
			[AiErrorCodes.ExternalResponseInvalid] = new(AiErrorCodes.ExternalResponseInvalid,
				"The external API returned a malformed response.", false),
			[AiErrorCodes.ExternalTimeout] = new(AiErrorCodes.ExternalTimeout,
				"The external API did not answer within the configured timeout.", true),
			[AiErrorCodes.ExternalCallFailed] = new(AiErrorCodes.ExternalCallFailed,
				"The external API call failed.", true),
			[AiErrorCodes.ConfigInvalid] = new(AiErrorCodes.ConfigInvalid,
				"The AI configuration is not valid.", false),
			[AiErrorCodes.OperationCancelled] = new(AiErrorCodes.OperationCancelled,
				"The operation was cancelled.", false),
			[AiErrorCodes.InternalError] = new(AiErrorCodes.InternalError,
				"An unexpected internal error occurred.", false),
		};

	public static bool TryGet(string? code, out AiErrorCatalogEntry entry)
	{
		entry = null!;
		return code is not null && Entries.TryGetValue(code, out entry);
	}

	public static AiErrorCatalogEntry Get(string? code)
	{
		if (code is null)
		{
			return Entries[AiErrorCodes.InternalError];
		}
		return Entries.TryGetValue(code, out var entry) ? entry : Entries[AiErrorCodes.InternalError];
	}
}
