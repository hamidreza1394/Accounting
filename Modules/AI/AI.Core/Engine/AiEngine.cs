using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Registry;
using Faranou.Modules.AI.Core.Tools;

namespace Faranou.Modules.AI.Core.Engine;

/// <summary>
/// Default provider-neutral orchestration. It resolves an explicitly registered adapter, applies a
/// bounded timeout, validates the response and preserves caller cancellation.
/// </summary>
public sealed class AiEngine : IAiEngine
{
	private readonly IAiProviderResolver _resolver;
	private readonly IAiToolCatalog _toolCatalog;
	private readonly AiCoreOptions _options;

	public AiEngine(
		IAiProviderResolver resolver,
		IAiToolCatalog toolCatalog,
		AiCoreOptions? options = null)
	{
		_resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
		_toolCatalog = toolCatalog ?? throw new ArgumentNullException(nameof(toolCatalog));
		_options = options ?? new AiCoreOptions();
	}

	public async Task<AiProviderResponse> SendAsync(
		AiEngineRequest request,
		CancellationToken cancellationToken = default)
	{
		cancellationToken.ThrowIfCancellationRequested();
		ValidateRequest(request);
		IReadOnlyList<AiToolDefinition> tools = request.IncludeTools
			? _toolCatalog.GetProviderDefinitions()
			: Array.Empty<AiToolDefinition>();
		if (request.IncludeTools && tools.Count == 0)
		{
			throw new AiProviderRequestInvalidException();
		}

		if (_options.DefaultProviderTimeout <= TimeSpan.Zero ||
			_options.DefaultProviderTimeout > TimeSpan.FromSeconds(300) ||
			_options.MaxToolCallBudget is < 1 or > 64)
		{
			throw new AiProviderRequestInvalidException();
		}
		var timeout = request.Timeout is null || request.Timeout.Value > _options.DefaultProviderTimeout
			? _options.DefaultProviderTimeout
			: request.Timeout.Value;
		var requiredCapabilities = AiProviderCapabilities.Chat |
			(request.IncludeTools ? AiProviderCapabilities.ToolCalling : AiProviderCapabilities.None) |
			request.Provider.RequiredCapabilities;
		var resolution = _resolver.Resolve(new AiProviderResolutionQuery(
			request.Provider.ProviderId, request.Provider.ModelId, requiredCapabilities));
		var providerRequest = new AiProviderRequest(
			request.Messages, tools, request.Temperature, request.MaxOutputTokens,
			request.CorrelationId, timeout);

		using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
		timeoutSource.CancelAfter(timeout);
		AiProviderResponse? response = null;
		try
		{
			response = await resolution.Provider.SendAsync(providerRequest, timeoutSource.Token)
				.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (OperationCanceledException) when (timeoutSource.IsCancellationRequested)
		{
			throw new AiProviderTimeoutException();
		}
		catch (TimeoutException)
		{
			throw new AiProviderTimeoutException();
		}
		catch (AiCoreException)
		{
			throw;
		}
		catch
		{
			throw new AiProviderCallFailedException();
		}

		cancellationToken.ThrowIfCancellationRequested();
		if (timeoutSource.IsCancellationRequested)
		{
			throw new AiProviderTimeoutException();
		}
		return AiProviderResponseValidator.Validate(
			response, resolution.Registration, request, _toolCatalog, _options.MaxToolCallBudget);
	}

	private static void ValidateRequest(AiEngineRequest? request)
	{
		if (request is null || request.Provider is null || request.Messages is null || request.Messages.Count == 0 ||
			request.Messages.Any(message => message is null || !Enum.IsDefined(message.Role) || message.Content is null ||
				message.Content.Length > 64 * 1024) ||
			(request.Temperature is not null && !double.IsFinite(request.Temperature.Value)) ||
			(request.MaxOutputTokens is < 1) ||
			(request.Timeout is not null &&
				(request.Timeout.Value <= TimeSpan.Zero || request.Timeout.Value > TimeSpan.FromSeconds(300))) ||
			(request.CorrelationId is not null && !Guid.TryParseExact(request.CorrelationId, "N", out _)))
		{
			throw new AiProviderRequestInvalidException();
		}
	}
}
