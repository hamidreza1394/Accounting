using Faranou.Vendor.Host.Authorization;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>Pure rule coverage for D-127 (customer profile, numbering, wizard evidence, summary).</summary>
public sealed class VendorCustomerSetupRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static VendorCustomerProfileInput Profile(
        string? nationalId = null, string? registrationNumber = null, string? economicCode = null,
        string? nationalCode = null, string? email = null, string? postalCode = null, string? phone = null,
        string? contactName = null) =>
        new(null, nationalId, registrationNumber, economicCode, nationalCode, contactName, null, phone, null, email,
            null, null, null, null, null, null, postalCode, null, null, null);

    [Fact]
    public void NormalizeDigitsMapsPersianAndArabicIndicDigitsToAscii()
    {
        Assert.Equal("0123456789", VendorCustomerProfileRules.NormalizeDigits("۰۱۲۳۴۵۶۷۸۹"));
        Assert.Equal("0123456789", VendorCustomerProfileRules.NormalizeDigits("٠١٢٣٤٥٦٧٨٩"));
        Assert.Equal("a1-b2", VendorCustomerProfileRules.NormalizeDigits("a۱-b٢"));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   ", null)]
    [InlineData("  x ", "x")]
    public void CleanTrimsAndMapsEmptyToNull(string? input, string? expected) =>
        Assert.Equal(expected, VendorCustomerProfileRules.Clean(input));

    [Theory]
    [InlineData("0499370899", true)]
    [InlineData("0084575948", true)]
    [InlineData("0499370898", false)]
    [InlineData("1111111111", false)]
    [InlineData("0000000000", false)]
    [InlineData("049937089", false)]
    [InlineData("04993708a9", false)]
    [InlineData(null, false)]
    public void IranianNationalCodeChecksum(string? value, bool expected) =>
        Assert.Equal(expected, VendorCustomerProfileRules.IsValidIranianNationalCode(value));

    [Fact]
    public void IndividualProfileNormalizesPersianDigitsAndAcceptsValidNationalCode()
    {
        Assert.True(VendorCustomerProfileRules.TryNormalize(
            Profile(nationalCode: " ۰۴۹۹۳۷۰۸۹۹ ", postalCode: "۱۲۳۴۵۶۷۸۹۰", phone: "۰۲۱-۱۲۳۴", email: " a@b.ir "),
            VendorCustomerProfileRules.Individual, out var profile, out var error), error?.ToString());
        Assert.Equal("0499370899", profile!.NationalCode);
        Assert.Equal("1234567890", profile.PostalCode);
        Assert.Equal("021-1234", profile.Phone);
        Assert.Equal("a@b.ir", profile.Email);
        Assert.Null(profile.NationalId);
        Assert.Null(profile.ContactName);
    }

    [Fact]
    public void EmptyIdentifiersAreStoredAsNull()
    {
        Assert.True(VendorCustomerProfileRules.TryNormalize(
            Profile(nationalId: "", nationalCode: "  ", economicCode: ""),
            VendorCustomerProfileRules.Individual, out var profile, out _));
        Assert.Null(profile!.NationalId);
        Assert.Null(profile.NationalCode);
        Assert.Null(profile.EconomicCode);
    }

    [Theory]
    [InlineData("Individual", "12345678901", null, null, "nationalId")]
    [InlineData("Individual", null, "123", null, "registrationNumber")]
    [InlineData("Individual", null, null, "1234", "economicCode")]
    [InlineData("Legal", null, null, null, null)]
    public void LegalOnlyIdentifiersAreRejectedForIndividuals(
        string type, string? nationalId, string? registrationNumber, string? economicCode, string? expectedField)
    {
        var ok = VendorCustomerProfileRules.TryNormalize(
            Profile(nationalId, registrationNumber, economicCode), type, out _, out var error);
        if (expectedField is null)
        {
            Assert.True(ok);
            return;
        }

        Assert.False(ok);
        Assert.Equal(expectedField, error!.Field);
        Assert.Equal(VendorCustomerProfileRules.ReasonTypeMismatch, error.Reason);
    }

    [Fact]
    public void NationalCodeIsRejectedForLegalAndUnknownTypes()
    {
        Assert.False(VendorCustomerProfileRules.TryNormalize(Profile(nationalCode: "0499370899"),
            VendorCustomerProfileRules.Legal, out _, out var legalError));
        Assert.Equal(("nationalCode", VendorCustomerProfileRules.ReasonTypeMismatch), (legalError!.Field, legalError.Reason));
        Assert.False(VendorCustomerProfileRules.TryNormalize(Profile(nationalCode: "0499370899"),
            null, out _, out var unknownError));
        Assert.Equal(VendorCustomerProfileRules.ReasonTypeMismatch, unknownError!.Reason);
    }

    [Theory]
    [InlineData("1234567890", null, null, null, "nationalId", "invalid")]
    [InlineData("123456789012", null, null, null, "nationalId", "invalid")]
    [InlineData(null, "12ab", null, null, "economicCode", "invalid")]
    [InlineData(null, null, "12345", null, "postalCode", "invalid")]
    [InlineData(null, null, null, "not-an-email", "email", "invalid")]
    public void LegalProfileFormatErrorsNameTheFieldButNeverTheValue(
        string? nationalId, string? economicCode, string? postalCode, string? email, string field, string reason)
    {
        Assert.False(VendorCustomerProfileRules.TryNormalize(
            Profile(nationalId: nationalId, economicCode: economicCode, postalCode: postalCode, email: email),
            VendorCustomerProfileRules.Legal, out _, out var error));
        Assert.Equal(field, error!.Field);
        Assert.Equal(reason, error.Reason);
        Assert.DoesNotContain(nationalId ?? "\u0000", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void InvalidNationalCodeChecksumIsReportedWithoutValue()
    {
        Assert.False(VendorCustomerProfileRules.TryNormalize(Profile(nationalCode: "0499370898"),
            VendorCustomerProfileRules.Individual, out _, out var error));
        Assert.Equal(("nationalCode", VendorCustomerProfileRules.ReasonChecksum), (error!.Field, error.Reason));
        Assert.DoesNotContain("0499370898", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void LegalProfileAcceptsElevenDigitNationalIdAndEconomicCode()
    {
        Assert.True(VendorCustomerProfileRules.TryNormalize(
            Profile(nationalId: "۱۰۱۰۰۰۰۰۰۰۱", economicCode: "411111111111", registrationNumber: "۱۲۳۴"),
            VendorCustomerProfileRules.Legal, out var profile, out _));
        Assert.Equal("10100000001", profile!.NationalId);
        Assert.Equal("411111111111", profile.EconomicCode);
        Assert.Equal("1234", profile.RegistrationNumber);
    }

    [Fact]
    public void UnsupportedCustomerTypeIsRejected()
    {
        Assert.False(VendorCustomerProfileRules.IsSupportedCustomerType("Company"));
        Assert.False(VendorCustomerProfileRules.TryNormalize(Profile(), "Company", out _, out var error));
        Assert.Equal("customerType", error!.Field);
    }

    [Fact]
    public void CompletenessUsesTypeBasedChecklist()
    {
        var none = new VendorCustomerProfileRules.CompletenessFacts(
            VendorCustomerProfileRules.Legal, false, false, false, false, false, false, false, false, false, false);
        var basic = VendorCustomerProfileRules.EvaluateCompleteness(none);
        Assert.Equal(VendorCustomerProfileRules.CompletenessBasic, basic.Completeness);
        Assert.Equal(["nationalId", "economicCode", "contactName", "phoneOrMobile", "email", "province", "city", "address", "postalCode"],
            basic.MissingFields);

        var partial = VendorCustomerProfileRules.EvaluateCompleteness(none with { HasNationalId = true, HasEmail = true });
        Assert.Equal(VendorCustomerProfileRules.CompletenessIncomplete, partial.Completeness);
        Assert.DoesNotContain("nationalId", partial.MissingFields);

        var individual = VendorCustomerProfileRules.EvaluateCompleteness(new VendorCustomerProfileRules.CompletenessFacts(
            VendorCustomerProfileRules.Individual, false, false, true, true, true, true, true, true, true, true));
        Assert.Equal(VendorCustomerProfileRules.CompletenessComplete, individual.Completeness);
        Assert.Empty(individual.MissingFields);

        var legacy = VendorCustomerProfileRules.EvaluateCompleteness(new VendorCustomerProfileRules.CompletenessFacts(
            null, true, true, true, true, true, true, true, true, true, true));
        Assert.Equal(VendorCustomerProfileRules.CompletenessIncomplete, legacy.Completeness);
        Assert.Equal(["customerType"], legacy.MissingFields);
    }

    [Theory]
    [InlineData("CUS", 1, "CUS-0001")]
    [InlineData("INS", 42, "INS-0042")]
    [InlineData("LIC", 12345, "LIC-12345")]
    public void NumberFormat(string prefix, long sequence, string expected) =>
        Assert.Equal(expected, VendorBusinessNumbering.Format(prefix, sequence));

    [Fact]
    public void NextNumberUsesMaxNumericSuffixAndIgnoresNonMatchingValues()
    {
        Assert.Equal("CUS-0001", VendorBusinessNumbering.Next("CUS", []));
        Assert.Equal("CUS-0011", VendorBusinessNumbering.Next("CUS",
            ["CUS-0002", "CUS-0010", "CUS-9A", "IT-0099", "CUS-", "XCUS-0700", "CUS-0003"]));
        // The unique index uses SQL Server's case-insensitive collation, so the prefix is matched the same way.
        Assert.Equal("CUS-0501", VendorBusinessNumbering.Next("CUS", ["CUS-0002", "cus-0500"]));
        Assert.Equal("CUS-10000", VendorBusinessNumbering.Next("CUS", ["CUS-9999"]));
        Assert.Equal("CUS-0004", VendorBusinessNumbering.Next("CUS", ["CUS-0002"], attempt: 1));
        Assert.True(VendorBusinessNumbering.TryParseSequence("CUS", "CUS-000012", out var parsed));
        Assert.Equal(12, parsed);
    }

    [Fact]
    public void InstallationCodeIsNotRepeatedAfterTheVendorDatabaseIsRebuilt()
    {
        // Both start from an empty database, like the first customer before and after a rebuild.
        var before = VendorBusinessNumbering.WithRandomSuffix(VendorBusinessNumbering.Next("INS", [])!);
        var after = VendorBusinessNumbering.WithRandomSuffix(VendorBusinessNumbering.Next("INS", [])!);

        Assert.Matches("^INS-0001-[A-Z2-9]{8}$", before);
        Assert.NotEqual(before, after);
        Assert.True(VendorBusinessMutationRules.IsLicensableInstallationCode(before));
        // The counter keeps running over suffixed and older plain codes.
        Assert.Equal("INS-0002", VendorBusinessNumbering.Next("INS", [before]));
        Assert.Equal("INS-0008", VendorBusinessNumbering.Next("INS", [before, "INS-0007"]));
        // Restoring a customer with the original code is allowed; poisoning the counter through the suffix is not.
        Assert.False(VendorBusinessNumbering.IsReservedExplicitNumber("INS", before));
        Assert.True(VendorBusinessNumbering.IsReservedExplicitNumber("INS", "INS-999999999-ABCDEFGH"));
        Assert.False(VendorBusinessNumbering.TryParseSequence("CUS", "CUS-0001-ABCDEFGH", out _));
    }

    [Fact]
    public void GenerationAndParsingShareTheNineDigitCap()
    {
        Assert.True(VendorBusinessNumbering.TryParseSequence("CUS", "CUS-999999999", out var max));
        Assert.Equal(VendorBusinessNumbering.MaxSequence, max);
        Assert.False(VendorBusinessNumbering.TryParseSequence("CUS", "CUS-1000000000", out _));
        Assert.False(VendorBusinessNumbering.TryParseSequence("CUS", "CUS-1234567890123456789", out _));

        // Explicit values in the server pattern are capped at 6 digits, far below the 9-digit generation
        // ceiling, so no explicit value can exhaust auto-numbering; generation fails clearly at the ceiling.
        Assert.True(VendorBusinessNumbering.IsReservedExplicitNumber("CUS", "CUS-1000000000"));
        Assert.True(VendorBusinessNumbering.IsReservedExplicitNumber("CUS", "CUS-999999999"));
        Assert.True(VendorBusinessNumbering.IsReservedExplicitNumber("CUS", "CUS-1000000"));
        Assert.True(VendorBusinessNumbering.IsReservedExplicitNumber("LIC", "lic-0000001"));
        Assert.False(VendorBusinessNumbering.IsReservedExplicitNumber("CUS", "CUS-999999"));
        Assert.False(VendorBusinessNumbering.IsReservedExplicitNumber("INS", "INS-0042"));
        Assert.False(VendorBusinessNumbering.IsReservedExplicitNumber("CUS", "CUS-12345678901X"));
        Assert.False(VendorBusinessNumbering.IsReservedExplicitNumber("CUS", "IT-12345678901"));
        Assert.False(VendorBusinessNumbering.IsReservedExplicitNumber("CUS", null));
        Assert.Equal("CUS-1000000", VendorBusinessNumbering.Next("CUS", ["CUS-999999"]));
        Assert.Null(VendorBusinessNumbering.Next("CUS", ["CUS-999999999"]));
        Assert.Null(VendorBusinessNumbering.Next("CUS", ["CUS-999999998"], attempt: 1));
        Assert.Equal("CUS-999999999", VendorBusinessNumbering.Next("CUS", ["CUS-999999998"]));
        Assert.Throws<ArgumentOutOfRangeException>(() => VendorBusinessNumbering.Format("CUS", VendorBusinessNumbering.MaxSequence + 1));
    }

    [Fact]
    public void InstallationAndContractDetailRules()
    {
        Assert.True(VendorBusinessDetailRules.IsSupportedDeploymentType("Dedicated"));
        Assert.True(VendorBusinessDetailRules.IsSupportedDeploymentType("Cloud"));
        Assert.False(VendorBusinessDetailRules.IsSupportedDeploymentType("cloud"));
        Assert.True(VendorBusinessDetailRules.TryNormalizeInstallationDetails(
            " erp.example.ir ", "srv-01", "Windows Server 2022", "۱.۲.۳", "Enterprise", "line1\nline2", out var details));
        Assert.Equal("erp.example.ir", details!.Domain);
        Assert.Equal("1.2.3", details.ProductVersion);
        Assert.False(VendorBusinessDetailRules.TryNormalizeInstallationDetails(
            "has space.ir", null, null, null, null, null, out _));

        var end = Now.AddDays(30);
        Assert.True(VendorBusinessDetailRules.TryNormalizeContractDetails(
            "Title", "Subscription", Now, 1250.50m, null, end, out var contract));
        Assert.Equal(1250.50m, contract!.Amount);
        Assert.False(VendorBusinessDetailRules.TryNormalizeContractDetails(null, "Lease", null, null, null, null, out _));
        Assert.False(VendorBusinessDetailRules.TryNormalizeContractDetails(null, null, null, -1m, null, null, out _));
        Assert.False(VendorBusinessDetailRules.TryNormalizeContractDetails(null, null, null, 1.234m, null, null, out _));
        Assert.False(VendorBusinessDetailRules.TryNormalizeContractDetails(null, null, end.AddDays(1), null, null, end, out _));
    }

    private static readonly VendorCustomerSetupRules.ProvisioningOutcome AppliedAck = new(
        "Confirmed", Now, Now, new string('a', 64), "Applied", null);

    private static VendorCustomerSetupRules.SetupEvidence Evidence(
        bool contract = false, bool skipped = false, bool license = false, string? licenseStatus = null,
        int sequence = 0, bool installation = false, bool provisioning = false, DateTimeOffset? signedAt = null,
        VendorCustomerSetupRules.ProvisioningOutcome? outcome = null, bool licenseBound = true) =>
        new(true, contract, skipped, license, licenseStatus, sequence, licenseBound, installation, provisioning, signedAt, outcome);

    [Fact]
    public void VerifiedStepsComeOnlyFromEvidence()
    {
        Assert.Equal([1], VendorCustomerSetupRules.ComputeVerifiedSteps(Evidence()));
        Assert.Equal([1, 2], VendorCustomerSetupRules.ComputeVerifiedSteps(Evidence(skipped: true)));
        Assert.Equal([1, 2, 3, 4], VendorCustomerSetupRules.ComputeVerifiedSteps(
            Evidence(contract: true, license: true, licenseStatus: "Draft", installation: true)));
        // Issued status without a signed sequence is not proof of issuance.
        Assert.DoesNotContain(5, VendorCustomerSetupRules.ComputeVerifiedSteps(
            Evidence(license: true, licenseStatus: "Issued", sequence: 0, installation: true)));
        Assert.Contains(5, VendorCustomerSetupRules.ComputeVerifiedSteps(
            Evidence(license: true, licenseStatus: "Issued", sequence: 1, installation: true)));
        // The issued license must be bound to the wizard's linked installation.
        Assert.DoesNotContain(5, VendorCustomerSetupRules.ComputeVerifiedSteps(
            Evidence(license: true, licenseStatus: "Issued", sequence: 1, installation: true, licenseBound: false)));
        Assert.DoesNotContain(5, VendorCustomerSetupRules.ComputeVerifiedSteps(
            Evidence(license: true, licenseStatus: "Issued", sequence: 1, installation: false)));
        Assert.Equal([1, 3, 4, 5, 6, 7, 8], VendorCustomerSetupRules.ComputeVerifiedSteps(Evidence(
            license: true, licenseStatus: "Issued", sequence: 1, installation: true, provisioning: true,
            signedAt: Now, outcome: AppliedAck)));
    }

    [Theory]
    [InlineData("Confirmed", true, true, true, "Applied", true)]
    [InlineData("Confirmed", true, true, true, "AlreadyApplied", true)]
    [InlineData("Confirmed", true, true, true, "Rejected", false)]
    [InlineData("PendingDelivery", true, true, true, "Applied", false)]
    [InlineData("Confirmed", false, true, true, "Applied", false)]
    [InlineData("Confirmed", true, false, true, "Applied", false)]
    [InlineData("Confirmed", true, true, false, "Applied", false)]
    [InlineData("Failed", true, true, true, "Rejected", false)]
    public void StepEightRequiresARealSuccessfulAcknowledgement(
        string status, bool confirmed, bool acknowledged, bool hasSha, string result, bool expected)
    {
        var outcome = new VendorCustomerSetupRules.ProvisioningOutcome(status, confirmed ? Now : null,
            acknowledged ? Now : null, hasSha ? new string('b', 64) : null, result, null);
        Assert.Equal(expected, VendorCustomerSetupRules.IsSuccessfullyAcknowledged(outcome));
        var steps = VendorCustomerSetupRules.ComputeVerifiedSteps(Evidence(
            license: true, licenseStatus: "Issued", sequence: 1,
            installation: true, provisioning: true, signedAt: Now, outcome: outcome));
        Assert.Equal(expected, steps.Contains(8));
        Assert.Equal(expected, VendorCustomerSetupRules.CanComplete(steps));
    }

    [Theory]
    [InlineData("Issued", 1, true, true)]
    [InlineData("Revoked", 1, true, false)]
    [InlineData("Suspended", 1, true, false)]
    [InlineData("Issued", 1, false, false)]
    public void CompletionRequiresEveryCriticalStepStillVerified(string licenseStatus, int sequence, bool bound, bool expected)
    {
        var steps = VendorCustomerSetupRules.ComputeVerifiedSteps(Evidence(
            license: true, licenseStatus: licenseStatus, sequence: sequence, licenseBound: bound,
            installation: true, provisioning: true, signedAt: Now, outcome: AppliedAck));
        Assert.Contains(8, steps);
        Assert.Equal(expected, VendorCustomerSetupRules.CanComplete(steps));
        Assert.False(VendorCustomerSetupRules.CanComplete([1, 8]));
        // Step 2 (contract) is optional for completion.
        Assert.True(VendorCustomerSetupRules.CanComplete([1, 3, 4, 5, 6, 7, 8]));
    }

    [Fact]
    public void ProvisioningEvidenceRequiresLinkedInstallation()
    {
        var steps = VendorCustomerSetupRules.ComputeVerifiedSteps(Evidence(
            installation: false, provisioning: true, signedAt: Now, outcome: AppliedAck));
        Assert.DoesNotContain(6, steps);
        Assert.DoesNotContain(7, steps);
        Assert.DoesNotContain(8, steps);
    }

    [Fact]
    public void EnteringAStepRequiresAllEarlierCriticalSteps()
    {
        Assert.True(VendorCustomerSetupRules.CanEnterStep(1, []));
        Assert.True(VendorCustomerSetupRules.CanEnterStep(2, [1]));
        // Step 2 (contract) is optional: step 3 needs only step 1.
        Assert.True(VendorCustomerSetupRules.CanEnterStep(3, [1]));
        Assert.False(VendorCustomerSetupRules.CanEnterStep(4, [1]));
        Assert.True(VendorCustomerSetupRules.CanEnterStep(4, [1, 3]));
        Assert.False(VendorCustomerSetupRules.CanEnterStep(6, [1, 3, 4]));
        Assert.True(VendorCustomerSetupRules.CanEnterStep(6, [1, 3, 4, 5]));
        Assert.False(VendorCustomerSetupRules.CanEnterStep(0, [1]));
        Assert.False(VendorCustomerSetupRules.CanEnterStep(9, [1, 2, 3, 4, 5, 6, 7, 8]));
    }

    [Fact]
    public void SoftwareStatusPrecedence()
    {
        var failed = new VendorCustomerSetupRules.ProvisioningOutcome("Failed", Now, Now, null, "Rejected", "x");
        // Ready also covers customers that only have draft licenses/installations (nothing issued, no open setup).
        Assert.Equal("Ready", VendorCustomerSetupRules.ResolveSoftwareStatus(new(false, false, false, null)));
        Assert.Equal("InProgress", VendorCustomerSetupRules.ResolveSoftwareStatus(new(true, false, false, null)));
        Assert.Equal("AwaitingActivation", VendorCustomerSetupRules.ResolveSoftwareStatus(new(false, true, false, null)));
        Assert.Equal("Active", VendorCustomerSetupRules.ResolveSoftwareStatus(new(true, true, true, AppliedAck)));
        Assert.Equal("Failed", VendorCustomerSetupRules.ResolveSoftwareStatus(new(false, true, true, failed)));
        var signerFailure = new VendorCustomerSetupRules.ProvisioningOutcome("AwaitingSigner", null, null, null, null, "signing_failed");
        Assert.Equal("Failed", VendorCustomerSetupRules.ResolveSoftwareStatus(new(true, true, false, signerFailure)));
    }

    [Fact]
    public void SupportStatusAndWarnings()
    {
        Assert.Equal("None", VendorCustomerSetupRules.ResolveSupportStatus([], Now));
        Assert.Equal("None", VendorCustomerSetupRules.ResolveSupportStatus([null], Now));
        Assert.Equal("Expired", VendorCustomerSetupRules.ResolveSupportStatus([Now.AddDays(-1)], Now));
        Assert.Equal("Active", VendorCustomerSetupRules.ResolveSupportStatus([Now.AddDays(-1), Now.AddDays(1)], Now));

        DateTimeOffset[] expiries = [Now.AddDays(-2), Now.AddDays(10), Now.AddDays(90)];
        Assert.Equal(Now.AddDays(10), VendorCustomerSetupRules.NearestLicenseExpiry(expiries, Now));
        Assert.Null(VendorCustomerSetupRules.NearestLicenseExpiry([Now.AddDays(-1)], Now));

        Assert.Equal(["support_expired", "license_expiring_soon", "license_expired", "no_contract", "profile_incomplete"],
            VendorCustomerSetupRules.ResolveWarnings("Expired", expiries, 0, "Basic", Now));
        Assert.Empty(VendorCustomerSetupRules.ResolveWarnings("Active", [Now.AddDays(90)], 1, "Complete", Now));
    }
}
