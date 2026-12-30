using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.ExternalApi;
using Xunit;

namespace Template.Tests.AI;

public sealed class ExternalApiClientTests
{
	[Fact]
	public async Task Registered_fake_adapter_returns_only_validated_fields()
	{
		var (client, adapter) = CreateClient();

		var result = await client.SendAsync(AiTestData.ExternalRequest());

		Assert.Equal("ok", result.Values["result"].GetString());
		Assert.Equal(1, adapter.CallCount);
	}

	[Fact]
	public async Task Operation_outside_the_allowlist_is_rejected_without_calling_adapter()
	{
		var (client, adapter) = CreateClient();
		var request = AiTestData.ExternalRequest() with { OperationId = "write" };

		await Assert.ThrowsAsync<AiExternalOperationNotAllowedException>(() => client.SendAsync(request));
		Assert.Equal(0, adapter.CallCount);
	}

	[Fact]
	public async Task Malformed_external_response_is_rejected()
	{
		var adapter = new FakeExternalApiAdapter((_, _) => Task.FromResult(
			AiTestData.ExternalResponse() with { BodyJson = "not-json" }));
		var client = CreateClient(adapter).Client;

		await Assert.ThrowsAsync<AiExternalResponseInvalidException>(() =>
			client.SendAsync(AiTestData.ExternalRequest()));
	}

	[Fact]
	public async Task External_adapter_timeout_is_typed()
	{
		var adapter = new FakeExternalApiAdapter(async (_, cancellationToken) =>
		{
			await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			return AiTestData.ExternalResponse();
		});
		var client = CreateClient(adapter).Client;
		var request = AiTestData.ExternalRequest() with { Timeout = TimeSpan.FromMilliseconds(30) };

		await Assert.ThrowsAsync<AiExternalTimeoutException>(() => client.SendAsync(request));
	}

	[Fact]
	public async Task External_adapter_caller_cancellation_is_preserved()
	{
		using var cancellation = new CancellationTokenSource();
		var adapter = new FakeExternalApiAdapter(async (_, cancellationToken) =>
		{
			cancellation.Cancel();
			await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			return AiTestData.ExternalResponse();
		});
		var client = CreateClient(adapter).Client;

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
			client.SendAsync(AiTestData.ExternalRequest(), cancellation.Token));
	}

	[Fact]
	public async Task Fiscal_period_scope_fails_closed_before_the_adapter()
	{
		var adapter = new FakeExternalApiAdapter();
		var registry = new ExternalApiConnectionRegistry();
		registry.Register(AiTestData.ExternalRegistration() with
		{
			Scope = AiToolScope.Company | AiToolScope.FiscalPeriod,
		}, adapter);
		var client = new ExternalApiClient(registry, new FakeHostConnector
		{
			Context = AiTestData.Context() with { FiscalPeriodId = null },
		});

		await Assert.ThrowsAsync<AiHostContextUnavailableException>(() =>
			client.SendAsync(AiTestData.ExternalRequest()));
		Assert.Equal(0, adapter.CallCount);
	}

	[Fact]
	public async Task Adapter_exception_is_normalized_to_a_typed_failure()
	{
		var adapter = new FakeExternalApiAdapter((_, _) => Task.FromException<ExternalApiResponse>(
			new InvalidOperationException("adapter failure")));
		var client = CreateClient(adapter).Client;

		await Assert.ThrowsAsync<AiExternalCallFailedException>(() =>
			client.SendAsync(AiTestData.ExternalRequest()));
	}

	[Fact]
	public async Task Adapter_that_ignores_cancellation_cannot_extend_the_timeout()
	{
		var neverCompletes = new TaskCompletionSource<ExternalApiResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
		var adapter = new FakeExternalApiAdapter((_, _) => neverCompletes.Task);
		var client = CreateClient(adapter).Client;
		var request = AiTestData.ExternalRequest() with { Timeout = TimeSpan.FromMilliseconds(30) };

		await Assert.ThrowsAsync<AiExternalTimeoutException>(() => client.SendAsync(request));
	}

	[Fact]
	public void Registration_allowlist_is_snapshotted()
	{
		var operations = new List<string> { "read" };
		var registration = AiTestData.ExternalRegistration() with { AllowedOperations = operations };
		var registry = new ExternalApiConnectionRegistry();
		registry.Register(registration, new FakeExternalApiAdapter());

		operations.Add("write");

		Assert.Throws<AiExternalOperationNotAllowedException>(() =>
			registry.Resolve("external-test", "write", out _));
		var resolved = registry.Resolve("external-test", "read", out _);
		Assert.Equal(1, resolved.AllowedOperations.Count);
	}

	private static (ExternalApiClient Client, FakeExternalApiAdapter Adapter) CreateClient(
		FakeExternalApiAdapter? adapter = null)
	{
		adapter ??= new FakeExternalApiAdapter();
		var registry = new ExternalApiConnectionRegistry();
		registry.Register(AiTestData.ExternalRegistration(), adapter);
		return (new ExternalApiClient(registry, new FakeHostConnector()), adapter);
	}
}
