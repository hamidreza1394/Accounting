using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Host;

/// <summary>
/// Host-side authorization input. <see cref="Context"/> is resolved by the host, not by the model;
/// required permissions, side effect and data scope come from the server-owned registration.
/// </summary>
public sealed record AiToolAuthorizationRequest(
	AiHostContext Context,
	string ToolCode,
	string ToolVersion,
	IReadOnlyCollection<string> RequiredPermissions,
	AiToolSideEffect SideEffect,
	AiToolScope Scope = AiToolScope.None);
