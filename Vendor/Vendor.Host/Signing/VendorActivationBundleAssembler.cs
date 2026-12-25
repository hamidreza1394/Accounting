using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Faranou.Vendor.Host.Signing;

/// <summary>
/// Composes the first-activation file (<see cref="CustomerActivationBundle"/>, D-142) from artifacts that the existing,
/// approved Vendor workflows have ALREADY signed and persisted: the signed license envelope, the signed (and approved)
/// provisioning packages and the latest signed offline-revocation snapshot. It signs nothing, issues nothing, opens no
/// gate and creates no table: it is a read-and-verify composition step, so it cannot become a parallel issuance path.
/// Every component is re-verified with the Vendor trust stores and bound to the others before the bundle is returned,
/// so an incomplete or inconsistent bundle is never produced. The result is a pure function of the persisted artifacts
/// (same inputs, same bundle), which makes a repeated request idempotent; each assembly is audited.
/// </summary>
public sealed class VendorActivationBundleAssembler(
    VendorDbContext db,
    LicenseSigningTrustStore licenseTrustStore,
    ProvisioningPackageSigningTrustStore provisioningTrustStore,
    OfflineRevocationSigningTrustStore revocationTrustStore,
    IVendorAuditWriter audit,
    TimeProvider timeProvider,
    VendorOfflineRevocationSnapshotFactory snapshotFactory,
    IOptions<VendorOfflineRevocationOptions> revocationOptions)
{
    /// <summary>Same tolerance the Customer applies between snapshot and license issue time.</summary>
    public static readonly TimeSpan SnapshotClockSkew = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions EnvelopeJson = new() { PropertyNameCaseInsensitive = true };

    public async Task<VendorActivationBundleResult> AssembleAsync(
        Guid actorUserId,
        Guid licenseId,
        IReadOnlyCollection<Guid> provisioningRequestIds,
        string correlationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(provisioningRequestIds);
        if (actorUserId == Guid.Empty || licenseId == Guid.Empty || string.IsNullOrWhiteSpace(correlationId))
            return VendorActivationBundleResult.Failure("activation_bundle_request_invalid");
        var requestIds = provisioningRequestIds.Distinct().ToArray();
        if (requestIds.Length == 0 ||
            requestIds.Length != provisioningRequestIds.Count ||
            requestIds.Length > CustomerActivationBundle.MaximumProvisioningPackages ||
            requestIds.Contains(Guid.Empty))
            return VendorActivationBundleResult.Failure("activation_bundle_request_invalid");

        var now = timeProvider.GetUtcNow().ToUniversalTime();

        // ---- license, target and current signed envelope ----
        var license = await db.Licenses.AsNoTracking().SingleOrDefaultAsync(item => item.Id == licenseId, cancellationToken);
        if (license is null || license.InstallationId is not Guid installationId)
            return VendorActivationBundleResult.Failure("activation_bundle_license_not_found");
        if (!string.Equals(license.Status, "Issued", StringComparison.Ordinal))
            return VendorActivationBundleResult.Failure("activation_bundle_license_inactive");

        var customer = await db.Customers.AsNoTracking().SingleOrDefaultAsync(item => item.Id == license.CustomerId, cancellationToken);
        var installation = await db.Installations.AsNoTracking().SingleOrDefaultAsync(item => item.Id == installationId, cancellationToken);
        if (customer is null || installation is null || installation.CustomerId != customer.Id)
            return VendorActivationBundleResult.Failure("activation_bundle_license_not_found");
        if (!string.Equals(customer.Status, "Active", StringComparison.Ordinal) ||
            !string.Equals(installation.Status, "Active", StringComparison.Ordinal))
            return VendorActivationBundleResult.Failure("activation_bundle_target_inactive");
        // First activation is a Dedicated, anonymous, local operation (D-142); Cloud never uses it.
        if (!string.Equals(installation.DeploymentType, LicenseDeploymentModels.Dedicated, StringComparison.OrdinalIgnoreCase))
            return VendorActivationBundleResult.Failure("activation_bundle_mode_not_supported");

        var stored = await db.SignedLicenseEnvelopes.AsNoTracking()
            .Where(item => item.LicenseId == licenseId && item.Sequence == license.LastIssuedSequence)
            .SingleOrDefaultAsync(cancellationToken);
        if (stored is null)
            return VendorActivationBundleResult.Failure("activation_bundle_license_envelope_missing");

        LicenseEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<LicenseEnvelope>(stored.EnvelopeJson, EnvelopeJson);
        }
        catch (JsonException)
        {
            envelope = null;
        }

        if (envelope is null ||
            string.IsNullOrWhiteSpace(envelope.PayloadJson) ||
            !string.Equals(envelope.Kid, stored.KeyId, StringComparison.Ordinal) ||
            !string.Equals(envelope.Algorithm, stored.Algorithm, StringComparison.Ordinal) ||
            !string.Equals(Sha256Hex(envelope.PayloadJson), stored.PayloadSha256, StringComparison.Ordinal))
            return VendorActivationBundleResult.Failure("activation_bundle_license_envelope_invalid");
        if (!licenseTrustStore.TryGetTrustedPublicKey(envelope.Kid, out var licenseKey))
            return VendorActivationBundleResult.Failure("activation_bundle_license_key_untrusted");

        var validation = new LicenseEnvelopeValidator(
                new StaticTrustedKeyResolver([new TrustedPublicKey(envelope.Kid, envelope.Algorithm, licenseKey.ToArray())]),
                new EcdsaP256Sha256Verifier(),
                new LicenseEvaluator(timeProvider),
                new SubjectEntitlementEnforcementPolicy(true, LicenseDeploymentModels.Dedicated))
            .Validate(envelope, installation.InstallationCode);
        if (!validation.Success || validation.Payload is null ||
            validation.Status is LicenseStatus.Grace or LicenseStatus.Restricted or LicenseStatus.Invalid)
            return VendorActivationBundleResult.Failure("activation_bundle_license_invalid");

        var payload = validation.Payload;
        if (!string.Equals(payload.LicenseId, licenseId.ToString("D"), StringComparison.Ordinal) ||
            payload.Sequence != stored.Sequence ||
            !string.Equals(payload.InstallationId, installation.InstallationCode, StringComparison.Ordinal))
            return VendorActivationBundleResult.Failure("activation_bundle_binding_mismatch");

        var companies = (payload.CompanyEntitlements ?? Array.Empty<CompanyLicenseEntitlement?>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.CompanyReference))
            .ToDictionary(item => item!.CompanyReference, item => item!, StringComparer.Ordinal);
        // Scope-only (Individual) licenses cannot be provisioned yet (D-141); a bundle without a company cannot activate.
        if (companies.Count == 0)
            return VendorActivationBundleResult.Failure("activation_bundle_individual_scope_not_supported");

        // ---- provisioning packages (already approved and signed by the existing workflow) ----
        var requests = await db.ProvisioningRequests.AsNoTracking()
            .Where(item => requestIds.Contains(item.Id)).ToListAsync(cancellationToken);
        if (requests.Count != requestIds.Length)
            return VendorActivationBundleResult.Failure("activation_bundle_package_not_found");

        var packages = new List<CustomerProvisioningPackage>(requests.Count);
        var seenRequests = new HashSet<string>(StringComparer.Ordinal);
        var seenCompanies = new HashSet<string>(StringComparer.Ordinal);
        foreach (var request in requestIds.Select(id => requests.Single(item => item.Id == id)))
        {
            if (request.CustomerId != customer.Id || request.InstallationId != installation.Id)
                return VendorActivationBundleResult.Failure("activation_bundle_binding_mismatch");
            if (request.Status is not ("PendingDelivery" or "Delivered") ||
                string.IsNullOrWhiteSpace(request.KeyId) ||
                string.IsNullOrWhiteSpace(request.Algorithm) ||
                string.IsNullOrWhiteSpace(request.SignatureBase64))
                return VendorActivationBundleResult.Failure("activation_bundle_package_not_ready");
            if (!provisioningTrustStore.TryGetTrustedPublicKey(request.KeyId, out var packageKey))
                return VendorActivationBundleResult.Failure("activation_bundle_package_key_untrusted");

            var package = new CustomerProvisioningPackage(
                CustomerProvisioningPackageValidator.CurrentFormatVersion, request.KeyId, request.Algorithm,
                request.PayloadJson, request.SignatureBase64);
            if (!CustomerProvisioningPackageValidator.TryValidateAndVerify(
                    package, packageKey.Span, now, out var packagePayload, out _, allowCompanyReference: true) ||
                packagePayload is null)
                return VendorActivationBundleResult.Failure("activation_bundle_package_invalid");

            if (!string.Equals(packagePayload.LicenseId, payload.LicenseId, StringComparison.Ordinal) ||
                packagePayload.Sequence != payload.Sequence ||
                !string.Equals(packagePayload.InstallationId, payload.InstallationId, StringComparison.Ordinal) ||
                !string.Equals(packagePayload.CustomerReference, customer.CustomerNumber, StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(packagePayload.CompanyReference) ||
                !companies.TryGetValue(packagePayload.CompanyReference, out var entitlement))
                return VendorActivationBundleResult.Failure("activation_bundle_binding_mismatch");

            var granted = new HashSet<string>(entitlement.Modules ?? [], StringComparer.Ordinal);
            if (packagePayload.Subsystems.Any(code => !granted.Contains(code)))
                return VendorActivationBundleResult.Failure("activation_bundle_package_not_entitled");

            if (!seenRequests.Add(packagePayload.RequestId) || !seenCompanies.Add(packagePayload.CompanyReference))
                return VendorActivationBundleResult.Failure("activation_bundle_package_duplicate");
            packages.Add(package);
        }

        if (payload.Limits.MaxCompanies is int maxCompanies && packages.Count > maxCompanies)
            return VendorActivationBundleResult.Failure("activation_bundle_company_capacity_exceeded");

        // ---- signed revocation snapshot: the latest stored one, else a baseline signed now ----
        var snapshotRow = await db.SignedRevocationSnapshots.AsNoTracking()
            .OrderByDescending(item => item.Sequence).FirstOrDefaultAsync(cancellationToken);
        var (snapshot, revocationList, snapshotError) = ReadStoredSnapshot(snapshotRow, payload, now);
        if (snapshotError is "activation_bundle_revocation_snapshot_missing" or "activation_bundle_revocation_snapshot_stale")
        {
            var baseline = await SignBaselineSnapshotAsync(snapshotRow?.Sequence ?? BaselineSequence, now, cancellationToken);
            if (baseline is not null)
                (snapshot, revocationList, snapshotError) = (baseline.Value.Envelope, baseline.Value.List, null);
        }

        if (snapshotError is not null)
            return VendorActivationBundleResult.Failure(snapshotError);
        if (revocationList!.RevokedLicenseIds.Contains(payload.LicenseId, StringComparer.Ordinal))
            return VendorActivationBundleResult.Failure("activation_bundle_license_revoked");

        var bundle = new CustomerActivationBundle(
            CustomerActivationBundle.CurrentFormatVersion,
            stored.EnvelopeJson,
            snapshot!,
            packages);
        var json = JsonSerializer.Serialize(bundle, JsonSerializerOptions.Web);
        if (json.Length > CustomerActivationBundle.MaximumBundleChars)
            return VendorActivationBundleResult.Failure("activation_bundle_too_large");

        // Audit only identifiers (no payload, signature or token); if the audit cannot be written, no bundle leaves.
        await audit.AppendAsync(new VendorAuditWriteRequest(
            actorUserId, "vendor.activation-bundle.assembled", nameof(VendorLicense),
            licenseId.ToString("D"), correlationId), cancellationToken);
        return VendorActivationBundleResult.Success(bundle, json);
    }

    /// <summary>
    /// Sequence of the list signed before any revocation exists. Stored revocation snapshots start above it, so a
    /// Customer that installed the baseline still accepts the first real revocation.
    /// </summary>
    public const long BaselineSequence = 1;

    private (OfflineRevocationListEnvelope? Envelope, OfflineRevocationList? List, string? Error) ReadStoredSnapshot(
        VendorSignedRevocationSnapshot? row, LicensePayload license, DateTimeOffset now)
    {
        if (row is null)
            return (null, null, "activation_bundle_revocation_snapshot_missing");

        OfflineRevocationListEnvelope? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<OfflineRevocationListEnvelope>(row.EnvelopeJson, EnvelopeJson);
        }
        catch (JsonException)
        {
            snapshot = null;
        }

        if (snapshot is null ||
            !string.Equals(snapshot.KeyId, row.KeyId, StringComparison.Ordinal) ||
            !string.Equals(Sha256Hex(snapshot.PayloadJson), row.PayloadSha256, StringComparison.Ordinal))
            return (null, null, "activation_bundle_revocation_snapshot_invalid");
        if (!revocationTrustStore.TryGetTrustedPublicKey(snapshot.KeyId, out var key))
            return (null, null, "activation_bundle_revocation_key_untrusted");
        if (!OfflineRevocationListValidator.TryValidateAndVerify(snapshot, key.Span, now, 0, out var list, out _) || list is null)
            return (null, null, "activation_bundle_revocation_snapshot_invalid");
        return list.IssuedAtUtc < license.IssuedAtUtc - SnapshotClockSkew
            ? (null, null, "activation_bundle_revocation_snapshot_stale")
            : (snapshot, list, null);
    }

    /// <summary>
    /// A list of every license revoked so far, signed for this bundle only and never stored: the stored table records
    /// approved revocations. Returns null when signing is not available, so the caller refuses as before.
    /// </summary>
    private async Task<(OfflineRevocationListEnvelope Envelope, OfflineRevocationList List)?> SignBaselineSnapshotAsync(
        long sequence, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var validityDays = revocationOptions.Value.SnapshotValidityDays;
        if (validityDays is < 1 or > OfflineRevocationListValidator.MaxValidityDays)
            return null;

        var revoked = await db.Licenses.AsNoTracking().Where(item => item.Status == "Revoked")
            .Select(item => item.Id).ToListAsync(cancellationToken);
        var creation = await snapshotFactory.CreateAsync(
            sequence, revoked.Select(item => item.ToString("D")).Order(StringComparer.Ordinal).ToArray(),
            TimeSpan.FromDays(validityDays), cancellationToken);
        if (!creation.Succeeded || creation.Envelope is null ||
            !revocationTrustStore.TryGetTrustedPublicKey(creation.Envelope.KeyId, out var key) ||
            !OfflineRevocationListValidator.TryValidateAndVerify(
                creation.Envelope, key.Span, timeProvider.GetUtcNow().ToUniversalTime(), 0, out var list, out _) ||
            list is null)
            return null;
        return (creation.Envelope, list);
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}

public sealed record VendorActivationBundleResult(bool Succeeded, string? ErrorCode, CustomerActivationBundle? Bundle, string? BundleJson)
{
    public static VendorActivationBundleResult Success(CustomerActivationBundle bundle, string json) => new(true, null, bundle, json);

    public static VendorActivationBundleResult Failure(string errorCode) => new(false, errorCode, null, null);
}
