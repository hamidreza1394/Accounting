using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Host;

namespace Faranou.Modules.AI.Core.Tools;

/// <summary>
/// Default server-controlled catalog. Only read-only registrations are projected to a model;
/// every execution re-resolves trusted host context, validates typed arguments and re-authorizes.
/// </summary>
public sealed class AiToolCatalog : IAiToolCatalog
{
	private readonly object _sync = new();
	private readonly Dictionary<string, RegisteredTool> _tools = new(StringComparer.Ordinal);
	private readonly IHostConnector _hostConnector;
	private readonly AiCoreOptions _options;

	public AiToolCatalog(IHostConnector hostConnector, AiCoreOptions? options = null)
	{
		_hostConnector = hostConnector ?? throw new ArgumentNullException(nameof(hostConnector));
		_options = options ?? new AiCoreOptions();
	}

	public void Register(AiToolCatalogEntry entry, IAiToolExecutor executor)
	{
		ArgumentNullException.ThrowIfNull(entry);
		ArgumentNullException.ThrowIfNull(executor);
		if (!AiToolContractValidator.IsValid(entry) ||
			!string.Equals(entry.ToolCode, executor.ToolCode, StringComparison.Ordinal) ||
			!string.Equals(entry.Version, executor.Version, StringComparison.Ordinal))
		{
			throw new AiToolDefinitionInvalidException();
		}

		var key = Key(entry.ToolCode, entry.Version);
		lock (_sync)
		{
			if (_tools.ContainsKey(key))
			{
				throw new AiToolDefinitionInvalidException();
			}
			_tools.Add(key, new RegisteredTool(Snapshot(entry), executor));
		}
	}

	public IReadOnlyList<AiToolDefinition> GetProviderDefinitions()
	{
		lock (_sync)
		{
			return _tools.Values
				.Where(item => item.Entry.SideEffect == AiToolSideEffect.Read)
				.OrderBy(item => item.Entry.ToolCode, StringComparer.OrdinalIgnoreCase)
				.ThenBy(item => item.Entry.Version, StringComparer.OrdinalIgnoreCase)
				.Select(item => new AiToolDefinition(
					item.Entry.ToolCode,
					item.Entry.Version,
					item.Entry.Description,
					AiToolSchema.ToJsonSchema(item.Entry.InputFields)))
				.ToList();
		}
	}

	public async Task<AiToolResult> ExecuteAsync(
		AiToolCall call,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		if (call is null || !IsIdentifier(call.CallId) ||
			!IsIdentifier(call.ToolCode) || !IsIdentifier(call.ToolVersion))
		{
			throw new AiToolInputInvalidException();
		}

		RegisteredTool? registered;
		lock (_sync)
		{
			_tools.TryGetValue(Key(call.ToolCode, call.ToolVersion), out registered);
		}
		if (registered is null)
		{
			throw new AiToolUnknownException();
		}

		var entry = registered.Entry;
		if (entry.SideEffect != AiToolSideEffect.Read || entry.RiskClass == AiToolRiskClass.R4)
		{
			throw new AiToolSideEffectUnsupportedException();
		}

		if (!AiFieldValidator.TryValidateObjectJson(call.ArgumentsJson, entry.InputFields, rejectReservedContextKeys: true))
		{
			throw new AiToolInputInvalidException();
		}

		cancellationToken.ThrowIfCancellationRequested();
		var context = await HostConnectorGuard.ResolveContextAsync(_hostConnector, cancellationToken).ConfigureAwait(false);
		if ((entry.Scope & AiToolScope.FiscalPeriod) != 0 && context.FiscalPeriodId is null)
		{
			throw new AiHostContextUnavailableException();
		}
		var authorized = await HostConnectorGuard.AuthorizeAsync(_hostConnector,
			new AiToolAuthorizationRequest(
				context, entry.ToolCode, entry.Version, entry.RequiredPermissions, entry.SideEffect, entry.Scope),
			cancellationToken).ConfigureAwait(false);
		if (!authorized)
		{
			throw new AiToolNotAuthorizedException();
		}

		if (_options.ToolTimeout <= TimeSpan.Zero)
		{
			throw new AiToolDefinitionInvalidException();
		}
		var timeout = entry.Timeout <= _options.ToolTimeout ? entry.Timeout : _options.ToolTimeout;
		var request = new AiToolExecutionRequest(
			call.CallId, entry.ToolCode, entry.Version, call.ArgumentsJson, CorrelationId: null);

		using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutSource.CancelAfter(timeout);
		AiToolResult? result = null;
		try
		{
			result = await registered.Executor.ExecuteAsync(request, context, timeoutSource.Token)
				.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
		{
			throw new AiToolTimeoutException();
		}
		catch (TimeoutException)
		{
			throw new AiToolTimeoutException();
		}
		catch (AiCoreException)
		{
			throw;
		}
		catch
		{
			throw new AiToolExecutionFailedException();
		}

		cancellationToken.ThrowIfCancellationRequested();
		if (timeoutSource.IsCancellationRequested)
		{
			throw new AiToolTimeoutException();
		}
		if (result is null || result.RequiresConfirmation ||
			!string.Equals(result.ToolCode, entry.ToolCode, StringComparison.Ordinal) ||
			!string.Equals(result.ToolVersion, entry.Version, StringComparison.Ordinal) ||
			!AiFieldValidator.TryValidateObjectJson(result.OutputJson, entry.OutputFields, rejectReservedContextKeys: true))
		{
			throw new AiToolExecutionFailedException();
		}

		return result;
	}

	private static AiToolCatalogEntry Snapshot(AiToolCatalogEntry entry) => new()
	{
		ToolCode = entry.ToolCode,
		Version = entry.Version,
		Description = entry.Description,
		Module = entry.Module,
		Resource = entry.Resource,
		InputFields = AiContractSnapshot.Fields(entry.InputFields),
		OutputFields = AiContractSnapshot.Fields(entry.OutputFields),
		RequiredPermissions = AiContractSnapshot.List(entry.RequiredPermissions),
		Scope = entry.Scope,
		SideEffect = entry.SideEffect,
		RiskClass = entry.RiskClass,
		ConfirmationPolicy = entry.ConfirmationPolicy,
		Idempotent = entry.Idempotent,
		ConcurrencyControl = entry.ConcurrencyControl,
		AuditEvent = entry.AuditEvent,
		Timeout = entry.Timeout,
		Compensation = entry.Compensation,
	};

	private static string Key(string toolCode, string version) => toolCode + "\n" + version;

	private static bool IsIdentifier(string? value) =>
		!string.IsNullOrWhiteSpace(value) && value.Length <= 128 && !value.Any(char.IsWhiteSpace);

	private sealed record RegisteredTool(AiToolCatalogEntry Entry, IAiToolExecutor Executor);
}
