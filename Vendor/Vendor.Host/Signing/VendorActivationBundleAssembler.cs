using System.Data.Common;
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
/// provisioning packages and the offline-revocation snapshot. It issues no license, opens no gate and creates no table:
/// it is a verify-and-compose step over the licensing state, so it cannot become a parallel issuance path.
/// Every component is re-verified with the Vendor trust stores and bound to the others before the bundle is returned,
/// so an incomplete or inconsistent bundle is never produced.
///
/// The revocation snapshot comes, in order of preference, from (1) the latest stored snapshot when it is still fresh
/// for this license, (2) the persisted bundle-snapshot ledger when its envelope is still fresh (idempotent
/// re-assembly of a repeated download), or (3) a freshly signed, persisted, monotonic-sequence snapshot when the
/// previous ones are missing or stale (D-167, amended by D-168: the sequence is allocated through the shared ledger,
/// so a stale snapshot is never re-signed under its old sequence and no previously issued sequence can collide).
/// A repeated request with unchanged state returns the identical bundle; each assembly is audited.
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

        // ---- signed revocation snapshot: latest stored one, else the persisted bundle snapshot, else a new one ----
        var snapshotRow = await db.SignedRevocationSnapshots.AsNoTracking()
            .OrderByDescending(item => item.Sequence).FirstOrDefaultAsync(cancellationToken);
        var (snapshot, revocationList, snapshotError) = ReadStoredSnapshot(snapshotRow, payload, now);
        if (snapshotError is "activation_bundle_revocation_snapshot_missing" or "activation_bundle_revocation_snapshot_stale")
        {
            var bundleSnapshot = await EnsureBundleSnapshotAsync(payload, now, cancellationToken);
            if (bundleSnapshot is not null)
                (snapshot, revocationList, snapshotError) = (bundleSnapshot.Value.Envelope, bundleSnapshot.Value.List, null);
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
    /// Sequence of the first bundle-carried snapshot. Stored revocation snapshots continue above whatever the shared
    /// ledger has already issued, so a Customer that installed an early baseline still accepts the first real
    /// revocation (<see cref="VendorOfflineRevocationSequence"/> owns the allocation).
    /// </summary>
    public const long BaselineSequence = 1;

    private (OfflineRevocationListEnvelope? Envelope, OfflineRevocationList? List, string? Error) ReadStoredSnapshot(
        VendorSignedRevocationSnapshot? row, LicensePayload license, DateTimeOffset now) =>
        ReadSnapshotEnvelope(row?.EnvelopeJson, row?.KeyId, row?.PayloadSha256, license, now);

    /// <summary>
    /// Returns the bundle-carried snapshot for the "no stored snapshot" and "stored snapshot stale" cases.
    /// First the persisted bundle-snapshot ledger is tried: a still-fresh envelope is reused verbatim, which makes
    /// a repeated assembly idempotent instead of consuming a new sequence for unchanged revocation state. Otherwise a
    /// fresh snapshot is signed and persisted under a sequence allocated through the shared, lock-serialized ledger,
    /// so the new payload never reuses a stale snapshot's sequence and can never collide with any already committed
    /// or previously issued sequence; the next approval-backed revocation continues above it. Signing happens before
    /// the ledger update and everything runs in one transaction: a failed signer, verification or save rolls the
    /// allocation back, leaving no inconsistent or reusable sequence state. Returns null when signing is not
    /// available, so the caller refuses as before.
    /// </summary>
    private async Task<(OfflineRevocationListEnvelope Envelope, OfflineRevocationList List)?> EnsureBundleSnapshotAsync(
        LicensePayload license, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var validityDays = revocationOptions.Value.SnapshotValidityDays;
        if (validityDays is < 1 or > OfflineRevocationListValidator.MaxValidityDays)
            return null;

        var ledger = await VendorOfflineRevocationSequence.ReadLedgerAsync(db, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(ledger.LastEnvelopeJson))
        {
            var (envelope, list, error) = ReadSnapshotEnvelope(
                ledger.LastEnvelopeJson, ledger.LastEnvelopeKeyId, ledger.LastEnvelopePayloadSha256, license, now);
            if (error is null)
                return (envelope!, list!);
            // missing/stale envelope content is the expected advance; a corrupt or untrusted one fails closed.
            if (error is not ("activation_bundle_revocation_snapshot_missing" or "activation_bundle_revocation_snapshot_stale"))
                return null;
        }

        if (db.Database.CurrentTransaction is not null)
        {
            // The allocation must own its transaction; an unexpected ambient one fails closed.
            return null;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        if (!await VendorOfflineRevocationSequence.TryAcquireLockAsync(db, cancellationToken).ConfigureAwait(false))
            return null;

        // Re-read authoritatively under the lock: a concurrent approval-backed revocation may have
        // committed a fresher stored snapshot while this request was composing its packages.
        var latestRow = await db.SignedRevocationSnapshots.AsNoTracking()
            .OrderByDescending(item => item.Sequence).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var (storedEnvelope, storedList, storedError) = ReadStoredSnapshot(latestRow, license, now);
        if (storedError is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return (storedEnvelope!, storedList!);
        }

        long sequence;
        try
        {
            sequence = await VendorOfflineRevocationSequence.AllocateNextAsync(
                db, VendorOfflineRevocationSequence.BundleFloor, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var revoked = await db.Licenses.AsNoTracking().Where(item => item.Status == "Revoked")
            .Select(item => item.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var creation = await snapshotFactory.CreateAsync(
            sequence, revoked.Select(item => item.ToString("D")).Order(StringComparer.Ordinal).ToArray(),
            TimeSpan.FromDays(validityDays), cancellationToken).ConfigureAwait(false);
        if (!creation.Succeeded || creation.Envelope is null)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        var created = creation.Envelope;
        if (!revocationTrustStore.TryGetTrustedPublicKey(created.KeyId, out var key) ||
            !OfflineRevocationListValidator.TryValidateAndVerify(
                created, key.Span, now, sequence - 1, out var verified, out _) ||
            verified is null || verified.Sequence != sequence)
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            return null;
        }

        await VendorOfflineRevocationSequence.AdvanceAsync(
            db, sequence, (created, verified.IssuedAtUtc.ToUniversalTime()), cancellationToken).ConfigureAwait(false);
        try
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or DbException)
        {
            // Metadata-only refusal: the bundle simply is not produced; no error text is logged or returned here.
            _ = exception.GetType();
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            return null;
        }

        return (created, verified);
    }

    /// <summary>Validates one persisted snapshot envelope (stored row or ledger) against the trust store and this license.</summary>
    private (OfflineRevocationListEnvelope? Envelope, OfflineRevocationList? List, string? Error) ReadSnapshotEnvelope(
        string? envelopeJson, string? keyId, string? payloadSha256, LicensePayload license, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(envelopeJson))
            return (null, null, "activation_bundle_revocation_snapshot_missing");

        OfflineRevocationListEnvelope? snapshot;
        try
        {
            snapshot = JsonSerializer.Deserialize<OfflineRevocationListEnvelope>(envelopeJson, EnvelopeJson);
        }
        catch (JsonException)
        {
            snapshot = null;
        }

        if (snapshot is null ||
            !string.Equals(snapshot.KeyId, keyId, StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(payloadSha256) ||
            !string.Equals(Sha256Hex(snapshot.PayloadJson), payloadSha256, StringComparison.Ordinal))
            return (null, null, "activation_bundle_revocation_snapshot_invalid");
        if (!revocationTrustStore.TryGetTrustedPublicKey(snapshot.KeyId, out var key))
            return (null, null, "activation_bundle_revocation_key_untrusted");
        if (!OfflineRevocationListValidator.TryValidateAndVerify(snapshot, key.Span, now, 0, out var list, out _) || list is null)
            return (null, null, "activation_bundle_revocation_snapshot_invalid");
        return list.IssuedAtUtc < license.IssuedAtUtc - SnapshotClockSkew
            ? (null, null, "activation_bundle_revocation_snapshot_stale")
            : (snapshot, list, null);
    }

    private static string Sha256Hex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}

public sealed record VendorActivationBundleResult(bool Succeeded, string? ErrorCode, CustomerActivationBundle? Bundle, string? BundleJson)
{
    public static VendorActivationBundleResult Success(CustomerActivationBundle bundle, string json) => new(true, null, bundle, json);

    public static VendorActivationBundleResult Failure(string errorCode) => new(false, errorCode, null, null);
}
