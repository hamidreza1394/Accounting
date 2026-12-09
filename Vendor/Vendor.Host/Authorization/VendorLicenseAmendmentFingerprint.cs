using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;

namespace Faranou.Vendor.Host.Authorization;

/// <summary>Stable retry fingerprint over operator intent, before server-generated references exist.</summary>
public static class VendorLicenseAmendmentFingerprint
{
    public static string Compute(CreateVendorLicenseAmendmentRequest request)
    {
        // Length-prefix every scalar. Joining raw operator strings with separators permits
        // collisions (for example descriptor="a|b" versus two adjacent fields), which could
        // incorrectly replay an earlier request under a reused idempotency key.
        static string Part(string? value)
        {
            value ??= string.Empty;
            return value.Length.ToString(CultureInfo.InvariantCulture) + ":" + value;
        }
        static string Date(DateTimeOffset? value) =>
            Part(value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        static string Number(int? value) =>
            Part(value?.ToString(CultureInfo.InvariantCulture));
        static string Features(IReadOnlyList<LicenseFeatureEntitlement?>? features) =>
            features is null ? Part(null) : string.Join(';', features.Where(feature => feature is not null).Select(feature =>
                string.Join('|', Part(feature!.Code?.Trim()), Part(feature.Type?.Trim()),
                    Part(feature.Enabled is null ? null : feature.Enabled.Value ? "1" : "0"),
                    Number(feature.MaxCount), Part(feature.EnumValue))).Order(StringComparer.Ordinal));
        static string Companies(IReadOnlyList<VendorCompanyDraftInput>? companies) =>
            companies is null ? Part(null) : string.Join(';', companies.Where(company => company is not null).Select(company =>
                string.Join('|', Part(company.CompanyReference?.Trim()), Part(company.SubjectReference?.Trim()),
                    Part(company.Descriptor?.Trim()),
                    string.Join(',', (company.Modules ?? []).Where(code => code is not null)
                        .Select(code => Part(code!.Trim())).Order(StringComparer.Ordinal)),
                    Number(company.MaxUsers), Features(company.Features))));
        static string Subjects(IReadOnlyList<VendorSubjectDraftInput>? subjects) =>
            subjects is null ? Part(null) : string.Join(';', subjects.Where(subject => subject is not null).Select(subject =>
                string.Join('|', Part(subject.SubjectReference?.Trim()), Part(subject.SubjectKind?.Trim()),
                    Part(subject.Descriptor?.Trim()),
                    string.Join(',', (subject.Modules ?? []).Where(code => code is not null)
                        .Select(code => Part(code!.Trim())).Order(StringComparer.Ordinal)),
                    string.Join(',', (subject.ModuleTerms ?? []).Where(term => term is not null).Select(term =>
                        string.Join('~', Part(term.Code?.Trim()),
                            Part(term.AccessUntilSpecified ? "1" : "0"), Date(term.AccessUntilUtc),
                            Part(term.SupportUntilSpecified ? "1" : "0"), Date(term.SupportUntilUtc),
                            Part(term.UpdatesUntilSpecified ? "1" : "0"), Date(term.UpdatesUntilUtc)))
                        .Order(StringComparer.Ordinal)),
                    Features(subject.Features)) +
                    (subject.ScopeMaxUsers is null ? string.Empty : "|scopeMaxUsers=" + Number(subject.ScopeMaxUsers))));

        var entitlements = request.Entitlements;
        var canonical = string.Join('\n',
            Part(request.OrderLineId.ToString("D")), Part(request.LicenseId.ToString("D")), Part(request.Kind),
            Number(request.RequestedMaxCompanies), Date(request.RequestedSupportUntilUtc),
            Date(request.RequestedUpdatesUntilUtc), Number(request.BaseSequence), Part(request.Reason?.Trim()),
            entitlements is null ? Part(null) : string.Join('|',
                Number(entitlements.MaxCompanies), Date(entitlements.ValidUntilUtc),
                Subjects(entitlements.Subjects), Companies(entitlements.Companies)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    public static bool IsValidKey(string key) =>
        key.Length is >= 1 and <= 64 &&
        key.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-');
}
