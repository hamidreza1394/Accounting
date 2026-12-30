using System.Text.Json;

namespace Faranou.AI.ExternalApis;

/// <summary>
/// Reference to an operation already registered by an administrator. Deliberately contains
/// no URL, host, port, HTTP method, or arbitrary request destination.
/// </summary>
public sealed record RegisteredApiOperation(
    string ConnectionId,
    string OperationId,
    string InputSchemaJson,
    string OutputSchemaJson);

/// <summary>
/// Adapter boundary for administrator-registered API operations only. The Host must resolve
/// the IDs against its trusted registry and enforce destination, TLS, schema, and authorization policy.
/// </summary>
public interface IRegisteredApiAdapter
{
    ValueTask<JsonElement> ExecuteAsync(
        RegisteredApiOperation operation,
        JsonElement input,
        CancellationToken cancellationToken = default);
}
