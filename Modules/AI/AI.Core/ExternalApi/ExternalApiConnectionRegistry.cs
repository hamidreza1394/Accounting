using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Errors;

namespace Faranou.Modules.AI.Core.ExternalApi;

/// <summary>Thread-safe registry; no method accepts a destination URL.</summary>
public sealed class ExternalApiConnectionRegistry : IExternalApiConnectionRegistry
{
	private readonly object _sync = new();
	private readonly Dictionary<string, RegisteredConnection> _connections = new(StringComparer.OrdinalIgnoreCase);

	public void Register(ExternalApiConnectionRegistration registration, IExternalApiAdapter adapter)
	{
		ArgumentNullException.ThrowIfNull(registration);
		ArgumentNullException.ThrowIfNull(adapter);
		if (!ExternalApiContractValidator.IsValid(registration) ||
			!string.Equals(registration.ConnectionId, adapter.ConnectionId, StringComparison.OrdinalIgnoreCase))
		{
			throw new AiExternalRequestInvalidException();
		}

		lock (_sync)
		{
			if (_connections.ContainsKey(registration.ConnectionId))
			{
				throw new AiExternalRequestInvalidException();
			}
			_connections.Add(registration.ConnectionId, new RegisteredConnection(Snapshot(registration), adapter));
		}
	}

	public IReadOnlyList<ExternalApiConnectionRegistration> GetRegistrations()
	{
		lock (_sync)
		{
			return _connections.Values.Select(item => item.Registration)
				.OrderBy(item => item.ConnectionId, StringComparer.OrdinalIgnoreCase).ToList();
		}
	}

	public ExternalApiConnectionRegistration Resolve(
		string connectionId,
		string operationId,
		out IExternalApiAdapter adapter)
	{
		adapter = null!;
		if (string.IsNullOrWhiteSpace(connectionId) || string.IsNullOrWhiteSpace(operationId))
		{
			throw new AiExternalRequestInvalidException();
		}

		lock (_sync)
		{
			if (!_connections.TryGetValue(connectionId, out var registered) || !registered.Registration.Enabled)
			{
				throw new AiExternalConnectionNotFoundException();
			}
			if (!registered.Registration.AllowedOperations.Contains(operationId, StringComparer.Ordinal))
			{
				throw new AiExternalOperationNotAllowedException();
			}

			adapter = registered.Adapter;
			return registered.Registration;
		}
	}

	private static ExternalApiConnectionRegistration Snapshot(ExternalApiConnectionRegistration registration) => new()
	{
		ConnectionId = registration.ConnectionId,
		ApiVersion = registration.ApiVersion,
		AllowedOperations = AiContractSnapshot.List(registration.AllowedOperations),
		RequestFields = AiContractSnapshot.Fields(registration.RequestFields),
		ResponseFields = AiContractSnapshot.Fields(registration.ResponseFields),
		RequiredPermissions = AiContractSnapshot.List(registration.RequiredPermissions),
		Scope = registration.Scope,
		SideEffect = registration.SideEffect,
		Timeout = registration.Timeout,
		Enabled = registration.Enabled,
	};

	private sealed record RegisteredConnection(
		ExternalApiConnectionRegistration Registration,
		IExternalApiAdapter Adapter);
}
