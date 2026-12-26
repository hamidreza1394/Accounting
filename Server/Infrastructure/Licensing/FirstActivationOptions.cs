namespace Infrastructure.Licensing;

/// <summary>
/// Opt-in switch of the anonymous first-activation surface (D-142, Issue #929; status NeedsApproval).
/// Default is <c>false</c> and fail-closed: while disabled, the activation endpoints answer 404 and
/// no anonymous bootstrap path exists. The license gate still routes browser navigations of an
/// unlicensed installation to <c>/licensing/activation</c>, where the page renders its safe
/// Infrastructure import fallback instead of the anonymous flow. There is no Development shortcut:
/// enabling the feature is an explicit deployment decision and never implied by the environment name.
/// </summary>
/// <remarks>
/// HARD PRECONDITION (M-1): while the feature is on, no reverse proxy, port-forwarder or tunnel
/// (netsh portproxy, ssh -L, socat, nginx, IIS ARR ...) may run on the SAME host, because a forwarder
/// that connects over loopback and sets no Forwarded header is indistinguishable from a local browser.
/// The loopback check cannot remove this; only the bootstrap-token option (design option B) does.
/// Mitigations enforced here: the feature switches itself off when a <c>ReverseProxy</c> is configured,
/// and it can be time-boxed with <see cref="EnabledUntilUtc"/>. After the first administrator credential
/// exists the endpoint is closed by the phase rule regardless of this switch.
/// </remarks>
public sealed class FirstActivationOptions
{
    public const string SectionName = "Licensing:FirstActivation";

    public bool Enabled { get; set; }

    /// <summary>
    /// Directory of the one-time activation bootstrap token file (D-173). Empty means the licensing
    /// data directory — <c>Licensing:DataDirectory</c>, and the same <c>ProgramData\Faranou\Customer</c>
    /// default when that is unset — so the token always sits next to <c>installation-binding.json</c>
    /// in the directory the supported installer creates and restricts. An explicit value is honored
    /// as-is and must itself be restricted to SYSTEM, the local Administrators and the service identity.
    /// </summary>
    public string? BootstrapTokenDirectory { get; set; }

    /// <summary>Optional expiry: from this instant on the feature behaves as disabled (404).</summary>
    public DateTimeOffset? EnabledUntilUtc { get; set; }

    /// <summary>Set by start-up when <see cref="Enabled"/> was forced off because a reverse proxy is configured.</summary>
    public bool SuppressedByReverseProxy { get; set; }

    public bool IsActive(DateTimeOffset nowUtc) =>
        Enabled && (EnabledUntilUtc is null || nowUtc < EnabledUntilUtc.Value);

    /// <summary>The effective switch for callers that may not have the options registered.</summary>
    public static bool IsEnabled(FirstActivationOptions? options, DateTimeOffset nowUtc) =>
        options is not null && options.IsActive(nowUtc);
}
