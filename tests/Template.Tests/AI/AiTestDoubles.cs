using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.ExternalApi;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Engine;
using Faranou.Modules.AI.Core.Host;
using Faranou.Modules.AI.Core.Tools;

namespace Template.Tests.AI;

internal static class AiTestData
{
	internal const string CorrelationId = "0123456789abcdef0123456789abcdef";

	internal static AiHostContext Context() => new(
		"tenant-test", "company-test", "period-test", "user-test", ["test.read"], false);

	internal static AiToolCatalogEntry ToolEntry() => AiToolCatalogEntry.ReadOnly(
		"test.read", "1.0", "Read a test value", "Test", "TestResource",
		[
			new AiFieldDefinition("query", "Query", AiFieldType.String, true,
				[new AiFieldRule(MaxLength: 20)]),
		],
		[new AiFieldDefinition("result", "Result", AiFieldType.String, true)],
		["test.read"]);

	internal static AiToolCall ToolCall(string argumentsJson = "{\"query\":\"value\"}") =>
		new("call-1", "test.read", "1.0", argumentsJson);

	internal static AiEngineRequest EngineRequest(bool includeTools = false) => new(
		new AiProviderResolutionQuery("fake"),
		[new AiChatMessage(AiMessageRole.User, "hello")],
		CorrelationId: CorrelationId,
		IncludeTools: includeTools);

	internal static AiProviderResponse ProviderResponse(
		string providerId = "fake",
		string modelId = "fake-model",
		string? correlationId = CorrelationId,
		string text = "ok") => new(
		providerId, modelId, text, Array.Empty<AiToolCall>(), AiFinishReason.Stop, null, correlationId);

	internal static ExternalApiConnectionRegistration ExternalRegistration() => new()
	{
		ConnectionId = "external-test",
		ApiVersion = "v1",
		AllowedOperations = ["read"],
		RequestFields = [],
		ResponseFields = [new AiFieldDefinition("result", "Result", AiFieldType.String, true)],
		RequiredPermissions = ["test.read"],
		Scope = AiToolScope.Company,
		SideEffect = AiToolSideEffect.Read,
		Timeout = TimeSpan.FromSeconds(1),
	};

	internal static ExternalApiRequest ExternalRequest() => new(
		"external-test", "read", "{}", CorrelationId);

	internal static ExternalApiResponse ExternalResponse(string? correlationId = CorrelationId) => new(
		"external-test", "read", 200, "{\"result\":\"ok\"}", correlationId);

	internal static JsonElement Json(string json)
	{
		using var document = JsonDocument.Parse(json);
		return document.RootElement.Clone();
	}
}

internal sealed class FakeAiProvider : IAiProvider
{
	private readonly Func<AiProviderRequest, CancellationToken, Task<AiProviderResponse>> _handler;

	internal FakeAiProvider(
		string providerId = "fake",
		string modelId = "fake-model",
		AiProviderCapabilities capabilities = AiProviderCapabilities.Chat | AiProviderCapabilities.ToolCalling,
		Func<AiProviderRequest, CancellationToken, Task<AiProviderResponse>>? handler = null)
	{
		ProviderId = providerId;
		ModelId = modelId;
		Capabilities = capabilities;
		_handler = handler ?? ((request, _) => Task.FromResult(AiTestData.ProviderResponse(
			providerId, modelId, request.CorrelationId)));
	}

	public string ProviderId { get; }
	public string ModelId { get; }
	public AiProviderCapabilities Capabilities { get; }
	public int CallCount { get; private set; }

	public Task<AiProviderResponse> SendAsync(
		AiProviderRequest request,
		CancellationToken cancellationToken = default)
	{
		CallCount++;
		return _handler(request, cancellationToken);
	}
}

internal sealed class FakeHostConnector : IHostConnector
{
	internal AiHostContext Context { get; set; } = AiTestData.Context();
	internal AiFormContext? FormContext { get; set; }
	internal Exception? ContextError { get; set; }
	internal bool Authorize { get; set; } = true;
	internal List<AiToolAuthorizationRequest> AuthorizationRequests { get; } = [];

	public Task<AiHostContext> GetContextAsync(CancellationToken cancellationToken = default)
	{
		if (ContextError is not null)
		{
			throw ContextError;
		}
		cancellationToken.ThrowIfCancellationRequested();
		return Task.FromResult(Context);
	}

	public Task<bool> IsToolAuthorizedAsync(
		AiToolAuthorizationRequest request,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		AuthorizationRequests.Add(request);
		return Task.FromResult(Authorize);
	}

	public Task<AiFormContext> GetFormContextAsync(
		string formId,
		string formVersion,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (FormContext is null)
		{
			throw new AiHostContextUnavailableException();
		}
		return Task.FromResult(FormContext);
	}
}

internal sealed class FakeToolExecutor : IAiToolExecutor
{
	private readonly Func<AiToolExecutionRequest, AiHostContext, CancellationToken, Task<AiToolResult>> _handler;

	internal FakeToolExecutor(
		string toolCode = "test.read",
		string version = "1.0",
		Func<AiToolExecutionRequest, AiHostContext, CancellationToken, Task<AiToolResult>>? handler = null)
	{
		ToolCode = toolCode;
		Version = version;
		_handler = handler ?? ((request, _, _) => Task.FromResult(new AiToolResult(
			request.ToolCode, request.ToolVersion, "{\"result\":\"ok\"}")));
	}

	public string ToolCode { get; }
	public string Version { get; }
	public int CallCount { get; private set; }

	public Task<AiToolResult> ExecuteAsync(
		AiToolExecutionRequest request,
		AiHostContext context,
		CancellationToken cancellationToken = default)
	{
		CallCount++;
		return _handler(request, context, cancellationToken);
	}
}

internal sealed class FakeExternalApiAdapter : IExternalApiAdapter
{
	private readonly Func<ExternalApiRequest, CancellationToken, Task<ExternalApiResponse>> _handler;

	internal FakeExternalApiAdapter(
		Func<ExternalApiRequest, CancellationToken, Task<ExternalApiResponse>>? handler = null)
	{
		_handler = handler ?? ((request, _) => Task.FromResult(AiTestData.ExternalResponse(request.CorrelationId)));
	}

	public string ConnectionId => "external-test";
	public int CallCount { get; private set; }

	public Task<ExternalApiResponse> SendAsync(
		ExternalApiRequest request,
		CancellationToken cancellationToken = default)
	{
		CallCount++;
		return _handler(request, cancellationToken);
	}
}
