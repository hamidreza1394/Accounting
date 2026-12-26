using Faranou.Vendor.Persistence.Auditing;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorAuditChainVerifierTests
{
    [Fact]
    public void InstallationConfirmationMetadata_KeepsBothEvidenceIdentifiers()
    {
        // D-173 §4: the recorded confirmation must stay traceable to the installation and to the
        // accepted registration (evidence) row, so both identifiers are approved metadata keys and
        // survive the canonical writer.
        const string json =
            "{\"registrationId\":\"6f0e4c1a-3b2d-4f5a-8c9d-0a1b2c3d4e5f\",\"to\":\"Confirmed\"," +
            "\"installationId\":\"INS-000042\",\"field\":\"lockInstallation\",\"from\":\"Unconfirmed\"}";

        Assert.True(VendorAuditMetadata.TryNormalize(json, out var normalized));
        Assert.Equal(
            "{\"field\":\"lockInstallation\",\"from\":\"Unconfirmed\",\"installationId\":\"INS-000042\"," +
            "\"registrationId\":\"6f0e4c1a-3b2d-4f5a-8c9d-0a1b2c3d4e5f\",\"to\":\"Confirmed\"}",
            normalized);
        Assert.True(normalized!.Length <= VendorAuditMetadata.MaxJsonChars);
        Assert.True(VendorAuditMetadata.IsApproved(normalized));
        // Nothing else may ride along: the allow-list stays closed.
        Assert.False(VendorAuditMetadata.TryNormalize("{\"installationId\":\"INS-1\",\"password\":\"x\"}", out _));
        Assert.False(VendorAuditMetadata.TryNormalize("{\"registrationId\":\"\"}", out _));
        Assert.False(VendorAuditMetadata.TryNormalize($"{{\"installationId\":\"{new string('a', 65)}\"}}", out _));
    }

    [Fact]
    public void VerifyRejectsFreeFormMetadataEvenBeforeHashValidation()
    {
        var auditEvent = new VendorAuditEvent
        {
            Id = Guid.NewGuid(),
            OccurredAtUtc = DateTimeOffset.UtcNow,
            ActionCode = "test.audit-event",
            SubjectType = "VendorAdminUser",
            SubjectId = Guid.NewGuid().ToString("N"),
            PreviousHash = VendorAuditChainVerifier.GenesisHash,
            EventHash = new string('0', 64),
            MetadataJson = "{\"password\":\"must-never-be-accepted\"}"
        };

        var result = VendorAuditChainVerifier.Verify([auditEvent]);

        Assert.False(result.IsValid);
        Assert.Equal("invalid-event-fields-or-unapproved-metadata", result.FailureCode);
        Assert.Null(result.HeadHash);
    }

    [Fact]
    public void VerifyRejectsUnknownHashVersionFailClosed()
    {
        var auditEvent = new VendorAuditEvent
        {
            Id = Guid.NewGuid(),
            HashVersion = 99,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            ActionCode = "auth.admin-disabled",
            SubjectType = "VendorAdminUser",
            SubjectId = Guid.NewGuid().ToString("N"),
            PreviousHash = VendorAuditChainVerifier.GenesisHash,
            EventHash = new string('0', 64)
        };

        var result = VendorAuditChainVerifier.Verify([auditEvent]);

        Assert.False(result.IsValid);
        Assert.Equal("unsupported-hash-version", result.FailureCode);
        Assert.Null(result.HeadHash);
    }

    [Fact]
    public void VerifyRejectsNonOpaqueSubjectIdentifiers()
    {
        var auditEvent = new VendorAuditEvent
        {
            Id = Guid.NewGuid(),
            OccurredAtUtc = DateTimeOffset.UtcNow,
            ActionCode = "auth.admin-disabled",
            SubjectType = "VendorAdminUser",
            SubjectId = "operator@example.com",
            PreviousHash = VendorAuditChainVerifier.GenesisHash,
            EventHash = new string('0', 64)
        };

        var result = VendorAuditChainVerifier.Verify([auditEvent]);

        Assert.False(result.IsValid);
        Assert.Equal("invalid-event-fields-or-unapproved-metadata", result.FailureCode);
    }
}
