using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Licensing.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Provisioning;

/// <summary>
/// Resolves the company entitlement data a company-bound (schema v5) provisioning package is
/// validated against (Issue #392 / D-059 §14): the current accepted signed license of the bound
/// license ID on this installation. Company references are immutable across amendments, so the
/// current revision is authoritative for the entitled reference set; any resolution failure is
/// fail-closed.
/// </summary>
public static class CustomerCompanyEntitlementResolver
{
    /// <summary>
    /// Cheap detector (grants no right): true when the current installed row of <paramref name="licenseId"/> for
    /// this installation parses as payload v3. Used only to avoid calling the (signature/revocation-checking)
    /// runtime evaluator for packages that cannot concern a v3 license.
    /// </summary>
    public static async Task<bool> IsCurrentSubjectEntitlementRowAsync(
        Data.DatabaseContext database,
        string installationId,
        string licenseId,
        CancellationToken cancellationToken)
    {
        var installed = await database.InstalledLicenses.AsNoTracking()
            .Where(item => item.LicenseId == licenseId &&
                item.State == Domain.InstalledLicense.StateCurrent &&
                item.InstallationId == installationId)
            .OrderByDescending(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        return installed is not null &&
            CanonicalJson.TryParsePayload(installed.PayloadJson, out var payload, out _) &&
            payload is { FormatVersion: LicensePayload.SubjectEntitlementFormatVersion };
    }

    /// <summary>
    /// Accepts the payload v3 of a runtime evaluation only when the evaluator declared the installation usable
    /// (so the flag, signature, binding, revocation and v3 validation all passed) and the validated payload is
    /// exactly the license and installation the package refers to. Anything else yields null (fail-closed).
    /// </summary>
    public static LicensePayload? SelectValidatedSubjectEntitlementLicense(
        Licensing.CustomerLicenseRuntimeResult? evaluation,
        string? licenseId,
        string installationId)
    {
        if (evaluation is not { IsUsable: true, ValidatedPayload: { FormatVersion: LicensePayload.SubjectEntitlementFormatVersion } payload })
            return null;

        return string.Equals(payload.LicenseId, licenseId, StringComparison.Ordinal) &&
            string.Equals(payload.InstallationId, installationId, StringComparison.Ordinal)
            ? payload
            : null;
    }

    /// <summary>
    /// Loads the payload of the current accepted license envelope for <paramref name="licenseId"/>.
    /// Returns null when no current envelope exists for this installation, the stored payload can
    /// no longer be parsed, or the payload does not belong to this installation or license.
    /// </summary>
    public static async Task<LicensePayload?> ResolveCurrentLicensePayloadAsync(
        Data.DatabaseContext database,
        string installationId,
        string licenseId,
        CancellationToken cancellationToken)
    {
        var installed = await database.InstalledLicenses.AsNoTracking()
            .Where(item => item.LicenseId == licenseId &&
                item.State == Domain.InstalledLicense.StateCurrent &&
                item.InstallationId == installationId)
            .OrderByDescending(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (installed is null)
            return null;

        if (!CanonicalJson.TryParsePayload(installed.PayloadJson, out var payload, out _) || payload is null)
            return null;

        // Defense in depth: v3 (Subject model) parses but must never yield company rights until Runtime enforcement exists.
        if (!LicensePayload.IsSupportedFormatVersion(payload.FormatVersion))
            return null;

        return string.Equals(payload.InstallationId, installationId, StringComparison.Ordinal) &&
            string.Equals(payload.LicenseId, licenseId, StringComparison.Ordinal)
            ? payload
            : null;
    }

    /// <summary>
    /// Loads the current installed legacy (format v1) license payload for <paramref name="installationId"/>,
    /// or null when no current legacy license is installed or its payload cannot be parsed.
    /// Used to bound legacy non-company-bound provisioning module activations so an enabled
    /// <see cref="Domain.CompanyModuleActivation"/> row is only materialized for subsystems
    /// entitled by the installed license at provisioning time.
    /// </summary>
    public static async Task<LicensePayload?> ResolveCurrentLegacyLicensePayloadAsync(
        Data.DatabaseContext database,
        string installationId,
        CancellationToken cancellationToken)
    {
        var installed = await database.InstalledLicenses.AsNoTracking()
            .Where(item =>
                item.State == Domain.InstalledLicense.StateCurrent &&
                item.InstallationId == installationId)
            .OrderByDescending(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (installed is null)
            return null;

        if (!CanonicalJson.TryParsePayload(installed.PayloadJson, out var payload, out _) || payload is null)
            return null;

        return string.Equals(payload.InstallationId, installationId, StringComparison.Ordinal) &&
            payload.FormatVersion == LicensePayload.LegacyFormatVersion
            ? payload
            : null;
    }

    /// <summary>
    /// D-137 stage 2 test helper, still NOT wired into any Runtime path: loads the current installed license of
    /// <paramref name="licenseId"/> only when it is a structurally valid payload v3 bound to this installation.
    /// WARNING: it reads the database row WITHOUT signature, revocation or Licensing:SubjectEntitlementEnforcement
    /// checks, so production code must never call it. Runtime paths take the payload from
    /// <see cref="ICustomerLicenseRuntimeEvaluator"/> (ValidatedPayload) instead.
    /// Any parse failure, version other than 3, structural error or binding mismatch yields null (fail-closed).
    /// </summary>
    public static async Task<LicensePayload?> ResolveCurrentSubjectEntitlementPayloadAsync(
        Data.DatabaseContext database,
        string installationId,
        string licenseId,
        CancellationToken cancellationToken)
    {
        var installed = await database.InstalledLicenses.AsNoTracking()
            .Where(item => item.LicenseId == licenseId &&
                item.State == Domain.InstalledLicense.StateCurrent &&
                item.InstallationId == installationId)
            .OrderByDescending(item => item.Sequence)
            .FirstOrDefaultAsync(cancellationToken);
        if (installed is null)
            return null;

        if (!CanonicalJson.TryParseCanonicalPayloadV3(installed.PayloadJson, out var payload, out _) || payload is null)
            return null;

        if (LicensePayloadV3Validation.ValidatePayloadV3(payload).Count != 0)
            return null;

        return string.Equals(payload.InstallationId, installationId, StringComparison.Ordinal) &&
            string.Equals(payload.LicenseId, licenseId, StringComparison.Ordinal)
            ? payload
            : null;
    }

    /// <summary>
    /// The company reference bound to a local company, read only from <see cref="Domain.CompanySetupRecord"/>
    /// (written by the signed provisioning apply). <paramref name="companyId"/> must come from a trusted server
    /// context, never from client input. Returns null when the company has no mapping or the mapping belongs to
    /// another installation.
    /// </summary>
    public static async Task<string?> ResolveBoundCompanyReferenceAsync(
        Data.DatabaseContext database,
        string installationId,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var record = await database.CompanySetupRecords.AsNoTracking()
            .Where(item => item.CompanyId == companyId)
            .Select(item => new { item.CompanyReference, item.InstallationId })
            .SingleOrDefaultAsync(cancellationToken);

        return record is not null &&
            string.Equals(record.InstallationId, installationId, StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(record.CompanyReference)
            ? record.CompanyReference
            : null;
    }

    /// <summary>
    /// Module decision for a local company against the installed v3 license (see
    /// <see cref="ResolveCurrentSubjectEntitlementPayloadAsync"/>); not wired into Runtime. Every missing
    /// piece (no valid v3 license, no mapping, mapping of another installation) denies.
    /// </summary>
    public static async Task<EntitlementPolicyEngine.Decision> EvaluateCompanyModuleV3Async(
        Data.DatabaseContext database,
        string installationId,
        string licenseId,
        Guid companyId,
        string moduleCode,
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken)
    {
        var (payload, reference, deny) = await LoadV3ContextAsync(
            database, installationId, licenseId, companyId, cancellationToken);
        return deny is not null
            ? EntitlementPolicyEngine.Decision.Deny(deny)
            : EntitlementPolicyEngine.EvaluateModuleV3(payload!, reference, moduleCode, nowUtc);
    }

    /// <summary>Feature decision counterpart of <see cref="EvaluateCompanyModuleV3Async"/>; not wired into Runtime.</summary>
    public static async Task<EntitlementPolicyEngine.Decision> EvaluateCompanyFeatureV3Async(
        Data.DatabaseContext database,
        string installationId,
        string licenseId,
        Guid companyId,
        string featureCode,
        DateTimeOffset nowUtc,
        int? requestedCount,
        CancellationToken cancellationToken)
    {
        var (payload, reference, deny) = await LoadV3ContextAsync(
            database, installationId, licenseId, companyId, cancellationToken);
        return deny is not null
            ? EntitlementPolicyEngine.Decision.Deny(deny)
            : EntitlementPolicyEngine.EvaluateFeatureV3(payload!, reference, featureCode, nowUtc, requestedCount);
    }

    private static async Task<(LicensePayload? Payload, string? Reference, string? Deny)> LoadV3ContextAsync(
        Data.DatabaseContext database,
        string installationId,
        string licenseId,
        Guid companyId,
        CancellationToken cancellationToken)
    {
        var reference = await ResolveBoundCompanyReferenceAsync(database, installationId, companyId, cancellationToken);
        if (reference is null)
            return (null, null, "company_not_entitled");

        var payload = await ResolveCurrentSubjectEntitlementPayloadAsync(
            database, installationId, licenseId, cancellationToken);
        return payload is null
            ? (null, null, "license_invalid")
            : (payload, reference, null);
    }

    /// <summary>
    /// True when the signed entitlement list of the license covers <paramref name="companyReference"/>.
    /// Entries without a reference are placeholders and never entitle anything; the comparison is
    /// ordinal and matches the binary-collated mapping column.
    /// </summary>
    public static bool IsReferenceEntitled(LicensePayload? license, string companyReference)
    {
        if (license is null)
            return false;

        return license.CompanyEntitlements?.Any(entitlement =>
            entitlement?.CompanyReference is not null &&
            string.Equals(entitlement.CompanyReference, companyReference, StringComparison.Ordinal)) == true;
    }

    /// <summary>
    /// True when the signed entitlement list of the license covers <paramref name="companyReference"/>
    /// and every requested subsystem in <paramref name="subsystems"/> is entitled for that company.
    /// </summary>
    public static bool AreSubsystemsEntitled(
        LicensePayload? license,
        string companyReference,
        System.Collections.Generic.IEnumerable<string>? subsystems,
        DateTimeOffset? nowUtc = null)
    {
        if (license is null || subsystems is null || !IsReferenceEntitled(license, companyReference))
            return false;

        var isV3 = license.FormatVersion == LicensePayload.SubjectEntitlementFormatVersion;
        if (isV3 && nowUtc is null)
            return false; // v3 module periods need the current time; never guess it.

        var any = false;
        foreach (var subsystem in subsystems)
        {
            any = true;
            var decision = isV3
                ? EntitlementPolicyEngine.EvaluateModuleV3(license, companyReference, subsystem, nowUtc!.Value)
                : EntitlementPolicyEngine.EvaluateModule(license, companyReference, subsystem);
            if (!decision.Allowed)
                return false;
        }

        return any;
    }

    /// <summary>
    /// The signed installation company cap, or null when the vendor signed no numeric cap. An
    /// absent cap is a legitimate signed state: the entitlement list stays the binding boundary.
    /// </summary>
    public static int? GetMaxCompanies(LicensePayload? license) =>
        license?.Limits?.MaxCompanies;
}
