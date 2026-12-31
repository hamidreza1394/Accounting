using System.Text.Json;
using Faranou.AI;
using Faranou.AI.ExternalApis;
using Faranou.AI.Forms;
using HostExecutionContext = Faranou.AI.Host.HostExecutionContext;
using IHostContextConnector = Faranou.AI.Host.IHostContextConnector;
using Faranou.AI.Providers;
using Faranou.AI.Tools;
using Xunit;

namespace Ai.Core.Tests;

public sealed class AiCoreContractTests
{
    [Fact]
    public void Registry_resolves_only_registered_provider_with_all_required_capabilities()
    {
        var provider = new FakeProvider(
            "local-test",
            new HashSet<AiCapability> { AiCapability.TextGeneration, AiCapability.StructuredOutput });
        var registry = new AiProviderRegistry([provider]);

        Assert.True(registry.TryResolve(
            "LOCAL-TEST",
            new HashSet<AiCapability> { AiCapability.TextGeneration },
            out var resolved));
        Assert.Same(provider, resolved);

        Assert.False(registry.TryResolve(
            "local-test",
            new HashSet<AiCapability> { AiCapability.SpeechToText },
            out _));
        Assert.False(registry.TryResolve("unregistered", null, out _));
    }

    [Fact]
    public void Registry_rejects_duplicate_provider_ids_case_insensitively()
    {
        var first = new FakeProvider("provider-a", new HashSet<AiCapability> { AiCapability.TextGeneration });
        var second = new FakeProvider("PROVIDER-A", new HashSet<AiCapability> { AiCapability.TextGeneration });

        Assert.Throws<ArgumentException>(() => new AiProviderRegistry([first, second]));
    }

    [Fact]
    public async Task Provider_receives_cancellation_token_and_stops_cancelled_request()
    {
        var provider = new FakeProvider("fake", new HashSet<AiCapability> { AiCapability.TextGeneration });
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await provider.GenerateAsync(
                new AiProviderRequest(
                    [new AiMessage(AiMessageRole.User, "test")],
                    new HashSet<AiCapability> { AiCapability.TextGeneration },
                    "correlation-1"),
                cancellation.Token));

