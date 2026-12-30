using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Engine;
using Faranou.Modules.AI.Core.Registry;
using Faranou.Modules.AI.Core.Tools;
using Xunit;

namespace Template.Tests.AI;

public sealed class AiEngineTests
{
	[Fact]
	public async Task Fake_provider_returns_a_valid_neutral_response_without_network()
	{
		var provider = new FakeAiProvider();
		var engine = CreateEngine(provider);

		var response = await engine.SendAsync(AiTestData.EngineRequest());

		Assert.Equal("ok", response.Text);
		Assert.Equal(1, provider.CallCount);
	}

	[Fact]
	public async Task Provider_identity_mismatch_is_a_malformed_response()
	{
		var provider = new FakeAiProvider(handler: (_, _) => Task.FromResult(
			AiTestData.ProviderResponse(providerId: "another-provider")));
		var engine = CreateEngine(provider);

		await Assert.ThrowsAsync<AiProviderResponseInvalidException>(() => engine.SendAsync(AiTestData.EngineRequest()));
	}

	[Fact]
	public async Task Malformed_tool_arguments_are_rejected_before_orchestration()
	{
		var provider = new FakeAiProvider(handler: (request, _) => Task.FromResult(
			new AiProviderResponse("fake", "fake-model", null,
				[AiTestData.ToolCall("not-json")], AiFinishReason.ToolCalls, null, request.CorrelationId)));
		var engine = CreateEngine(provider, includeTool: true);

		await Assert.ThrowsAsync<AiProviderResponseInvalidException>(() =>
			engine.SendAsync(AiTestData.EngineRequest(includeTools: true)));
	}

	[Fact]
	public async Task Unsupported_tool_capability_is_not_called()
	{
		var provider = new FakeAiProvider(capabilities: AiProviderCapabilities.Chat);
		var engine = CreateEngine(provider, includeTool: true);

		await Assert.ThrowsAsync<AiProviderCapabilityUnsupportedException>(() =>
			engine.SendAsync(AiTestData.EngineRequest(includeTools: true)));
		Assert.Equal(0, provider.CallCount);
	}

	[Fact]
	public async Task Provider_timeout_is_normalized_and_cancellation_is_observed()
	{
		var provider = new FakeAiProvider(handler: async (_, cancellationToken) =>
		{
			await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			return AiTestData.ProviderResponse();
		});
		var engine = CreateEngine(provider);
		var request = AiTestData.EngineRequest() with { Timeout = TimeSpan.FromMilliseconds(30) };

		await Assert.ThrowsAsync<AiProviderTimeoutException>(() => engine.SendAsync(request));
	}

	[Fact]
	public async Task Caller_cancellation_is_not_converted_to_a_provider_failure()
	{
		using var cancellation = new CancellationTokenSource();
		var provider = new FakeAiProvider(handler: async (_, cancellationToken) =>
		{
			cancellation.Cancel();
			await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			return AiTestData.ProviderResponse();
		});
		var engine = CreateEngine(provider);

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			engine.SendAsync(AiTestData.EngineRequest(), cancellation.Token));
	}

	[Fact]
	public async Task Provider_timeout_is_enforced_when_provider_ignores_cancellation()
	{
		var pending = new TaskCompletionSource<AiProviderResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
		// The cancellation token is deliberately discarded: only the engine's own bounded wait
		// can settle this call, so removing it makes this test hit the deadline below and fail.
		var provider = new FakeAiProvider(handler: (_, _) => pending.Task);
		var engine = CreateEngine(provider, options: new AiCoreOptions
		{
			DefaultProviderTimeout = TimeSpan.FromMilliseconds(50),
		});
		var testDeadline = TimeSpan.FromSeconds(5);

		await Assert.ThrowsAsync<AiProviderTimeoutException>(() =>
			engine.SendAsync(AiTestData.EngineRequest()).WaitAsync(testDeadline));
		Assert.False(pending.Task.IsCompleted);
	}

	[Fact]
	public async Task Caller_cancellation_is_enforced_when_provider_ignores_cancellation()
	{
		var pending = new TaskCompletionSource<AiProviderResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
		var invoked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
		// The cancellation token is deliberately discarded: only the engine's linked-token wait
		// can observe the caller cancelling and settle this call while the provider stays pending.
		var provider = new FakeAiProvider(handler: (_, _) =>
		{
			invoked.TrySetResult(true);
			return pending.Task;
		});
		var engine = CreateEngine(provider);
		using var cancellation = new CancellationTokenSource();
		var testDeadline = TimeSpan.FromSeconds(5);

		var sendTask = engine.SendAsync(AiTestData.EngineRequest(), cancellation.Token);
		await invoked.Task.WaitAsync(testDeadline);
		cancellation.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sendTask.WaitAsync(testDeadline));
		Assert.False(pending.Task.IsCompleted);
	}

	[Fact]
	public async Task Provider_exception_is_normalized_to_a_typed_failure()
	{
		var provider = new FakeAiProvider(handler: (_, _) => Task.FromException<AiProviderResponse>(
			new InvalidOperationException("provider failure")));
		var engine = CreateEngine(provider);

		await Assert.ThrowsAsync<AiProviderCallFailedException>(() => engine.SendAsync(AiTestData.EngineRequest()));
	}

	[Fact]
	public async Task Tool_call_identifier_must_satisfy_the_executor_contract()
	{
		var provider = new FakeAiProvider(handler: (request, _) => Task.FromResult(
			new AiProviderResponse("fake", "fake-model", null,
				[AiTestData.ToolCall() with { CallId = "call 1" }], AiFinishReason.ToolCalls, null,
				request.CorrelationId)));
		var engine = CreateEngine(provider, includeTool: true);

		await Assert.ThrowsAsync<AiProviderResponseInvalidException>(() =>
			engine.SendAsync(AiTestData.EngineRequest(includeTools: true)));
	}

	[Fact]
	public void Normalized_errors_do_not_copy_exception_or_provider_secrets()
	{
		var error = AiErrorNormalizer.Normalize(new InvalidOperationException(
			"https://user:secret@example.invalid key=do-not-leak"));

		Assert.Equal(AiErrorCodes.InternalError, error.Code);
		Assert.DoesNotContain("secret", error.Message, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain("example.invalid", error.Message, StringComparison.OrdinalIgnoreCase);
	}

	private static AiEngine CreateEngine(
		FakeAiProvider provider,
		bool includeTool = false,
		AiCoreOptions? options = null)
	{
		options ??= new AiCoreOptions();
		var registry = new AiProviderRegistry();
		registry.Register(new AiProviderRegistration(provider.ProviderId, provider.ModelId, provider.Capabilities), provider);
		var resolver = new AiProviderResolver(registry, options);
		var host = new FakeHostConnector();
		var catalog = new AiToolCatalog(host);
		if (includeTool)
		{
			catalog.Register(AiTestData.ToolEntry(), new FakeToolExecutor());
		}
		return new AiEngine(resolver, catalog, options);
	}
}
