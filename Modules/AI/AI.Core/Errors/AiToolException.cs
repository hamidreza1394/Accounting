namespace Faranou.Modules.AI.Core.Errors;

public sealed class AiToolUnknownException : AiCoreException
{
	public AiToolUnknownException()
		: base(AiErrorCodes.ToolUnknown, false, "The requested tool is not registered.") { }
}

public sealed class AiToolDefinitionInvalidException : AiCoreException
{
	public AiToolDefinitionInvalidException()
		: base(AiErrorCodes.ToolDefinitionInvalid, false, "The tool definition is not valid.") { }
}

public sealed class AiToolInputInvalidException : AiCoreException
{
	public AiToolInputInvalidException()
		: base(AiErrorCodes.ToolInputInvalid, false, "The tool input is not valid.") { }
}

public sealed class AiToolNotAuthorizedException : AiCoreException
{
	public AiToolNotAuthorizedException()
		: base(AiErrorCodes.ToolNotAuthorized, false, "The tool is not authorized.") { }
}

public sealed class AiToolExecutionFailedException : AiCoreException
{
	public AiToolExecutionFailedException()
		: base(AiErrorCodes.ToolExecutionFailed, true, "The tool execution failed.") { }
}

public sealed class AiToolTimeoutException : AiCoreException
{
	public AiToolTimeoutException()
		: base(AiErrorCodes.ToolTimeout, true, "The tool execution timed out.") { }
}

public sealed class AiToolSideEffectUnsupportedException : AiCoreException
{
	public AiToolSideEffectUnsupportedException()
		: base(AiErrorCodes.ToolSideEffectUnsupported, false, "The tool effect is not enabled in Phase 1.") { }
}
