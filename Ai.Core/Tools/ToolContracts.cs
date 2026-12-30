using System.Text.Json;
using HostExecutionContext = Faranou.AI.Host.HostExecutionContext;

namespace Faranou.AI.Tools;

public enum AiToolCapability
{
    ReadOnly,
    DraftWrite,
    Commit
}

/// <summary>
/// A tool registered by the host. InputSchemaJson is a JSON Schema document validated
/// by the host before execution; it is not executable code.
/// </summary>
public sealed record AiToolDefinition(
    string ToolId,
    string Description,
    string InputSchemaJson,
    AiToolCapability Capability,
    bool RequiresExplicitUserConfirmation);

public sealed record AiToolResult(
    bool Succeeded,
    JsonElement? Data,
    string? ErrorCode = null);

public interface IAiToolCatalog
{
    ValueTask<IReadOnlyList<AiToolDefinition>> GetAvailableToolsAsync(
        HostExecutionContext context,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Executes a registered tool. Implementations must resolve ToolId from the trusted catalog
/// and re-check permissions/scope at execution time; context is supplied by the Host, not the model.
/// </summary>
public interface IAiToolExecutor
{
    ValueTask<AiToolResult> ExecuteAsync(
        string toolId,
        JsonElement arguments,
        HostExecutionContext context,
        CancellationToken cancellationToken = default);
}
