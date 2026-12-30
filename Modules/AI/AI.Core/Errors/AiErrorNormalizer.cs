namespace Faranou.Modules.AI.Core.Errors;

/// <summary>
/// Single normalization point from exceptions to safe errors. The message always comes from the
/// catalog, never from an exception or provider payload, so credentials, endpoints and provider
/// internals cannot be copied into an outward response.
/// </summary>
public static class AiErrorNormalizer
{
	public static AiNormalizedError Normalize(Exception exception)
	{
		ArgumentNullException.ThrowIfNull(exception);

		var code = exception switch
		{
			AiCoreException coreException => coreException.ErrorCode,
			OperationCanceledException => AiErrorCodes.OperationCancelled,
			_ => AiErrorCodes.InternalError,
		};

		var entry = AiErrorCatalog.Get(code);
		return new AiNormalizedError(entry.Code, entry.Message, entry.IsRetryable);
	}

	/// <summary>Caller cancellation must remain distinguishable from a timeout or a provider failure.</summary>
	public static bool IsCallerCancellation(Exception exception) => exception is OperationCanceledException;
}
