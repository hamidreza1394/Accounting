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

	private static (ExternalApiClient Client, FakeExternalApiAdapter Adapter) CreateClient(
		FakeExternalApiAdapter? adapter = null)
	{
		adapter ??= new FakeExternalApiAdapter();
		var registry = new ExternalApiConnectionRegistry();
		registry.Register(AiTestData.ExternalRegistration(), adapter);
		return (new ExternalApiClient(registry, new FakeHostConnector()), adapter);
	}
}
