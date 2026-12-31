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

	[Fact]
	public async Task Fiscal_period_scope_fails_closed_before_authorization()
	{
		var host = new FakeHostConnector
		{
			Context = AiTestData.Context() with { FiscalPeriodId = null },
		};
		var catalog = new AiToolCatalog(host);
		var executor = new FakeToolExecutor();
		catalog.Register(AiTestData.ToolEntry() with
		{
			Scope = AiToolScope.Company | AiToolScope.FiscalPeriod,
		}, executor);

		await Assert.ThrowsAsync<AiHostContextUnavailableException>(() =>
			catalog.ExecuteAsync(AiTestData.ToolCall()));
		Assert.Empty(host.AuthorizationRequests);
		Assert.Equal(0, executor.CallCount);
	}

	[Fact]
	public async Task Registration_schema_and_permissions_are_snapshotted()
	{
		var inputFields = new List<AiFieldDefinition>
		{
			new("query", "Query", AiFieldType.String, true),
		};
		var permissions = new List<string> { "test.read" };
		var entry = AiTestData.ToolEntry() with
		{
			InputFields = inputFields,
			RequiredPermissions = permissions,
		};
		var host = new FakeHostConnector();
		var catalog = new AiToolCatalog(host);
		catalog.Register(entry, new FakeToolExecutor());

		inputFields.Clear();
		permissions.Clear();

		var definition = Assert.Single(catalog.GetProviderDefinitions());
		Assert.Contains("query", definition.InputSchemaJson, StringComparison.Ordinal);
		await catalog.ExecuteAsync(AiTestData.ToolCall());
		Assert.Contains("test.read", host.AuthorizationRequests[0].RequiredPermissions);
	}

	[Fact]
	public async Task Executor_that_ignores_cancellation_cannot_extend_the_timeout()
	{
		var entry = AiTestData.ToolEntry() with { Timeout = TimeSpan.FromMilliseconds(30) };
		var catalog = new AiToolCatalog(new FakeHostConnector(),
			new AiCoreOptions { ToolTimeout = TimeSpan.FromSeconds(1) });
		var neverCompletes = new TaskCompletionSource<AiToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
		var executor = new FakeToolExecutor(handler: (_, _, _) => neverCompletes.Task);
		catalog.Register(entry, executor);

		await Assert.ThrowsAsync<AiToolTimeoutException>(() => catalog.ExecuteAsync(AiTestData.ToolCall()));
	}
}
