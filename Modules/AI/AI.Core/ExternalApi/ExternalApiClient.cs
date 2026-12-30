using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Host;
using Faranou.Modules.AI.Core.Tools;

namespace Faranou.Modules.AI.Core.ExternalApi;

/// <summary>
/// Executes only registered operations, validates untrusted responses and returns a projected result.
/// There is no network client, URL builder, redirect follower or arbitrary network API in this core.
/// </summary>
public sealed class ExternalApiClient : IExternalApiClient
{
	private readonly IExternalApiConnectionRegistry _registry;
	private readonly IHostConnector _hostConnector;

	public ExternalApiClient(IExternalApiConnectionRegistry registry, IHostConnector hostConnector)
	{
		_registry = registry ?? throw new ArgumentNullException(nameof(registry));
		_hostConnector = hostConnector ?? throw new ArgumentNullException(nameof(hostConnector));
	}

	public async Task<ExternalApiResult> SendAsync(
		ExternalApiRequest request,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (request is null || string.IsNullOrWhiteSpace(request.ConnectionId) ||
			string.IsNullOrWhiteSpace(request.OperationId) ||
			(request.Timeout is not null &&
				(request.Timeout.Value <= TimeSpan.Zero || request.Timeout.Value > TimeSpan.FromSeconds(300))))
		{
			throw new AiExternalRequestInvalidException();
		}

		var registration = _registry.Resolve(request.ConnectionId, request.OperationId, out var adapter);
		var body = request.BodyJson ?? "{}";
		if (!AiFieldValidator.TryValidateObjectJson(body, registration.RequestFields, rejectReservedContextKeys: true))
		{
			throw new AiExternalRequestInvalidException();
		}

		cancellationToken.ThrowIfCancellationRequested();
		var context = await HostConnectorGuard.ResolveContextAsync(_hostConnector, cancellationToken).ConfigureAwait(false);
		if ((registration.Scope & AiToolScope.FiscalPeriod) != 0 && context.FiscalPeriodId is null)
		{
			throw new AiHostContextUnavailableException();
		}
		var authorized = await HostConnectorGuard.AuthorizeAsync(_hostConnector,
			new AiToolAuthorizationRequest(
				context,
				registration.ConnectionId,
				registration.ApiVersion,
				registration.RequiredPermissions,
				registration.SideEffect,
				registration.Scope),
			cancellationToken).ConfigureAwait(false);
		if (!authorized)
		{
			throw new AiHostDeniedException();
		}

		var timeout = request.Timeout is null || request.Timeout.Value > registration.Timeout
			? registration.Timeout
			: request.Timeout.Value;
		using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutSource.CancelAfter(timeout);
		ExternalApiResponse? response = null;
		try
		{
			response = await adapter.SendAsync(request with { Timeout = timeout }, timeoutSource.Token)
				.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
		{
			throw new AiExternalTimeoutException();
		}
		catch (TimeoutException)
		{
			throw new AiExternalTimeoutException();
		}
		catch (AiCoreException)
		{
			throw;
		}
		catch
		{
			throw new AiExternalCallFailedException();
		}

		cancellationToken.ThrowIfCancellationRequested();
		if (timeoutSource.IsCancellationRequested)
		{
			throw new AiExternalTimeoutException();
		}
		return ValidateResponse(request, registration, response);
	}

	private static ExternalApiResult ValidateResponse(
		ExternalApiRequest request,
		ExternalApiConnectionRegistration registration,
		ExternalApiResponse? response)
	{
		if (response is null || response.StatusCode < 200 || response.StatusCode >= 300 ||
			!string.Equals(response.ConnectionId, registration.ConnectionId, StringComparison.OrdinalIgnoreCase) ||
			!string.Equals(response.OperationId, request.OperationId, StringComparison.Ordinal) ||
			!string.Equals(response.CorrelationId, request.CorrelationId, StringComparison.Ordinal) ||
			!AiFieldValidator.TryValidateObjectJson(response.BodyJson, registration.ResponseFields, rejectReservedContextKeys: true))
		{
			throw new AiExternalResponseInvalidException();
		}

		try
		{
			using var document = JsonDocument.Parse(response.BodyJson, new JsonDocumentOptions { MaxDepth = 16 });
			var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
			foreach (var property in document.RootElement.EnumerateObject())
			{
				values.Add(property.Name, property.Value.Clone());
			}
			return new ExternalApiResult(
				registration.ConnectionId, request.OperationId, response.StatusCode, values);
		}
		catch (JsonException)
		{
			throw new AiExternalResponseInvalidException();
		}
	}
}
