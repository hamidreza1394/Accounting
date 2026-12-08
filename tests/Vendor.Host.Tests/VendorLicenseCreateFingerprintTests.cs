using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorLicenseCreateFingerprintTests
{
    private static readonly Guid CustomerId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ContractId = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid InstallationId = Guid.Parse("33333333-3333-3333-3333-333333333333");
    private static readonly DateTimeOffset ValidFrom = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset ValidUntil = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly VendorLicensePlan Plan = new()
    {
        Code = "standard", DefaultMaxCompanies = 1, MaxCompaniesCeiling = 100,
        DefaultMaxUsers = 1, MaxUsersCeiling = 100
    };
    private static readonly NormalizedVendorLicenseEntitlements LegacyEntitlements = new(
        LicensePayload.KindTerm, 5, ["finance"], "[\"finance\"]", 30);

    [Fact]
    public void LegacyV1FingerprintRemainsByteForByteCompatible()
    {
        var request = LegacyRequest();
        Assert.Equal(
            "9FB9DEEB47364523775A32038DEBB1E77D73735492EC4062061F1D2E86502239",
            VendorBusinessEndpoints.ComputeCreateFingerprint(
                request, request.LicenseNumber, request.ProductCode!, Plan, LegacyEntitlements));
    }

    [Fact]
    public void V3FingerprintNormalizesOrderAndFormattingButNotDelimiterBoundaries()
    {
        var subject = new VendorSubjectDraftInput(
            "subject-0001", LicenseSubjectKinds.Individual, "individual",
            ["finance", "inventory"], [], []);
        var request = V3Request(subject);
        string Hash(VendorSubjectDraftInput value) => VendorBusinessEndpoints.ComputeCreateFingerprint(
            request with { Subjects = [value] }, null, request.ProductCode!, Plan,
            new NormalizedVendorLicenseEntitlements(LicensePayload.KindTerm, 1, [], "[]", 0));
        var baseline = Hash(subject);
        Assert.Equal(baseline, Hash(subject with
        {
            Descriptor = " individual ", Modules = [" inventory ", " finance "]
        }));
        Assert.NotEqual(baseline, Hash(subject with { Descriptor = "other" }));

        // Delimiter-joined encodings collide here; structured JSON must keep them distinct.
        Assert.NotEqual(
            Hash(subject with { Descriptor = "a|b", Modules = ["c"] }),
            Hash(subject with { Descriptor = "a", Modules = ["b|c"] }));
        Assert.NotEqual(
            Hash(subject with { Descriptor = "a;b", Modules = ["c"] }),
            Hash(subject with { Descriptor = "a", Modules = ["b;c"] }));
    }

    private static CreateLicenseRequest LegacyRequest() => new(
        CustomerId, ContractId, InstallationId, "LIC-0001", "FARANOU-BASE", ValidFrom, ValidUntil,
        LicenseKind: LicensePayload.KindTerm, MaxCompanies: 5, Subsystems: ["finance"], GraceDays: 30);

    private static CreateLicenseRequest V3Request(VendorSubjectDraftInput subject) => new(
        CustomerId, ContractId, InstallationId, null, "FARANOU-BASE", ValidFrom, ValidUntil,
        LicenseKind: LicensePayload.KindTerm, MaxCompanies: 1, Companies: [],
        FormatVersion: LicensePayload.SubjectEntitlementFormatVersion, Subjects: [subject]);
}
