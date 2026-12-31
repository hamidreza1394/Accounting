using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Tools;

namespace Faranou.Modules.AI.Core.Engine;

/// <summary>Validates the neutral response envelope before it leaves the engine.</summary>
public static class AiProviderResponseValidator
{
	private const int MaxTextChars = 64 * 1024;

	public static AiProviderResponse Validate(
		AiProviderResponse? response,
		AiProviderRegistration registration,
		AiEngineRequest request,
		IAiToolCatalog toolCatalog,
		int maxToolCalls)
	{
		if (maxToolCalls < 1 || response is null || registration is null || request is null ||
			!string.Equals(response.ProviderId, registration.ProviderId, StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(response.ModelId, registration.ModelId, StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(response.CorrelationId, request.CorrelationId, StringComparison.Ordinal) ||
			!Enum.IsDefined(response.FinishReason) || response.ToolCalls is null ||
			(response.Text is not null && response.Text.Length > MaxTextChars) ||
			!IsValidUsage(response.Usage) || response.ToolCalls.Count > maxToolCalls)
		{
			throw new AiProviderResponseInvalidException();
		}

		var hasToolCalls = response.ToolCalls.Count > 0;
		if ((!request.IncludeTools && hasToolCalls) ||
			(response.FinishReason == AiFinishReason.ToolCalls) != hasToolCalls ||
			(response.FinishReason == AiFinishReason.Stop && !hasToolCalls && string.IsNullOrWhiteSpace(response.Text)) ||
			(hasToolCalls && (registration.Capabilities & AiProviderCapabilities.ToolCalling) == 0))
		{
			throw new AiProviderResponseInvalidException();
		}

		IReadOnlyList<AiToolDefinition> registeredTools = request.IncludeTools
			? toolCatalog.GetProviderDefinitions()
			: Array.Empty<AiToolDefinition>();
		var callIds = new HashSet<string>(StringComparer.Ordinal);
		foreach (var call in response.ToolCalls)
		{
			if (call is null || !IsIdentifier(call.CallId) || !callIds.Add(call.CallId) ||
				!IsIdentifier(call.ToolCode) || !IsIdentifier(call.ToolVersion) ||
				!AiFieldValidator.IsJsonObject(call.ArgumentsJson) ||
				!registeredTools.Any(tool => string.Equals(tool.ToolCode, call.ToolCode, StringComparison.Ordinal) &&
					string.Equals(tool.ToolVersion, call.ToolVersion, StringComparison.Ordinal)))
			{
				throw new AiProviderResponseInvalidException();
			}
		}

		return response;
	}

	private static bool IsIdentifier(string? value) =>
		!string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsWhiteSpace);

	private static bool IsValidUsage(AiUsage? usage)
	{
		if (usage is null)
		{
			return true;
		}

		return usage.PromptTokens >= 0 && usage.CompletionTokens >= 0 && usage.TotalTokens >= 0 &&
			(long)usage.PromptTokens + usage.CompletionTokens == usage.TotalTokens;
	}
}
