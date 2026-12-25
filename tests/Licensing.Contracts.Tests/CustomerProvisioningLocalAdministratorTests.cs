using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

/// <summary>Provisioning schema v6: v5 without the initial administrator, which the customer types at activation.</summary>
public sealed class CustomerProvisioningLocalAdministratorTests
{
    private static readonly DateTimeOffset Now = new(2026, 7, 1, 12, 0, 0, TimeSpan.Zero);

    private static CustomerProvisioningPayload V6() => new(
        6, "3f0c2a5e-8a3d-4c5b-9f61-1d2e3f4a5b6c", "customer-001", "install-001", "Company Example", "independent",
        null, ["sales", "finance"], Now.AddMinutes(-1), Now.AddDays(29),
        "0123456789abcdef0123456789abcdef", "FY 1405", new DateOnly(2026, 3, 21), new DateOnly(2027, 3, 20), null,
        null, "0a5f7d20-3a2c-4c8d-9e1f-2a6b7c8d9e10", 1, "company-ref-0001");

    private static (bool Valid, string Error) Validate(CustomerProvisioningPayload payload, bool optIn = true)
    {
        var valid = CustomerProvisioningPackageValidator.TryValidatePayload(
            CustomerProvisioningCanonicalJson.Serialize(payload), Now, out var parsed, out var error, optIn);
        Assert.Equal(valid, parsed is not null);
        return (valid, error);
    }

    [Fact]
    public void CanonicalJson_IsV5WithoutTheAdministratorFields()
    {
        const string expected =
            "{\"schemaVersion\":6,\"requestId\":\"3f0c2a5e-8a3d-4c5b-9f61-1d2e3f4a5b6c\",\"customerReference\":\"customer-001\"," +
            "\"installationId\":\"install-001\",\"companyName\":\"Company Example\",\"companyType\":\"independent\"," +
            "\"subsystems\":[\"finance\",\"sales\"],\"issuedAtUtc\":\"2026-07-01T11:59:00.0000000\\u002B00:00\"," +
            "\"expiresAtUtc\":\"2026-07-30T12:00:00.0000000\\u002B00:00\",\"nonce\":\"0123456789abcdef0123456789abcdef\"," +
            "\"fiscalPeriodTitle\":\"FY 1405\",\"fiscalPeriodStartDate\":\"2026-03-21\",\"fiscalPeriodEndDate\":\"2027-03-20\"," +
            "\"parentCompanyReference\":null,\"licenseId\":\"0a5f7d20-3a2c-4c8d-9e1f-2a6b7c8d9e10\",\"sequence\":1," +
            "\"companyReference\":\"company-ref-0001\"}";

        Assert.Equal(expected, CustomerProvisioningCanonicalJson.Serialize(V6()));
    }

    [Fact]
    public void SignedV6_VerifiesOnlyForAConsumerThatOptsIn()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var json = CustomerProvisioningCanonicalJson.Serialize(V6());
        var package = new CustomerProvisioningPackage(1, "key-1", LicenseAlgorithms.EcdsaP256Sha256, json,
            Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));

        Assert.True(CustomerProvisioningPackageValidator.TryValidateAndVerify(
            package, key.ExportSubjectPublicKeyInfo(), Now, out var parsed, out var error, allowCompanyReference: true), error);
        Assert.Null(parsed!.InitialAdminUserName);
        Assert.Null(parsed.InitialAdminEmail);
        Assert.False(Validate(V6(), optIn: false).Valid);
    }

    [Fact]
    public void AdministratorFieldsInTheText_AreRefused()
    {
        var json = CustomerProvisioningCanonicalJson.Serialize(V6());
        var withName = json[..^1] + ",\"initialAdminUserName\":\"admin.one\"}";

        Assert.False(CustomerProvisioningPackageValidator.TryValidatePayload(
            withName, Now, out _, out _, allowCompanyReference: true));
    }

    [Fact]
    public void CompanyReference_IsRequired() =>
        Assert.Equal((false, "provisioning_payload_invalid"), Validate(V6() with { CompanyReference = null }));

    [Fact]
    public void Lifetime_IsLimitedToThirtyDays()
    {
        var issued = Now.AddMinutes(-1);

        Assert.True(Validate(V6() with { IssuedAtUtc = issued, ExpiresAtUtc = issued.AddDays(30) }).Valid);
        Assert.Equal((false, "provisioning_payload_invalid"),
            Validate(V6() with { IssuedAtUtc = issued, ExpiresAtUtc = issued.AddDays(30).AddSeconds(1) }));
    }

    [Fact]
    public void ExpiredAndNotYetValid_HaveTheirOwnCodes()
    {
        Assert.Equal((false, "provisioning_package_expired"),
            Validate(V6() with { IssuedAtUtc = Now.AddDays(-10), ExpiresAtUtc = Now }));
        // The customer clock is behind: two minutes of skew are tolerated, more is not.
        Assert.True(Validate(V6() with { IssuedAtUtc = Now.AddMinutes(2) }).Valid);
        Assert.Equal((false, "provisioning_package_not_yet_valid"),
            Validate(V6() with { IssuedAtUtc = Now.AddMinutes(3) }));
    }

    [Fact]
    public void AnOtherwiseInvalidPayload_IsNeverDescribedAsMerelyExpired() =>
        Assert.Equal((false, "provisioning_payload_invalid"),
            Validate(V6() with { CompanyName = "", IssuedAtUtc = Now.AddDays(-10), ExpiresAtUtc = Now.AddDays(-1) }));
}
