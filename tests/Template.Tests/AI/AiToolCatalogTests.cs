using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Tools;
using Xunit;

namespace Template.Tests.AI;

public sealed class AiToolCatalogTests
{
	[Fact]
	public async Task Registered_read_tool_executes_with_trusted_host_context()
	{
		var host = new FakeHostConnector();
		var catalog = new AiToolCatalog(host);
		var executor = new FakeToolExecutor();
		catalog.Register(AiTestData.ToolEntry(), executor);

		var result = await catalog.ExecuteAsync(AiTestData.ToolCall());

		Assert.Equal("{\"result\":\"ok\"}", result.OutputJson);
		Assert.Equal(1, executor.CallCount);
		Assert.Single(host.AuthorizationRequests);
		Assert.Equal(AiTestData.Context().CompanyId, host.AuthorizationRequests[0].Context.CompanyId);
	}

	[Fact]
	public async Task Unknown_tool_is_rejected()
	{
		var catalog = new AiToolCatalog(new FakeHostConnector());

		await Assert.ThrowsAsync<AiToolUnknownException>(() => catalog.ExecuteAsync(AiTestData.ToolCall()));
	}

	[Theory]
	[InlineData("{\"query\":\"value\",\"companyId\":\"other\"}")]
	[InlineData("{\"unknown\":\"value\"}")]
	[InlineData("{\"query\":123}")]
	[InlineData("not-json")]
	public async Task Invalid_or_context_carrying_arguments_are_rejected(string arguments)
	{
		var catalog = new AiToolCatalog(new FakeHostConnector());
		var executor = new FakeToolExecutor();
		catalog.Register(AiTestData.ToolEntry(), executor);

		await Assert.ThrowsAsync<AiToolInputInvalidException>(() =>
			catalog.ExecuteAsync(AiTestData.ToolCall(arguments)));
		Assert.Equal(0, executor.CallCount);
	}

	[Fact]
	public async Task Host_authorization_is_checked_at_execution_time()
	{
		var host = new FakeHostConnector { Authorize = false };
		var catalog = new AiToolCatalog(host);
		var executor = new FakeToolExecutor();
		catalog.Register(AiTestData.ToolEntry(), executor);

		await Assert.ThrowsAsync<AiToolNotAuthorizedException>(() => catalog.ExecuteAsync(AiTestData.ToolCall()));
		Assert.Equal(0, executor.CallCount);
	}

	[Fact]
	public async Task Tool_timeout_is_typed()
	{
		var entry = AiTestData.ToolEntry() with { Timeout = TimeSpan.FromMilliseconds(30) };
		var catalog = new AiToolCatalog(new FakeHostConnector(), new AiCoreOptions { ToolTimeout = TimeSpan.FromSeconds(1) });
		var executor = new FakeToolExecutor(handler: async (_, _, cancellationToken) =>
		{
			await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
			return new AiToolResult("test.read", "1.0", "{\"result\":\"ok\"}");
		});
		catalog.Register(entry, executor);

		await Assert.ThrowsAsync<AiToolTimeoutException>(() => catalog.ExecuteAsync(AiTestData.ToolCall()));
	}

	[Fact]
	public async Task Write_tools_are_not_exposed_or_executed_in_phase_one()
	{
		var entry = AiTestData.ToolEntry() with
		{
			SideEffect = AiToolSideEffect.Write,
			ConfirmationPolicy = AiToolConfirmationPolicy.ExplicitConfirmation,
		};
		var catalog = new AiToolCatalog(new FakeHostConnector());
		var executor = new FakeToolExecutor();
		catalog.Register(entry, executor);

		Assert.Empty(catalog.GetProviderDefinitions());
		await Assert.ThrowsAsync<AiToolSideEffectUnsupportedException>(() => catalog.ExecuteAsync(AiTestData.ToolCall()));
		Assert.Equal(0, executor.CallCount);
	}

	[Fact]
	public void R4_tools_cannot_be_registered()
	{
		var catalog = new AiToolCatalog(new FakeHostConnector());
		var entry = AiTestData.ToolEntry() with { RiskClass = AiToolRiskClass.R4 };

		Assert.Throws<AiToolDefinitionInvalidException>(() => catalog.Register(entry, new FakeToolExecutor()));
	}

	[Fact]
	public async Task Malformed_tool_output_is_not_returned()
	{
		var catalog = new AiToolCatalog(new FakeHostConnector());
		var executor = new FakeToolExecutor(handler: (_, _, _) => Task.FromResult(
			new AiToolResult("test.read", "1.0", "not-json")));
		catalog.Register(AiTestData.ToolEntry(), executor);

		await Assert.ThrowsAsync<AiToolExecutionFailedException>(() => catalog.ExecuteAsync(AiTestData.ToolCall()));
	}
}
