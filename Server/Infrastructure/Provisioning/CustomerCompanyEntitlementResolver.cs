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
        System.Collections.Generic.IEnumerable<string>? subsystems)
    {
        if (license is null || subsystems is null || !IsReferenceEntitled(license, companyReference))
            return false;

        var any = false;
        foreach (var subsystem in subsystems)
        {
            any = true;
            if (!EntitlementPolicyEngine.EvaluateModule(license, companyReference, subsystem).Allowed)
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
