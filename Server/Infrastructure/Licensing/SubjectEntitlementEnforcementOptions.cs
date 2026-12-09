using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// Customer-side switch for licence payload FormatVersion 3 (License Subject -> Company -> Module/Feature,
/// D-137). It is OFF by default: with <c>Enabled=false</c> a v3 envelope is rejected at import and at runtime
/// evaluation exactly like an unsupported format, and v1/v2 behaviour never depends on this option. Turning it
/// on is a deployment decision taken only after the design rollout steps 1-4; turning it off again makes an
/// already installed v3 licence fail closed (Invalid), never silently permissive.
/// </summary>
public sealed class SubjectEntitlementEnforcementOptions
{
    public const string SectionName = "Licensing:SubjectEntitlementEnforcement";

    public bool Enabled { get; set; }

    /// <summary>Stable code shared with <see cref="LicenseEnvelopeValidator"/> for a v3 payload while disabled.</summary>
    public const string DisabledRejectionCode = "payload_structure_invalid";

    /// <summary>True only when the option is registered and explicitly enabled (missing option = disabled).</summary>
    public static bool IsEnabled(IOptions<SubjectEntitlementEnforcementOptions>? options) =>
        options?.Value.Enabled == true;
}
