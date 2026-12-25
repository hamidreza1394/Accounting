using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Faranou.Vendor.Host.Signing;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Platform-neutral regression for the operator-facing recovery guidance and the provisioning
/// report wording: a certificate-level failure on a healthy D-107 key must renew under the SAME
/// KeyId with trust untouched, a key-level failure must direct the operator to a NEW versioned
/// KeyId while the previous public key stays trusted for historical data, and Lock/Unlock may only
/// be announced as ready when the operational command key and the trust on BOTH sides actually
/// exist — the mere presence of the key in the report is never enough.
/// </summary>
public sealed class WindowsCngSigningCertificateRecoveryGuidanceTests
{
    private const string RenewalMarker = "حالت A";
    private const string IncompatibleMarker = "حالت B";

    [Fact]
    public void CertificateOnlyFailuresAdviseSameKeyIdRenewalWithoutTouchingTrust()
    {
        var guidance = WindowsCngSigningCertificateCreation.BuildRecoveryGuidance(new[]
        {
            ("license", "certificate_validity_window_invalid"),
            ("provisioning", "certificate_key_usage_invalid")
        });

        Assert.Contains(RenewalMarker, guidance, StringComparison.Ordinal);
        Assert.Contains("همان KeyId", guidance, StringComparison.Ordinal);
        Assert.Contains("Trust ثبت‌شده قبلی بدون تغییر", guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(IncompatibleMarker, guidance, StringComparison.Ordinal);
        Assert.Contains("certificate_validity_window_invalid", guidance, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("certificate_key_exportable")]
    [InlineData("certificate_key_provider_unsupported")]
    [InlineData("certificate_key_not_cng_non_exportable")]
    [InlineData("certificate_key_not_machine_key")]
    [InlineData("certificate_does_not_match_private_key")]
    [InlineData("certificate_algorithm_unsupported")]
    [InlineData("certificate_public_key_missing")]
    public void KeyLevelFailuresAdviseNewVersionedKeyIdAndHistoricalTrustRetention(string errorCode)
    {
        var guidance = WindowsCngSigningCertificateCreation.BuildRecoveryGuidance(new[]
        {
            ("license", errorCode)
        });

        Assert.Contains(IncompatibleMarker, guidance, StringComparison.Ordinal);
        Assert.Contains("این KeyId را دوباره استفاده نکنید", guidance, StringComparison.Ordinal);
        Assert.Contains("KeyId نسخهٔ جدید", guidance, StringComparison.Ordinal);
        Assert.Contains("vendor-license-v1 → vendor-license-v2", guidance, StringComparison.Ordinal);
        Assert.Contains("کلید عمومی قبلی را تا زمانی که مجوزها/بسته‌ها/فرمان‌های تاریخی باید معتبر بمانند حفظ کنید", guidance, StringComparison.Ordinal);
        Assert.Contains("حذف یا Revoked=true فقط برای compromise", guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(RenewalMarker, guidance, StringComparison.Ordinal);
        Assert.Contains(errorCode, guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void MixedFailuresExplainBothRecoveryPaths()
    {
        var guidance = WindowsCngSigningCertificateCreation.BuildRecoveryGuidance(new[]
        {
            ("license", "certificate_validity_window_invalid"),
            ("operational-command", "certificate_key_exportable")
        });

        Assert.Contains(RenewalMarker, guidance, StringComparison.Ordinal);
        Assert.Contains(IncompatibleMarker, guidance, StringComparison.Ordinal);
        Assert.Contains("certificate_validity_window_invalid", guidance, StringComparison.Ordinal);
        Assert.Contains("certificate_key_exportable", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void PurposeWithKeyLevelFailureIsNeverAlsoAdvisedForSameKeyIdRenewal()
    {
        // The same purpose carrying both a certificate-level and a key-level error must produce
        // only the new-KeyId instruction: printing "renew under the same KeyId" next to "never
        // reuse this KeyId" for one purpose would reopen the broken key.
        var guidance = WindowsCngSigningCertificateCreation.BuildRecoveryGuidance(new[]
        {
            ("license", "certificate_validity_window_invalid"),
            ("license", "certificate_key_exportable")
        });

        Assert.Contains(IncompatibleMarker, guidance, StringComparison.Ordinal);
        Assert.Contains("این KeyId را دوباره استفاده نکنید", guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(RenewalMarker, guidance, StringComparison.Ordinal);
        Assert.Contains("certificate_validity_window_invalid", guidance, StringComparison.Ordinal);
        Assert.Contains("certificate_key_exportable", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void CombinedErrorStringContainingKeyLevelCodeNeverAdvisesSameKeyIdRenewal()
    {
        // EnsureCertificate reports every independent check as one comma-separated error string;
        // a key-level code inside that string must classify the whole purpose as key-level, while
        // a certificate-only purpose in the same run keeps its renewal instruction.
        var guidance = WindowsCngSigningCertificateCreation.BuildRecoveryGuidance(new[]
        {
            ("license", "certificate_validity_window_invalid, certificate_algorithm_unsupported"),
            ("provisioning", "certificate_key_usage_invalid")
        });

        Assert.Contains(RenewalMarker, guidance, StringComparison.Ordinal);
        Assert.Contains(IncompatibleMarker, guidance, StringComparison.Ordinal);

        var renewalStart = guidance.IndexOf(RenewalMarker, StringComparison.Ordinal);
        var incompatibleStart = guidance.IndexOf(IncompatibleMarker, StringComparison.Ordinal);
        Assert.True(incompatibleStart > renewalStart, "The renewal block must precede the new-KeyId block.");
        var renewalBlock = guidance[renewalStart..incompatibleStart];
        Assert.DoesNotContain("license", renewalBlock, StringComparison.Ordinal);
        Assert.Contains("provisioning", renewalBlock, StringComparison.Ordinal);
        Assert.Contains("certificate_algorithm_unsupported", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void UnknownFailureIsTreatedAsKeyIncompatibleSoTheKeyIdIsNeverReused()
    {
        // Fail safe: anything not explicitly proven to be a certificate-only failure must send the
        // operator down the new-versioned-KeyId path instead of silently reusing a possibly broken key.
        var guidance = WindowsCngSigningCertificateCreation.BuildRecoveryGuidance(new[]
        {
            ("license", "certificate_some_future_error")
        });

        Assert.Contains(IncompatibleMarker, guidance, StringComparison.Ordinal);
        Assert.DoesNotContain(RenewalMarker, guidance, StringComparison.Ordinal);
        Assert.Contains("certificate_some_future_error", guidance, StringComparison.Ordinal);
    }

    [Fact]
    public void TwoPurposeReportDoesNotClaimLockUnlockReady()
    {
        using var license = CreateCertificate("CN=Guidance License");
        using var provisioning = CreateCertificate("CN=Guidance Provisioning");
        var created = new List<WindowsCngSigningCertificateCreation.ProvisionedCertificate>
        {
            new("license", "license-guidance-v1", license, null),
            new("provisioning", "provisioning-guidance-v1", provisioning, null)
        };

        var report = ParseReport(JsonSerializer.Serialize(
            WindowsCngSigningCertificateCreation.BuildProvisioningReport("CurrentUser", created, operationalCommandKeyId: null, offlineRevocationKeyId: null)));

        var nextSteps = string.Join("\n", report.NextSteps);
        Assert.Contains("در دسترس نیست", nextSteps, StringComparison.Ordinal);
        Assert.Contains("OperationalCommandKey ساخته نشده", nextSteps, StringComparison.Ordinal);
        Assert.Contains("Provider بدون کلید اختصاصی Unavailable است", nextSteps, StringComparison.Ordinal);
        Assert.DoesNotContain("Lock/Unlock فقط پس از کامل شدن", nextSteps, StringComparison.Ordinal);

        // Without the operational purpose the report must not carry any command-trust entries.
        Assert.Equal(2, report.CustomerTrustEntries.Count);
        Assert.Equal(
            new[] { "Licensing:TrustedLicenseKeys:license-guidance-v1", "Provisioning:TrustedVendorKeys:provisioning-guidance-v1" },
            report.CustomerTrustEntries.Select(entry => entry["section"]).ToArray());
        Assert.DoesNotContain(
            report.CustomerTrustEntries,
            entry => entry["section"].Contains("TrustedVendorCommandKeys", StringComparison.Ordinal));
    }

    [Fact]
    public void ThreePurposeReportConditionsLockUnlockOnBothSidesTrustAndHealthCheck()
    {
        using var license = CreateCertificate("CN=Guidance License");
        using var provisioning = CreateCertificate("CN=Guidance Provisioning");
        using var operational = CreateCertificate("CN=Guidance Operational");
        var created = new List<WindowsCngSigningCertificateCreation.ProvisionedCertificate>
        {
            new("license", "license-guidance-v1", license, null),
            new("provisioning", "provisioning-guidance-v1", provisioning, null),
            new("operational-command", "operational-guidance-v1", operational, null)
        };

        var report = ParseReport(JsonSerializer.Serialize(
            WindowsCngSigningCertificateCreation.BuildProvisioningReport("LocalMachine", created, "operational-guidance-v1", offlineRevocationKeyId: null)));

        var nextSteps = string.Join("\n", report.NextSteps);
        Assert.Contains("Lock/Unlock فقط پس از کامل شدن همهٔ این شرایط Ready است", nextSteps, StringComparison.Ordinal);
        Assert.Contains("OperationalCommandSigningTrust:Keys", nextSteps, StringComparison.Ordinal);
        Assert.Contains("Provisioning:TrustedVendorCommandKeys", nextSteps, StringComparison.Ordinal);
        Assert.Contains("/health/signing", nextSteps, StringComparison.Ordinal);
        Assert.Contains("Customer آن را مستقل Verify کند", nextSteps, StringComparison.Ordinal);
        Assert.Contains("صرف وجود کلید در این گزارش", nextSteps, StringComparison.Ordinal);
        Assert.DoesNotContain("در دسترس نیست", nextSteps, StringComparison.Ordinal);

        Assert.Equal(3, report.CustomerTrustEntries.Count);
        Assert.Equal(
            new[]
            {
                "Licensing:TrustedLicenseKeys:license-guidance-v1",
                "Provisioning:TrustedVendorKeys:provisioning-guidance-v1",
                "Provisioning:TrustedVendorCommandKeys:operational-guidance-v1"
            },
            report.CustomerTrustEntries.Select(entry => entry["section"]).ToArray());
        Assert.Equal(
            report.CustomerTrustEntries[2]["publicKeySubjectPublicKeyInfoBase64"],
            report.TrustEntries[2]["publicKeySubjectPublicKeyInfoBase64"]);
    }

    [Fact]
    public void ReportStepsNameTheRealCustomerRejectionCodes()
    {
        using var license = CreateCertificate("CN=Guidance License");
        using var provisioning = CreateCertificate("CN=Guidance Provisioning");
        var created = new List<WindowsCngSigningCertificateCreation.ProvisionedCertificate>
        {
            new("license", "license-guidance-v1", license, null),
            new("provisioning", "provisioning-guidance-v1", provisioning, null)
        };

        var report = ParseReport(JsonSerializer.Serialize(
            WindowsCngSigningCertificateCreation.BuildProvisioningReport("CurrentUser", created, operationalCommandKeyId: null, offlineRevocationKeyId: null)));

        var trustStep = report.NextSteps.Single(step => step.StartsWith('۳'));
        Assert.Contains("provisioning_trusted_key_unknown", trustStep, StringComparison.Ordinal);
        Assert.Contains("vendor_command_trusted_key_invalid", trustStep, StringComparison.Ordinal);
        Assert.Contains("کانال احرازشده", trustStep, StringComparison.Ordinal);
    }

    private static X509Certificate2 CreateCertificate(string subject)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddDays(365));
    }

    private sealed record ReportSnapshot(
        List<Dictionary<string, string>> CustomerTrustEntries,
        List<Dictionary<string, string>> TrustEntries,
        string[] NextSteps);

    private static ReportSnapshot ParseReport(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        static Dictionary<string, string> ReadObject(JsonElement element) =>
            element.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.ToString());

        var customerTrustEntries = root.GetProperty("customerTrustEntries").EnumerateArray()
            .Select(entry => new Dictionary<string, string>(ReadObject(entry)))
            .ToList();
        var trustEntries = root.GetProperty("trustEntries").EnumerateArray()
            .Select(entry => new Dictionary<string, string>(ReadObject(entry)))
            .ToList();
        var nextSteps = root.GetProperty("nextSteps").EnumerateArray()
            .Select(step => step.GetString()!)
            .ToArray();

        return new ReportSnapshot(customerTrustEntries, trustEntries, nextSteps);
    }
}
