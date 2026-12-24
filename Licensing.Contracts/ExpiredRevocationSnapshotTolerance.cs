namespace Faranou.Licensing.Contracts;

/// <summary>
/// The single rule for which licenses keep working after the offline revocation snapshot has expired: a perpetual
/// license whose signed payload also says it is deployed on a Dedicated server. Both facts must be signed; host
/// configuration is never consulted. v3 always signs the deployment model and v2 may; v1, and v2 without it,
/// never qualify.
/// The tolerance covers the snapshot's age only. Signature, trusted key, sequence and anchor protection, known
/// revocations and a missing snapshot are unaffected.
/// </summary>
public static class ExpiredRevocationSnapshotTolerance
{
    public static bool AppliesTo(LicensePayload? payload) =>
        payload is
        {
            FormatVersion: LicensePayload.CurrentFormatVersion or LicensePayload.SubjectEntitlementFormatVersion,
            LicenseKind: LicensePayload.KindPerpetual,
            ExpiresAtUtc: null,
            DeploymentModel: LicenseDeploymentModels.Dedicated
        };
}
