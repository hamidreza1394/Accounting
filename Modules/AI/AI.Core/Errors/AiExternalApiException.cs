namespace Faranou.Modules.AI.Core.Errors;

public sealed class AiExternalConnectionNotFoundException : AiCoreException
{
	public AiExternalConnectionNotFoundException()
		: base(AiErrorCodes.ExternalConnectionNotFound, false, "The external API connection is not registered.") { }
}

public sealed class AiExternalRequestInvalidException : AiCoreException
{
	public AiExternalRequestInvalidException()
		: base(AiErrorCodes.ExternalRequestInvalid, false, "The external API request is not valid.") { }
}

public sealed class AiExternalOperationNotAllowedException : AiCoreException
{
	public AiExternalOperationNotAllowedException()
		: base(AiErrorCodes.ExternalOperationNotAllowed, false, "The external API operation is not allowed.") { }
}

public sealed class AiExternalResponseInvalidException : AiCoreException
{
	public AiExternalResponseInvalidException()
		: base(AiErrorCodes.ExternalResponseInvalid, false, "The external API response is malformed.") { }
}

public sealed class AiExternalTimeoutException : AiCoreException
{
	public AiExternalTimeoutException()
		: base(AiErrorCodes.ExternalTimeout, true, "The external API call timed out.") { }
}

public sealed class AiExternalCallFailedException : AiCoreException
{
	public AiExternalCallFailedException()
		: base(AiErrorCodes.ExternalCallFailed, true, "The external API call failed.") { }
}
