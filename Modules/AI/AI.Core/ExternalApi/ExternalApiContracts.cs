using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.ExternalApi;

/// <summary>
/// A request can select only a registered connection and operation. It deliberately has no URL,
/// credential, header or host-context property; destinations and secrets remain server-owned.
/// </summary>
public sealed record ExternalApiRequest(
	string ConnectionId,
	string OperationId,
	string? BodyJson,
	string? CorrelationId,
	TimeSpan? Timeout = null);

/// <summary>Untrusted adapter response. The client validates and projects it before returning a result.</summary>
public sealed record ExternalApiResponse(
	string ConnectionId,
	string OperationId,
	int StatusCode,
	string BodyJson,
	string? CorrelationId);

/// <summary>Validated external response containing only fields declared by the connection registration.</summary>
public sealed record ExternalApiResult(
	string ConnectionId,
	string OperationId,
	int StatusCode,
	IReadOnlyDictionary<string, JsonElement> Values);

/// <summary>Provider-neutral external API adapter contract; implementations perform no open HTTP proxying.</summary>
public interface IExternalApiAdapter
{
	string ConnectionId { get; }

	Task<ExternalApiResponse> SendAsync(
		ExternalApiRequest request,
		CancellationToken cancellationToken = default);
}
