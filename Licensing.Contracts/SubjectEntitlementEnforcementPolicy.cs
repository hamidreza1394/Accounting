namespace Faranou.Licensing.Contracts;

/// <summary>
/// Customer-side switch for payload v3 (Subject entitlement) acceptance. It is created by the host from
/// configuration, never from the signed payload or from client input. <see cref="Disabled"/> (also the value used
/// when no policy is supplied) rejects every v3 envelope exactly like a Customer that does not know v3.
/// When enabled, <see cref="ExpectedDeploymentModel"/> (the configured <c>Dedicated</c>/<c>Cloud</c> mode,
/// compared case-insensitively) must match the signed <c>deploymentModel</c>; a missing or unknown value fails closed (the host passes null when Licensing:DeploymentMode is not configured explicitly).
/// </summary>
public sealed record SubjectEntitlementEnforcementPolicy(bool Enabled, string? ExpectedDeploymentModel)
{
	/// <summary>
	/// The mode this host actually runs in, including the implicit default. Used only for a v2 payload that carries
	/// <c>deploymentModel</c>; null outside a host (tools and contract checks), where nothing is compared.
	/// </summary>
	public string? HostDeploymentModel { get; init; }

	public static SubjectEntitlementEnforcementPolicy Disabled { get; } = new(false, null);
}
