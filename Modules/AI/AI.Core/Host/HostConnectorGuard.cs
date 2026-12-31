using Faranou.Modules.AI.Core.Errors;

namespace Faranou.Modules.AI.Core.Host;

/// <summary>Shared fail-closed host context and authorization guard for tool and external-API boundaries.</summary>
public static class HostConnectorGuard
{
	public static async Task<AiHostContext> ResolveContextAsync(
		IHostConnector hostConnector,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(hostConnector);
		cancellationToken.ThrowIfCancellationRequested();
		AiHostContext? context = null;
		try
		{
			context = await hostConnector.GetContextAsync(cancellationToken).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (AiCoreException)
		{
			throw;
		}
		catch
		{
			throw new AiHostContextUnavailableException();
		}

		if (!IsValidContext(context))
		{
			throw new AiHostContextUnavailableException();
		}
		cancellationToken.ThrowIfCancellationRequested();
		return context!;
	}

	private static bool IsValidContext(AiHostContext? context) =>
		context is not null && !string.IsNullOrWhiteSpace(context.TenantId) &&
		!string.IsNullOrWhiteSpace(context.CompanyId) && !string.IsNullOrWhiteSpace(context.UserId) &&
		(context.FiscalPeriodId is null || !string.IsNullOrWhiteSpace(context.FiscalPeriodId)) &&
		context.Permissions is not null && !context.Permissions.Any(string.IsNullOrWhiteSpace);

	/// <summary>
	/// Resolves and validates a form from the host. The returned version and values are never
	/// accepted from a model or client payload.
	/// </summary>
	public static async Task<AiFormContext> ResolveFormContextAsync(
		IHostConnector hostConnector,
		string formId,
		string formVersion,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(hostConnector);
		cancellationToken.ThrowIfCancellationRequested();
		if (!AiFormContextValidator.IsValidIdentifier(formId) ||
			!AiFormContextValidator.IsValidIdentifier(formVersion))
		{
			throw new AiHostContextUnavailableException();
		}

		AiFormContext? context = null;
		try
		{
			context = await hostConnector.GetFormContextAsync(formId, formVersion, cancellationToken).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (AiCoreException)
		{
			throw;
		}
		catch
		{
			throw new AiHostContextUnavailableException();
		}

		if (context is null || !AiFormContextValidator.IsValid(context) ||
			!string.Equals(context.FormId, formId, StringComparison.Ordinal) ||
			!string.Equals(context.FormVersion, formVersion, StringComparison.Ordinal))
		{
			throw new AiHostContextUnavailableException();
		}
		cancellationToken.ThrowIfCancellationRequested();
		return context;
	}

	public static async Task<bool> AuthorizeAsync(
		IHostConnector hostConnector,
		AiToolAuthorizationRequest request,
		CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(hostConnector);
		ArgumentNullException.ThrowIfNull(request);
		cancellationToken.ThrowIfCancellationRequested();
		if (!IsValidContext(request.Context) || string.IsNullOrWhiteSpace(request.ToolCode) ||
			string.IsNullOrWhiteSpace(request.ToolVersion) || request.RequiredPermissions is null ||
			request.RequiredPermissions.Count == 0 || request.RequiredPermissions.Any(string.IsNullOrWhiteSpace))
		{
			throw new AiHostDeniedException();
		}
		try
		{
			var authorized = await hostConnector.IsToolAuthorizedAsync(request, cancellationToken).ConfigureAwait(false);
			cancellationToken.ThrowIfCancellationRequested();
			return authorized;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (AiCoreException)
		{
			throw;
		}
		catch
		{
			throw new AiHostDeniedException();
		}
	}
}
