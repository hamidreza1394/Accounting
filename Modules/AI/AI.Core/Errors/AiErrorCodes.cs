namespace Faranou.Modules.AI.Core.Errors;

/// <summary>Stable, snake_case error codes shared by the core and its host adapters.</summary>
public static class AiErrorCodes
{
	public const string ProviderNotConfigured = "ai_provider_not_configured";
	public const string ProviderNotFound = "ai_provider_not_found";
	public const string ProviderRegistrationConflict = "ai_provider_registration_conflict";
	public const string ProviderRegistrationInvalid = "ai_provider_registration_invalid";
	public const string ProviderCapabilityUnsupported = "ai_provider_capability_unsupported";
	public const string ProviderRequestInvalid = "ai_provider_request_invalid";
	public const string ProviderResponseInvalid = "ai_provider_response_invalid";
	public const string ProviderTimeout = "ai_provider_timeout";
	public const string ProviderCallFailed = "ai_provider_call_failed";

	public const string ToolUnknown = "ai_tool_unknown";
	public const string ToolDefinitionInvalid = "ai_tool_definition_invalid";
	public const string ToolInputInvalid = "ai_tool_input_invalid";
	public const string ToolNotAuthorized = "ai_tool_not_authorized";
	public const string ToolExecutionFailed = "ai_tool_execution_failed";
	public const string ToolTimeout = "ai_tool_timeout";
	public const string ToolSideEffectUnsupported = "ai_tool_side_effect_unsupported";

	public const string HostContextUnavailable = "ai_host_context_unavailable";
	public const string HostDenied = "ai_host_denied";

	public const string ExternalConnectionNotFound = "ai_external_connection_not_found";
	public const string ExternalRequestInvalid = "ai_external_request_invalid";
	public const string ExternalOperationNotAllowed = "ai_external_operation_not_allowed";
	public const string ExternalResponseInvalid = "ai_external_response_invalid";
	public const string ExternalTimeout = "ai_external_timeout";
	public const string ExternalCallFailed = "ai_external_call_failed";

	public const string ConfigInvalid = "ai_config_invalid";
	public const string OperationCancelled = "ai_operation_cancelled";
	public const string InternalError = "ai_internal_error";
}
