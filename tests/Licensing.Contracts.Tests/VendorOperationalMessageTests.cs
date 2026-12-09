using System.Security.Cryptography;
using System.Text;
using Faranou.Licensing.Contracts;
using Xunit;

namespace Licensing.Contracts.Tests;

public sealed class VendorOperationalMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
    private const string CustomerReference = "customer-001";
    private const string InstallationId = "installation-001";
    private const string CommandId = "11111111-1111-1111-1111-111111111111";
    private const string LicenseId = "22222222-2222-2222-2222-222222222222";
    private const string ReportId = "33333333-3333-3333-3333-333333333333";
    private const string CommandNonce = "nonce-0123456789abcdefghijklmnopqrstuv";
    private const string VendorKeyId = "vendor-command-key-001";
    private const string CustomerKeyId = "customer-ack-key-001";

    [Fact]
    public void ValidCommand_VerifiesSignatureAndParsesCanonicalPayload()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand());

        var valid = VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error);

        Assert.True(valid, error);
        Assert.NotNull(payload);
        Assert.Equal(VendorOperationalCommandValidator.ActionLock, payload!.Action);
        Assert.Equal(7, payload.Sequence);
        Assert.Equal("company-ref-0001", payload.CompanyReference);
        Assert.Equal(3, payload.LicenseSequence);
    }

    [Fact]
    public void TamperedCommand_IsRejectedBeforeParsing()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand()) with { PayloadJson = "not-json" };

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_signature_invalid", error);
    }

    [Fact]
    public void CommandSignedByUntrustedKey_IsRejected()
    {
        using var trusted = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var attacker = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(attacker, SampleCommand());

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, trusted.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_signature_invalid", error);
    }

    [Fact]
    public void ExpiredCommand_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand() with { ExpiresAtUtc = Now.AddMinutes(-1) });

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void FutureIssuedCommand_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand() with
        {
            IssuedAtUtc = Now.AddMinutes(5),
            ExpiresAtUtc = Now.AddHours(2)
        });

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void NonCanonicalCommand_IsRejectedEvenWhenSignedByTrustedKey()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var canonical = VendorOperationalCommandValidator.Serialize(SampleCommand());
        var nonCanonical = canonical.Replace("\"action\":", "\"action\": ", StringComparison.Ordinal);
        Assert.NotEqual(canonical, nonCanonical);
        var envelope = new VendorOperationalCommandEnvelope(
            1, VendorKeyId, LicenseAlgorithms.EcdsaP256Sha256, nonCanonical, SignJson(key, nonCanonical));

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_noncanonical", error);
    }

    [Fact]
    public void UnknownCommandAction_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand() with { Action = "delete" });

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void CommandWithNonPositiveSequence_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand() with { Sequence = 0 });

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void CommandWithIncompleteLicenseBinding_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand() with { LicenseSequence = null });

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void CommandWithUnknownJsonMember_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var canonical = VendorOperationalCommandValidator.Serialize(SampleCommand());
        var injected = canonical.Replace("{", "{\"unexpected\":1,", StringComparison.Ordinal);
        var envelope = new VendorOperationalCommandEnvelope(
            1, VendorKeyId, LicenseAlgorithms.EcdsaP256Sha256, injected, SignJson(key, injected));

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void ValidAcknowledgement_VerifiesAllCommandBindings()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var commandJson = VendorOperationalCommandValidator.Serialize(SampleCommand());
        var payloadSha = VendorOperationalCommandValidator.ComputePayloadSha256(commandJson);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha));

        var valid = VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce, payloadSha,
            CustomerReference, InstallationId, Now, out var acknowledgement, out var error);

        Assert.True(valid, error);
        Assert.NotNull(acknowledgement);
        Assert.Equal(VendorCommandAcknowledgementValidator.ResultApplied, acknowledgement!.Result);
        Assert.Equal(payloadSha, VendorOperationalCommandValidator.ComputePayloadSha256(commandJson));
    }

    [Fact]
    public void AcknowledgementForAnotherCommand_IsRejectedAsBindingMismatch()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payloadSha = new string('a', 64);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha));

        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 8, CommandNonce, payloadSha,
            CustomerReference, InstallationId, Now, out var acknowledgement, out var error));
        Assert.Null(acknowledgement);
        Assert.Equal("vendor_command_acknowledgement_binding_mismatch", error);
    }

    [Fact]
    public void AcknowledgementForAnotherInstallation_IsRejectedAsBindingMismatch()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payloadSha = new string('b', 64);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha));

        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce, payloadSha,
            CustomerReference, "installation-002", Now, out var acknowledgement, out var error));
        Assert.Null(acknowledgement);
        Assert.Equal("vendor_command_acknowledgement_binding_mismatch", error);
    }

    [Fact]
    public void RejectedAcknowledgement_RequiresErrorCode()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payloadSha = new string('c', 64);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha) with
        {
            Result = VendorCommandAcknowledgementValidator.ResultRejected,
            ErrorCode = null
        });

        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce, payloadSha,
            CustomerReference, InstallationId, Now, out var acknowledgement, out var error));
        Assert.Null(acknowledgement);
        Assert.Equal("vendor_command_acknowledgement_payload_invalid", error);
    }

    [Fact]
    public void TamperedAcknowledgement_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payloadSha = new string('d', 64);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha)) with
        {
            AcknowledgementJson = "{\"schemaVersion\":1}"
        };

        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce, payloadSha,
            CustomerReference, InstallationId, Now, out var acknowledgement, out var error));
        Assert.Null(acknowledgement);
        Assert.Equal("vendor_command_acknowledgement_signature_invalid", error);
    }

    [Fact]
    public void ValidUsageReport_VerifiesSignatureAndSortsCompaniesCanonically()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignReport(customerKey, SampleReport());

        var valid = CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var report, out var error);

        Assert.True(valid, error);
        Assert.NotNull(report);
        Assert.Equal(2, report!.Companies.Count);
        Assert.Equal("company-ref-0001", report.Companies[0].CompanyReference);
        Assert.Equal("company-ref-0002", report.Companies[1].CompanyReference);
        Assert.Equal(25, report.MaxConcurrentSessions);
        // Session capacity is independent of per-company user capacity: this signed report may
        // legitimately carry maxConcurrentSessions (25) greater than maxUsers (20).
        var firstCompany = report.Companies.Single(item => item.CompanyReference == "company-ref-0002");
        Assert.Equal(12, firstCompany.ActiveUsers);
        Assert.Equal(20, firstCompany.MaxUsers);
        Assert.Equal(7, firstCompany.ActiveSessions);
        Assert.Equal(25, firstCompany.MaxConcurrentSessions);
        Assert.NotNull(report.Environment);
        Assert.Equal(CustomerInstallationStates.Active, report.InstallationState);
    }

    [Fact]
    public void TamperedUsageReport_IsRejectedBeforeParsing()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignReport(customerKey, SampleReport()) with { ReportJson = "{not-json" };

        Assert.False(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var report, out var error));
        Assert.Null(report);
        Assert.Equal("usage_report_signature_invalid", error);
    }

    [Fact]
    public void UnsortedUsageReportCompanies_AreRejectedAsNonCanonical()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var canonical = CustomerUsageReportValidator.Serialize(SampleReport());
        var unsorted = SwapFirstTwoCompanies(canonical);
        Assert.NotEqual(canonical, unsorted);
        var envelope = new CustomerUsageReportEnvelope(
            1, CustomerKeyId, LicenseAlgorithms.EcdsaP256Sha256, unsorted, SignJson(customerKey, unsorted));

        Assert.False(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var report, out var error));
        Assert.Null(report);
        Assert.Equal("usage_report_payload_noncanonical", error);
    }

    [Fact]
    public void UsageReportWithUnknownJsonMember_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var canonical = CustomerUsageReportValidator.Serialize(SampleReport());
        var injected = canonical.Replace("{", "{\"passwordHash\":\"x\",", StringComparison.Ordinal);
        var envelope = new CustomerUsageReportEnvelope(
            1, CustomerKeyId, LicenseAlgorithms.EcdsaP256Sha256, injected, SignJson(customerKey, injected));

        Assert.False(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var report, out var error));
        Assert.Null(report);
        Assert.Equal("usage_report_payload_invalid", error);
    }

    [Fact]
    public void UsageReportWithNegativeUsage_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var report = SampleReport();
        var companies = report.Companies.ToArray();
        companies[0] = companies[0] with { ActiveUsers = -1 };
        var envelope = SignReport(customerKey, report with { Companies = companies });

        Assert.False(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("usage_report_payload_invalid", error);
    }

    [Fact]
    public void UsageReportWithInvalidHardwareFingerprint_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var report = SampleReport() with
        {
            Environment = new CustomerEnvironmentSnapshot(
                "not-a-sha256", "x64", null, null, null, null, null, null, null, null, null)
        };
        var envelope = SignReport(customerKey, report);

        Assert.False(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("usage_report_payload_invalid", error);
    }

    [Fact]
    public void UsageReportWithUnknownInstallationState_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignReport(customerKey, SampleReport() with { InstallationState = "unknown" });

        Assert.False(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var parsed, out var error));
        Assert.Null(parsed);
        Assert.Equal("usage_report_payload_invalid", error);
    }

    [Theory]
    [InlineData(VendorMessageDeliveryState.Created, VendorMessageDeliveryState.Issued, true)]
    [InlineData(VendorMessageDeliveryState.Issued, VendorMessageDeliveryState.Delivered, true)]
    [InlineData(VendorMessageDeliveryState.Issued, VendorMessageDeliveryState.Imported, true)]
    [InlineData(VendorMessageDeliveryState.Delivered, VendorMessageDeliveryState.Imported, true)]
    [InlineData(VendorMessageDeliveryState.Imported, VendorMessageDeliveryState.Validated, true)]
    [InlineData(VendorMessageDeliveryState.Validated, VendorMessageDeliveryState.Applied, true)]
    [InlineData(VendorMessageDeliveryState.Applied, VendorMessageDeliveryState.Acknowledged, true)]
    [InlineData(VendorMessageDeliveryState.Issued, VendorMessageDeliveryState.Applied, false)]
    [InlineData(VendorMessageDeliveryState.Created, VendorMessageDeliveryState.Acknowledged, false)]
    [InlineData(VendorMessageDeliveryState.Imported, VendorMessageDeliveryState.Acknowledged, false)]
    [InlineData(VendorMessageDeliveryState.Applied, VendorMessageDeliveryState.Rejected, false)]
    [InlineData(VendorMessageDeliveryState.Acknowledged, VendorMessageDeliveryState.Superseded, false)]
    [InlineData(VendorMessageDeliveryState.Rejected, VendorMessageDeliveryState.Issued, false)]
    public void DeliveryStateTransitions_FollowContract(
        VendorMessageDeliveryState from, VendorMessageDeliveryState to, bool expected)
    {
        Assert.Equal(expected, VendorMessageDeliveryStates.CanTransition(from, to));
    }

    [Fact]
    public void TerminalDeliveryStates_AreTerminal()
    {
        Assert.True(VendorMessageDeliveryStates.IsTerminal(VendorMessageDeliveryState.Acknowledged));
        Assert.True(VendorMessageDeliveryStates.IsTerminal(VendorMessageDeliveryState.Rejected));
        Assert.True(VendorMessageDeliveryStates.IsTerminal(VendorMessageDeliveryState.Expired));
        Assert.True(VendorMessageDeliveryStates.IsTerminal(VendorMessageDeliveryState.Superseded));
        Assert.False(VendorMessageDeliveryStates.IsTerminal(VendorMessageDeliveryState.Applied));
    }

    [Fact]
    public void OversizedSignature_IsRejectedBeforeDecoding()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand()) with { SignatureBase64 = new string('A', 4096) };

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_envelope_invalid", error);
    }

    [Fact]
    public void CommandVerifiedWithAnotherCurve_IsRejectedAsTrustedKeyInvalid()
    {
        using var trusted = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        using var signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(signer, SampleCommand());

        Assert.False(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, trusted.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_trusted_key_invalid", error);
    }

    [Theory]
    [InlineData("nonce")]
    [InlineData("reason")]
    public void TrailingLineFeed_IsRejected(string field)
    {
        var command = field == "nonce"
            ? SampleCommand() with { Nonce = CommandNonce + "\n" }
            : SampleCommand() with { ReasonCode = "payment_overdue\n" };

        Assert.False(VendorOperationalCommandValidator.TryValidatePayload(
            VendorOperationalCommandValidator.Serialize(command), Now, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void CommandWithOpaqueLicenseId_IsAccepted()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignCommand(key, SampleCommand() with { LicenseId = "license-2026-0001" });

        Assert.True(VendorOperationalCommandValidator.TryValidateAndVerify(
            envelope, key.ExportSubjectPublicKeyInfo(), Now, out var payload, out var error), error);
        Assert.Equal("license-2026-0001", payload!.LicenseId);
    }

    [Fact]
    public void CommandValidation_DoesNotOverflowNearMaximumTimestamp()
    {
        var json = VendorOperationalCommandValidator.Serialize(SampleCommand());

        Assert.False(VendorOperationalCommandValidator.TryValidatePayload(
            json, DateTimeOffset.MaxValue, out var payload, out var error));
        Assert.Null(payload);
        Assert.Equal("vendor_command_payload_invalid", error);
    }

    [Fact]
    public void AcknowledgementWithChangedPayloadHash_IsRejectedAsBindingMismatch()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var commandJson = VendorOperationalCommandValidator.Serialize(SampleCommand());
        var payloadSha = VendorOperationalCommandValidator.ComputePayloadSha256(commandJson);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha));

        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce,
            new string('e', 64), CustomerReference, InstallationId, Now,
            out var acknowledgement, out var error));
        Assert.Null(acknowledgement);
        Assert.Equal("vendor_command_acknowledgement_binding_mismatch", error);
    }

    [Fact]
    public void RejectedAcknowledgement_WithAllowedErrorCode_IsAccepted()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payloadSha = new string('f', 64);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha) with
        {
            Result = VendorCommandAcknowledgementValidator.ResultRejected,
            ErrorCode = "vendor_command_apply_failed"
        });

        Assert.True(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce, payloadSha,
            CustomerReference, InstallationId, Now, out var acknowledgement, out var error), error);
        Assert.Equal("vendor_command_apply_failed", acknowledgement!.ErrorCode);
    }

    [Fact]
    public void RejectedAcknowledgement_WithFreeTextErrorCode_IsRejected()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payloadSha = new string('f', 64);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha) with
        {
            Result = VendorCommandAcknowledgementValidator.ResultRejected,
            ErrorCode = "System.NullReferenceException at CustomerHost.Apply()"
        });

        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce, payloadSha,
            CustomerReference, InstallationId, Now, out var acknowledgement, out var error));
        Assert.Null(acknowledgement);
        Assert.Equal("vendor_command_acknowledgement_payload_invalid", error);
    }

    [Fact]
    public void AcknowledgementValidation_DoesNotOverflowNearMaximumTimestamp()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var payloadSha = new string('a', 64);
        var envelope = SignAcknowledgement(customerKey, SampleAcknowledgement(payloadSha));

        Assert.True(VendorCommandAcknowledgementValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), CommandId, 7, CommandNonce, payloadSha,
            CustomerReference, InstallationId, DateTimeOffset.MaxValue,
            out var acknowledgement, out var error), error);
        Assert.NotNull(acknowledgement);
    }

    [Fact]
    public void UsageReportWithOpaqueLicenseId_IsAccepted()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignReport(customerKey, SampleReport() with { LicenseId = "license-2026-0001" });

        Assert.True(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var report, out var error), error);
        Assert.Equal("license-2026-0001", report!.LicenseId);
    }

    [Fact]
    public void UsageReportValidation_DoesNotOverflowNearMaximumTimestamp()
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignReport(customerKey, SampleReport());

        Assert.True(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), DateTimeOffset.MaxValue,
            out var report, out var error), error);
        Assert.NotNull(report);
    }

    [Theory]
    [InlineData(1, "192.168.1.10")]
    [InlineData(2, "10.0.0.7")]
    [InlineData(4, "192.168.1.10")]
    [InlineData(5, "2001:db8::1")]
    [InlineData(6, "fe80::1")]
    [InlineData(7, "00:1A:2B:3C:4D:5E")]
    [InlineData(8, "aa-bb-cc-dd-ee-ff")]
    [InlineData(9, "192.168.1.10")]
    [InlineData(10, "2001:0db8:0000:0000:0000:0000:0000:0001")]
    public void UsageReportEnvironment_RejectsNetworkAddressesInEveryTextField(int fieldIndex, string address)
    {
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = SignReport(customerKey, SampleReport() with { Environment = EnvironmentWith(fieldIndex, address) });

        Assert.False(CustomerUsageReportValidator.TryValidateAndVerify(
            envelope, customerKey.ExportSubjectPublicKeyInfo(), Now, out var report, out var error));
        Assert.Null(report);
        Assert.Equal("usage_report_payload_invalid", error);
    }

    [Theory]
    [InlineData(999, 7)]
    [InlineData(999, 1)]
    [InlineData(1, 999)]
    [InlineData(-1, 8)]
    public void UndefinedDeliveryStates_NeverTransition(int from, int to)
    {
        Assert.False(VendorMessageDeliveryStates.CanTransition(
            (VendorMessageDeliveryState)from, (VendorMessageDeliveryState)to));
        Assert.False(VendorMessageDeliveryStates.IsTerminal((VendorMessageDeliveryState)from));
    }

    private static CustomerEnvironmentSnapshot EnvironmentWith(int fieldIndex, string value)
    {
        var fields = new object?[]
        {
            new string('a', 64), "x64", "8 vCPU", 32, "SSD 512 GB", "Windows Server 2022",
            ".NET 10.0.0", "20261116070805", "1.0.0", "1", "running"
        };
        fields[fieldIndex] = value;
        return new CustomerEnvironmentSnapshot(
            (string)fields[0]!,
            (string?)fields[1],
            (string?)fields[2],
            (int?)fields[3],
            (string?)fields[4],
            (string?)fields[5],
            (string?)fields[6],
            (string?)fields[7],
            (string?)fields[8],
            (string?)fields[9],
            (string?)fields[10]);
    }

    private static VendorOperationalCommandPayload SampleCommand() => new(
        1,
        CommandId,
        7,
        CustomerReference,
        InstallationId,
        VendorOperationalCommandValidator.ActionLock,
        "payment_overdue",
        "قفل به علت عدم پرداخت",
        "CASE-2026-0001",
        Now.AddMinutes(-5),
        Now.AddHours(24),
        CommandNonce,
        "company-ref-0001",
        LicenseId,
        3);

    private static VendorCommandAcknowledgement SampleAcknowledgement(string payloadSha256) => new(
        1,
        CommandId,
        7,
        CommandNonce,
        payloadSha256,
        CustomerReference,
        InstallationId,
        VendorCommandAcknowledgementValidator.ResultApplied,
        Now.AddMinutes(-1),
        null);

    private static CustomerUsageReport SampleReport() => new(
        1,
        ReportId,
        4,
        CustomerReference,
        InstallationId,
        Now.AddMinutes(-2),
        "1.4.2",
        CustomerUsageReportValidator.DeploymentDedicated,
        CustomerUsageReportValidator.ConnectionOffline,
        "valid",
        CustomerInstallationStates.Active,
        LicenseId,
        3,
        25,
        new[]
        {
            new CustomerCompanyUsage("company-ref-0002", 12, 20, 7, 25, new[] { "sales", "finance" }),
            new CustomerCompanyUsage("company-ref-0001", 5, 10, 3, null, new[] { "finance" })
        },
        new CustomerEnvironmentSnapshot(
            new string('a', 64),
            "x64",
            "8 vCPU",
            32,
            "SSD 512 GB",
            "Windows Server 2022",
            ".NET 10.0.0",
            "20261116070805",
            "1.0.0",
            "1",
            "running"),
        Now.AddDays(-1));

    private static VendorOperationalCommandEnvelope SignCommand(
        ECDsa key, VendorOperationalCommandPayload payload)
    {
        var json = VendorOperationalCommandValidator.Serialize(payload);
        return new VendorOperationalCommandEnvelope(
            1, VendorKeyId, LicenseAlgorithms.EcdsaP256Sha256, json, SignJson(key, json));
    }

    [Fact]
    public void ValidAcknowledgementV2_VerifiesAllBindingsAndProcessingTimings()
    {
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var command = SampleCommand();
        var commandEnvelope = SignCommand(vendorKey, command);
        var commandHash = VendorOperationalCommandValidator.ComputePayloadSha256(commandEnvelope.PayloadJson);
        var ackId = "44444444-4444-4444-4444-444444444444";
        var tenantId = "55555555-5555-5555-5555-555555555555";
        var started = Now.AddMilliseconds(-45);
        var completed = Now;

        var ackV2 = new VendorCommandAcknowledgementV2(
            SchemaVersion: VendorCommandAcknowledgementValidator.SchemaVersionV2,
            AcknowledgementId: ackId,
            CommandId: command.CommandId,
            TenantId: tenantId,
            CustomerReference: command.CustomerReference,
            InstallationId: command.InstallationId,
            LicenseId: command.LicenseId,
            CompanyReference: command.CompanyReference,
            Action: command.Action,
            Sequence: command.Sequence,
            CommandNonce: command.Nonce,
            CommandHash: commandHash,
            Result: VendorCommandAcknowledgementValidator.ResultApplied,
            ProcessingStartedAtUtc: started,
            ProcessingCompletedAtUtc: completed,
            ProcessingMilliseconds: 45,
            ErrorCode: null);

        var ackEnvelope = SignAcknowledgementV2(customerKey, ackV2);

        var ok = VendorCommandAcknowledgementValidator.TryValidateAndVerifyAnyVersion(
            ackEnvelope,
            customerKey.ExportSubjectPublicKeyInfo(),
            command.CommandId,
            command.Sequence,
            command.Nonce,
            commandHash,
            command.CustomerReference,
            command.InstallationId,
            command.CompanyReference,
            command.LicenseId,
            command.Action,
            Now,
            out var verified,
            out var error);

        Assert.True(ok, error);
        Assert.NotNull(verified);
        Assert.Equal(2, verified!.SchemaVersion);
        Assert.Equal(ackId, verified.AcknowledgementId);
        Assert.Equal(tenantId, verified.TenantId);
        Assert.Equal(45L, verified.ProcessingMilliseconds);
        Assert.Equal(VendorCommandAcknowledgementValidator.ResultApplied, verified.Result);
        Assert.Null(verified.ErrorCode);
    }

    [Fact]
    public void AcknowledgementV2_RejectsInvalidTimingMissingTenantOrMismatchedBindings()
    {
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var command = SampleCommand();
        var commandEnvelope = SignCommand(vendorKey, command);
        var commandHash = VendorOperationalCommandValidator.ComputePayloadSha256(commandEnvelope.PayloadJson);
        var validAck = new VendorCommandAcknowledgementV2(
            SchemaVersion: VendorCommandAcknowledgementValidator.SchemaVersionV2,
            AcknowledgementId: "44444444-4444-4444-4444-444444444444",
            CommandId: command.CommandId,
            TenantId: "55555555-5555-5555-5555-555555555555",
            CustomerReference: command.CustomerReference,
            InstallationId: command.InstallationId,
            LicenseId: command.LicenseId,
            CompanyReference: command.CompanyReference,
            Action: command.Action,
            Sequence: command.Sequence,
            CommandNonce: command.Nonce,
            CommandHash: commandHash,
            Result: VendorCommandAcknowledgementValidator.ResultApplied,
            ProcessingStartedAtUtc: Now.AddMilliseconds(-50),
            ProcessingCompletedAtUtc: Now,
            ProcessingMilliseconds: 50,
            ErrorCode: null);

        // Missing TenantId on Applied is rejected.
        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
            SignAcknowledgementV2(customerKey, validAck with { TenantId = null }),
            customerKey.ExportSubjectPublicKeyInfo(),
            command.CommandId, command.Sequence, command.Nonce, commandHash,
            command.CustomerReference, command.InstallationId, command.CompanyReference, command.LicenseId, command.Action,
            Now, out _, out var missingTenantErr));
        Assert.Equal("vendor_command_acknowledgement_payload_invalid", missingTenantErr);

        // Inconsistent ProcessingMilliseconds is rejected.
        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
            SignAcknowledgementV2(customerKey, validAck with { ProcessingMilliseconds = 9999 }),
            customerKey.ExportSubjectPublicKeyInfo(),
            command.CommandId, command.Sequence, command.Nonce, commandHash,
            command.CustomerReference, command.InstallationId, command.CompanyReference, command.LicenseId, command.Action,
            Now, out _, out var badTimingErr));
        Assert.Equal("vendor_command_acknowledgement_payload_invalid", badTimingErr);

        // Failed & Expired outcomes require allow-listed error codes.
        var failedAck = validAck with
        {
            Result = VendorCommandAcknowledgementValidator.ResultFailed,
            ErrorCode = "vendor_command_apply_failed"
        };
        Assert.True(VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
            SignAcknowledgementV2(customerKey, failedAck),
            customerKey.ExportSubjectPublicKeyInfo(),
            command.CommandId, command.Sequence, command.Nonce, commandHash,
            command.CustomerReference, command.InstallationId, command.CompanyReference, command.LicenseId, command.Action,
            Now, out var verifiedFailed, out _));
        Assert.Equal(VendorCommandAcknowledgementValidator.ResultFailed, verifiedFailed!.Result);

        // Mismatched Action fails closed with binding mismatch.
        Assert.False(VendorCommandAcknowledgementValidator.TryValidateAndVerifyV2(
            SignAcknowledgementV2(customerKey, validAck with { Action = VendorOperationalCommandValidator.ActionUnlock }),
            customerKey.ExportSubjectPublicKeyInfo(),
            command.CommandId, command.Sequence, command.Nonce, commandHash,
            command.CustomerReference, command.InstallationId, command.CompanyReference, command.LicenseId, command.Action,
            Now, out _, out var actionMismatchErr));
        Assert.Equal("vendor_command_acknowledgement_binding_mismatch", actionMismatchErr);
    }

    [Fact]
    public void TryValidateAndVerifyAnyVersion_MaintainsV1BackwardCompatibility()
    {
        using var vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var customerKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var command = SampleCommand();
        var commandEnvelope = SignCommand(vendorKey, command);
        var commandHash = VendorOperationalCommandValidator.ComputePayloadSha256(commandEnvelope.PayloadJson);

        var ackV1 = new VendorCommandAcknowledgement(
            SchemaVersion: VendorCommandAcknowledgementValidator.CurrentSchemaVersion,
            CommandId: command.CommandId,
            CommandSequence: command.Sequence,
            CommandNonce: command.Nonce,
            CommandPayloadSha256: commandHash,
            CustomerReference: command.CustomerReference,
            InstallationId: command.InstallationId,
            Result: VendorCommandAcknowledgementValidator.ResultApplied,
            ProcessedAtUtc: Now,
            ErrorCode: null);

        var ok = VendorCommandAcknowledgementValidator.TryValidateAndVerifyAnyVersion(
            SignAcknowledgement(customerKey, ackV1),
            customerKey.ExportSubjectPublicKeyInfo(),
            command.CommandId,
            command.Sequence,
            command.Nonce,
            commandHash,
            command.CustomerReference,
            command.InstallationId,
            command.CompanyReference,
            command.LicenseId,
            command.Action,
            Now,
            out var verified,
            out var error);

        Assert.True(ok, error);
        Assert.NotNull(verified);
        Assert.Equal(1, verified!.SchemaVersion);
        Assert.Null(verified.AcknowledgementId);
        Assert.Equal(VendorCommandAcknowledgementValidator.ResultApplied, verified.Result);
    }

    private static VendorCommandAcknowledgementEnvelope SignAcknowledgementV2(
        ECDsa key, VendorCommandAcknowledgementV2 acknowledgement)
    {
        var json = VendorCommandAcknowledgementValidator.SerializeV2(acknowledgement);
        return new VendorCommandAcknowledgementEnvelope(
            VendorCommandAcknowledgementValidator.FormatVersionV2,
            CustomerKeyId,
            LicenseAlgorithms.EcdsaP256Sha256,
            json,
            SignJson(key, json));
    }

    private static VendorCommandAcknowledgementEnvelope SignAcknowledgement(
        ECDsa key, VendorCommandAcknowledgement acknowledgement)
    {
        var json = VendorCommandAcknowledgementValidator.Serialize(acknowledgement);
        return new VendorCommandAcknowledgementEnvelope(
            1, CustomerKeyId, LicenseAlgorithms.EcdsaP256Sha256, json, SignJson(key, json));
    }

    private static CustomerUsageReportEnvelope SignReport(ECDsa key, CustomerUsageReport report)
    {
        var json = CustomerUsageReportValidator.Serialize(report);
        return new CustomerUsageReportEnvelope(
            1, CustomerKeyId, LicenseAlgorithms.EcdsaP256Sha256, json, SignJson(key, json));
    }

    private static string SignJson(ECDsa key, string json) =>
        Convert.ToBase64String(key.SignData(
            Encoding.UTF8.GetBytes(json),
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

    /// <summary>
    /// Returns a byte-different but still well-formed report JSON whose two company objects are
    /// swapped, so the signature is valid while the canonical order is violated.
    /// </summary>
    private static string SwapFirstTwoCompanies(string canonicalJson)
    {
        const string marker = "\"companies\":[";
        var markerIndex = canonicalJson.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(markerIndex >= 0, "companies array not found");
        var arrayStart = markerIndex + marker.Length - 1;

        var depth = 0;
        var inString = false;
        var escaped = false;
        var elementStart = -1;
        var arrayEnd = -1;
        var elements = new List<(int Start, int End)>();
        for (var index = arrayStart; index < canonicalJson.Length; index++)
        {
            var character = canonicalJson[index];
            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (character == '\\')
                {
                    escaped = true;
                }
                else if (character == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (character == '"')
            {
                inString = true;
                continue;
            }

            if (character is '[' or '{')
            {
                if (depth == 1)
                    elementStart = index;
                depth++;
                continue;
            }

            if (character is ']' or '}')
            {
                if (depth == 2 && elementStart >= 0)
                {
                    elements.Add((elementStart, index + 1));
                    elementStart = -1;
                }

                depth--;
                if (depth == 0)
                {
                    arrayEnd = index;
                    break;
                }
            }
        }

        Assert.True(arrayEnd > arrayStart, "companies array end not found");
        Assert.Equal(2, elements.Count);
        var first = canonicalJson[elements[0].Start..elements[0].End];
        var second = canonicalJson[elements[1].Start..elements[1].End];
        return canonicalJson[..elements[0].Start] + second + "," + first + canonicalJson[elements[1].End..];
    }
}
