namespace Faranou.Modules.AI.Core.Host;

/// <summary>
/// Boundary between the provider-neutral core and a trusted host. Implementations belong to the host
/// and must use its authenticated principal, work-context and permission services. The core never
/// interprets or grants host permissions itself.
/// </summary>
public interface IHostConnector
{
	/// <summary>Resolves the current trusted user/work context for this request.</summary>
	Task<AiHostContext> GetContextAsync(CancellationToken cancellationToken = default);

	/// <summary>Re-checks tool authorization immediately before execution.</summary>
	Task<bool> IsToolAuthorizedAsync(
		AiToolAuthorizationRequest request,
		CancellationToken cancellationToken = default);

	/// <summary>Returns versioned, server-owned form metadata and authorized current values.</summary>
	Task<AiFormContext> GetFormContextAsync(
		string formId,
		string formVersion,
		CancellationToken cancellationToken = default);
}