        Assert.Equal(cancellation.Token, provider.LastCancellationToken);
    }

    [Fact]
    public async Task Host_connector_returns_server_resolved_scope_without_model_supplied_scope()
    {
        var expected = new HostExecutionContext(
            "tenant-1",
            "company-2",
            "period-3",
            "user-4",
            new HashSet<string>(StringComparer.Ordinal) { "inventory.read" });
        var connector = new FakeHostConnector(expected);

        var actual = await connector.GetCurrentContextAsync();

        Assert.Equal(expected, actual);
        Assert.Contains("inventory.read", actual.PermissionCodes);
    }

    [Fact]
    public void Host_context_validation_rejects_missing_identity_and_inconsistent_scope()
    {
        var permissions = new HashSet<string>(StringComparer.Ordinal) { "inventory.read" };

        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateHostExecutionContext(
            new HostExecutionContext("", "company-1", "period-1", "user-1", permissions)));
        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateHostExecutionContext(
            new HostExecutionContext("tenant-1", "company-1", "period-1", " ", permissions)));
        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateHostExecutionContext(
            new HostExecutionContext("tenant-1", null, "period-1", "user-1", permissions)));
        Assert.Throws<ArgumentNullException>(() => AiContractValidation.ValidateHostExecutionContext(
            new HostExecutionContext("tenant-1", "company-1", null, "user-1", null!)));
        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateHostExecutionContext(
            new HostExecutionContext("tenant-1", "company-1", null, "user-1",
                new HashSet<string>(StringComparer.Ordinal) { " " })));
    }

    [Fact]
    public async Task Provider_exposes_normalized_typed_failures_and_preserves_cancellation()
    {
        var failure = new AiFailure(AiErrorCode.RateLimited, true, "Provider rate limit reached.");
        var provider = new FakeProvider(
            "fake",
            new HashSet<AiCapability> { AiCapability.TextGeneration },
            failure);

        var exception = await Assert.ThrowsAsync<AiProviderException>(async () =>
            await provider.GenerateAsync(
                new AiProviderRequest(
                    [new AiMessage(AiMessageRole.User, "test")],
                    new HashSet<AiCapability> { AiCapability.TextGeneration },
                    "correlation-2")));

        Assert.Equal(failure, exception.Failure);
        Assert.Equal(AiErrorCode.RateLimited, exception.Failure.Code);
        Assert.True(exception.Failure.IsRetryable);
    }

    [Fact]
    public void Form_context_can_describe_current_values_constraints_and_read_only_state()
    {
        var context = new FormContext(
            "inventory.product",
            2,
            "product-123",
            false,
            [
                new FormFieldContext(
                    "code", "کد کالا", "string", true, true, "P-100",
                    Array.Empty<string>(), ["unique"]),
                new FormFieldContext(
                    "unit", "واحد", "choice", true, false, "piece",
                    ["piece", "box"], ["required"])
            ]);

        Assert.Equal(2, context.SchemaVersion);
        Assert.True(context.Fields[0].IsReadOnly);
        Assert.Equal("P-100", context.Fields[0].CurrentValue);
        Assert.Contains("box", context.Fields[1].AllowedValues);
    }

    [Fact]
    public async Task Registered_api_adapter_receives_only_registered_operation_reference()
    {
        using var document = JsonDocument.Parse("""{"sku":"P-100"}""");
        var operation = new RegisteredApiOperation(
            "warehouse-sync",
            "lookup-item",
            """{"type":"object","required":["sku"]}""",
            """{"type":"object"}""");
        var adapter = new FakeRegisteredApiAdapter();

        var result = await adapter.ExecuteAsync(operation, document.RootElement);

        Assert.Equal("warehouse-sync", adapter.LastOperation?.ConnectionId);
        Assert.Equal("lookup-item", adapter.LastOperation?.OperationId);
        Assert.Equal("P-100", adapter.LastInput.GetProperty("sku").GetString());
        Assert.Equal("EXT-100", result.GetProperty("externalCode").GetString());
        Assert.DoesNotContain(
            typeof(RegisteredApiOperation).GetProperties(),
            property => property.Name.Contains("Url", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Contains("Host", StringComparison.OrdinalIgnoreCase) ||
                        property.Name.Contains("Endpoint", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Registered_api_adapter_honors_cancellation()
    {
        using var document = JsonDocument.Parse("{}");
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var adapter = new FakeRegisteredApiAdapter();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await adapter.ExecuteAsync(
                new RegisteredApiOperation("registered", "operation", "{}", "{}"),
                document.RootElement,
                cancellation.Token));
    }

    [Fact]
    public void Form_context_validation_rejects_duplicate_field_ids_and_invalid_choice_values()
    {
        var duplicateFields = new FormContext(
            "sales.invoice",
            1,
            null,
            false,
            [
                new FormFieldContext("customer", "مشتری", "choice", true, false, "C-1", ["C-1"], []),
                new FormFieldContext("customer", "مشتری دوم", "choice", true, false, "C-1", ["C-1"], [])
            ]);

        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateFormContext(duplicateFields));

        var invalidChoice = duplicateFields with
        {
            Fields =
            [
                new FormFieldContext("customer", "مشتری", "choice", true, false, "C-2", ["C-1"], [])
            ]
        };
        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateFormContext(invalidChoice));
    }

    [Fact]
    public void Form_context_validation_rejects_null_or_blank_list_entries()
    {
        var nullAllowedValue = new FormContext(
            "inventory.product", 1, null, false,
            [
                new FormFieldContext(
                    "unit", "واحد", "choice", true, false, null,
                    new string[] { null! }, [])
            ]);
        var blankValidationRule = new FormContext(
            "inventory.product", 1, null, false,
            [
                new FormFieldContext(
                    "unit", "واحد", "choice", true, false, null,
                    ["piece"], [" "])
            ]);

        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateFormContext(nullAllowedValue));
        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateFormContext(blankValidationRule));
    }

    [Fact]
    public void Provider_registry_uses_immutable_capability_snapshot_from_registration()
    {
        var capabilities = new HashSet<AiCapability> { AiCapability.TextGeneration };
        var provider = new FakeProvider("mutable", capabilities);
        var registry = new AiProviderRegistry([provider]);

        capabilities.Add(AiCapability.SpeechToText);

        Assert.False(registry.TryResolve(
            "mutable",
            new HashSet<AiCapability> { AiCapability.SpeechToText },
            out _));
        Assert.DoesNotContain(
            AiCapability.SpeechToText,
            registry.GetRegisteredProviders().Single().Capabilities);
    }

    [Fact]
    public void Commit_tool_must_require_explicit_user_confirmation()
    {
        var tool = new AiToolDefinition(
            "invoice.commit",
            "ثبت نهایی فاکتور",
            """{"type":"object"}""",
            AiToolCapability.Commit,
            false);

        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateToolDefinition(tool));
    }

    [Fact]
    public void Registered_api_operation_rejects_invalid_schema_documents()
    {
        var operation = new RegisteredApiOperation(
            "registered-connection",
            "lookup",
            "not-json",
            """{"type":"object"}""");

        Assert.Throws<ArgumentException>(() => AiContractValidation.ValidateRegisteredApiOperation(operation));
    }

    private sealed class FakeProvider(
        string providerId,
        IReadOnlySet<AiCapability> capabilities,
        AiFailure? failure = null) : IAiProvider
    {
        public CancellationToken LastCancellationToken { get; private set; }

        public AiProviderDescriptor Descriptor { get; } =
            new(providerId, "Deterministic fake", capabilities);

        public ValueTask<AiProviderResponse> GenerateAsync(
            AiProviderRequest request,
            CancellationToken cancellationToken = default)
        {
            LastCancellationToken = cancellationToken;
            cancellationToken.ThrowIfCancellationRequested();
            if (failure is not null)
                throw new AiProviderException(failure);

            return ValueTask.FromResult(new AiProviderResponse("fake-response"));
        }
    }

    private sealed class FakeHostConnector(HostExecutionContext context) : IHostContextConnector
    {
        public ValueTask<HostExecutionContext> GetCurrentContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(context);
        }
    }

    private sealed class FakeRegisteredApiAdapter : IRegisteredApiAdapter
    {
        public RegisteredApiOperation? LastOperation { get; private set; }
        public JsonElement LastInput { get; private set; }

        public ValueTask<JsonElement> ExecuteAsync(
            RegisteredApiOperation operation,
            JsonElement input,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            LastOperation = operation;
            LastInput = input.Clone();
            using var response = JsonDocument.Parse("""{"externalCode":"EXT-100"}""");
            return ValueTask.FromResult(response.RootElement.Clone());
        }
    }
}
