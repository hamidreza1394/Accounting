namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// D-137 rollout lock. Vendor can build, validate and sign v3 in controlled tests, but no v3 envelope
/// may be issued until real Customer enforcement/readiness evidence and an owner-approved rollout
/// decision exist. This lock is deliberately independent of configuration and cannot be bypassed by
/// setting a feature flag. Customer runtime remains on v1/v2 as well.
/// </summary>
public static class VendorV3IssuanceGate
{
    public const string NotReadyCode = "customer_enforcement_not_ready";

    public static string? Validate(bool isV3Draft) => isV3Draft ? NotReadyCode : null;
}
