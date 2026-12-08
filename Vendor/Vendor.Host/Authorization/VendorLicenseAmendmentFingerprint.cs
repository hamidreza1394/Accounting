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
        static string Date(DateTimeOffset? value) =>
            value?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture) ?? string.Empty;
        static string Number(int? value) => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        static string Features(IReadOnlyList<LicenseFeatureEntitlement?>? features) =>
            features is null ? "null" : string.Join(',', features.Where(feature => feature is not null).Select(feature =>
                string.Join('~', feature!.Code?.Trim() ?? string.Empty, feature.Type?.Trim() ?? string.Empty,
                    feature.Enabled is null ? string.Empty : feature.Enabled.Value ? "1" : "0",
                    Number(feature.MaxCount), feature.EnumValue ?? string.Empty)).Order(StringComparer.Ordinal));
        static string Companies(IReadOnlyList<VendorCompanyDraftInput>? companies) =>
            companies is null ? "null" : string.Join(';', companies.Where(company => company is not null).Select(company =>
                string.Join('|', company.CompanyReference?.Trim() ?? string.Empty,
                    company.SubjectReference?.Trim() ?? string.Empty, company.Descriptor?.Trim() ?? string.Empty,
                    string.Join(',', (company.Modules ?? []).Where(code => code is not null)
                        .Select(code => code!.Trim()).Order(StringComparer.Ordinal)),
                    Number(company.MaxUsers), Features(company.Features))));
        static string Subjects(IReadOnlyList<VendorSubjectDraftInput>? subjects) =>
            subjects is null ? "null" : string.Join(';', subjects.Where(subject => subject is not null).Select(subject =>
                string.Join('|', subject.SubjectReference?.Trim() ?? string.Empty,
                    subject.SubjectKind?.Trim() ?? string.Empty, subject.Descriptor?.Trim() ?? string.Empty,
                    string.Join(',', (subject.Modules ?? []).Where(code => code is not null)
                        .Select(code => code!.Trim()).Order(StringComparer.Ordinal)),
                    string.Join(',', (subject.ModuleTerms ?? []).Where(term => term is not null).Select(term =>
                        string.Join('~', term.Code?.Trim() ?? string.Empty,
                            term.AccessUntilSpecified ? "1" : "0", Date(term.AccessUntilUtc),
                            term.SupportUntilSpecified ? "1" : "0", Date(term.SupportUntilUtc),
                            term.UpdatesUntilSpecified ? "1" : "0", Date(term.UpdatesUntilUtc)))
                        .Order(StringComparer.Ordinal)),
                    Features(subject.Features))));

        var entitlements = request.Entitlements;
        var canonical = string.Join('\n',
            request.OrderLineId.ToString("D"), request.LicenseId.ToString("D"), request.Kind ?? string.Empty,
            Number(request.RequestedMaxCompanies), Date(request.RequestedSupportUntilUtc),
            Date(request.RequestedUpdatesUntilUtc), Number(request.BaseSequence), request.Reason?.Trim() ?? string.Empty,
            entitlements is null ? "null" : string.Join('|',
                Number(entitlements.MaxCompanies), Date(entitlements.ValidUntilUtc),
                Subjects(entitlements.Subjects), Companies(entitlements.Companies)));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    public static bool IsValidKey(string key) =>
        key.Length is >= 1 and <= 64 &&
        key.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or ':' or '-');
}
