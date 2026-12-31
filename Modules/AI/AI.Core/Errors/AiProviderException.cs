namespace Faranou.Modules.AI.Core.Errors;

/// <summary>Base class for typed core failures. Outward messages come from the error catalog.</summary>
public abstract class AiCoreException : Exception
{
	public string ErrorCode { get; }
	public bool IsRetryable { get; }

	protected AiCoreException(string errorCode, bool isRetryable, string message)
		: base(message)
	{
		ErrorCode = errorCode;
		IsRetryable = isRetryable;
	}
}

/// <summary>Base class for provider adapter failures.</summary>
public abstract class AiProviderException : AiCoreException
{
	protected AiProviderException(string errorCode, bool isRetryable, string message)
		: base(errorCode, isRetryable, message) { }
}

public sealed class AiProviderNotConfiguredException : AiProviderException
{
	public AiProviderNotConfiguredException()
		: base(AiErrorCodes.ProviderNotConfigured, false, "No AI provider is registered.") { }
}

public sealed class AiProviderNotFoundException : AiProviderException
{
	public AiProviderNotFoundException()
		: base(AiErrorCodes.ProviderNotFound, false, "The requested AI provider or model is not registered.") { }
}

public sealed class AiProviderRegistrationConflictException : AiProviderException
{
	public AiProviderRegistrationConflictException()
		: base(AiErrorCodes.ProviderRegistrationConflict, false, "The provider identifier is already registered.") { }
}

public sealed class AiProviderRegistrationInvalidException : AiProviderException
{
	public AiProviderRegistrationInvalidException()
		: base(AiErrorCodes.ProviderRegistrationInvalid, false, "The provider registration is not valid.") { }
}

public sealed class AiProviderCapabilityUnsupportedException : AiProviderException
{
	public AiProviderCapabilityUnsupportedException()
		: base(AiErrorCodes.ProviderCapabilityUnsupported, false, "The required provider capability is unsupported.") { }
}

public sealed class AiProviderRequestInvalidException : AiProviderException
{
	public AiProviderRequestInvalidException()
		: base(AiErrorCodes.ProviderRequestInvalid, false, "The AI request is not valid.") { }
}

public sealed class AiProviderResponseInvalidException : AiProviderException
{
	public AiProviderResponseInvalidException()
		: base(AiErrorCodes.ProviderResponseInvalid, false, "The provider response is malformed.") { }
}

public sealed class AiProviderTimeoutException : AiProviderException
{
	public AiProviderTimeoutException()
		: base(AiErrorCodes.ProviderTimeout, true, "The provider call timed out.") { }
}

public sealed class AiProviderCallFailedException : AiProviderException
{
	public AiProviderCallFailedException()
		: base(AiErrorCodes.ProviderCallFailed, true, "The provider call failed.") { }
}

public sealed class AiHostContextUnavailableException : AiCoreException
{
	public AiHostContextUnavailableException()
		: base(AiErrorCodes.HostContextUnavailable, false, "The host context is unavailable.") { }
}

public sealed class AiHostDeniedException : AiCoreException
{
	public AiHostDeniedException()
		: base(AiErrorCodes.HostDenied, false, "The host refused the operation.") { }
}
