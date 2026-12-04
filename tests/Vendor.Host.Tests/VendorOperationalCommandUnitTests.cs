using System.Security.Cryptography;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence.Domain;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

public sealed class VendorOperationalCommandUnitTests
{
    [Fact]
    public void RulesAcceptValidLockAndUnlockRequestsAndRejectInvalidFields()
    {
        var customerId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var licenseId = Guid.NewGuid();

        var valid = new CreateVendorOperationalCommandRequest(
            CustomerId: customerId,
            InstallationId: installationId,
            Action: "lock",
            ReasonCode: "non_payment",
            ReasonNote: "  Invoice overdue 60 days  ",
            ReferenceDocument: "INV-1405-0092",
            LifetimeHours: 48,
            CompanyReference: Guid.NewGuid().ToString("D"),
            LicenseId: licenseId,
            SupersedeOpenCommands: false);

        Assert.Null(VendorOperationalCommandRules.ValidateCreate(valid, out var normalized));
        Assert.NotNull(normalized);
        Assert.Equal("lock", normalized!.Action);
        Assert.Equal("Invoice overdue 60 days", normalized.ReasonNote);
        Assert.Equal(48, normalized.LifetimeHours);

        // Invalid action
        Assert.Equal("invalid_command_action",
            VendorOperationalCommandRules.ValidateCreate(valid with { Action = "suspend" }, out _));
        // Invalid reason code (spaces / disallowed characters)
        Assert.Equal("invalid_command_reason_code",
            VendorOperationalCommandRules.ValidateCreate(valid with { ReasonCode = "bad reason!" }, out _));
        // Lifetime out of 1..72h bounds
        Assert.Equal("invalid_command_lifetime",
            VendorOperationalCommandRules.ValidateCreate(valid with { LifetimeHours = 0 }, out _));
        Assert.Equal("invalid_command_lifetime",
            VendorOperationalCommandRules.ValidateCreate(valid with { LifetimeHours = 73 }, out _));
        // Control characters in note / reference document
        Assert.Equal("invalid_command_reason_note",
            VendorOperationalCommandRules.ValidateCreate(valid with { ReasonNote = "line1\nline2" }, out _));
        Assert.Equal("invalid_command_reference_document",
            VendorOperationalCommandRules.ValidateCreate(valid with { ReferenceDocument = "DOC\t1" }, out _));
        // Invalid company reference (too short)
        Assert.Equal("invalid_command_company_reference",
            VendorOperationalCommandRules.ValidateCreate(valid with { CompanyReference = "short" }, out _));
        // Empty customer / installation
        Assert.Equal("invalid_command_target",
            VendorOperationalCommandRules.ValidateCreate(valid with { CustomerId = Guid.Empty }, out _));
    }

    [Fact]
    public void EffectiveStatusAndStateMachineEnforceHonestVendorTransitions()
    {
        var issuedAt = new DateTimeOffset(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
        var expiresAt = issuedAt.AddHours(24);

        Assert.Equal(VendorOperationalCommandStatuses.Issued,
            VendorOperationalCommandRules.ComputeEffectiveStatus(
                VendorOperationalCommandStatuses.Issued, expiresAt, issuedAt.AddHours(1)));
        Assert.Equal(VendorOperationalCommandStatuses.Expired,
            VendorOperationalCommandRules.ComputeEffectiveStatus(
                VendorOperationalCommandStatuses.Issued, expiresAt, expiresAt));
        Assert.Equal(VendorOperationalCommandStatuses.Expired,
            VendorOperationalCommandRules.ComputeEffectiveStatus(
                VendorOperationalCommandStatuses.Delivered, expiresAt, expiresAt.AddMinutes(1)));
        Assert.Equal(VendorOperationalCommandStatuses.Superseded,
            VendorOperationalCommandRules.ComputeEffectiveStatus(
                VendorOperationalCommandStatuses.Superseded, expiresAt, expiresAt.AddHours(5)));

        Assert.True(VendorOperationalCommandRules.CanExport(VendorOperationalCommandStatuses.Issued));
        Assert.True(VendorOperationalCommandRules.CanExport(VendorOperationalCommandStatuses.Delivered));
        Assert.False(VendorOperationalCommandRules.CanExport(VendorOperationalCommandStatuses.Expired));
        Assert.False(VendorOperationalCommandRules.CanExport(VendorOperationalCommandStatuses.Superseded));

        Assert.True(VendorOperationalCommandRules.CanMarkDelivered(VendorOperationalCommandStatuses.Issued));
        Assert.False(VendorOperationalCommandRules.CanMarkDelivered(VendorOperationalCommandStatuses.Delivered));
        Assert.False(VendorOperationalCommandRules.CanMarkDelivered(VendorOperationalCommandStatuses.Expired));

        Assert.True(VendorOperationalCommandRules.CanSupersede(VendorOperationalCommandStatuses.Issued));
        Assert.True(VendorOperationalCommandRules.CanSupersede(VendorOperationalCommandStatuses.Delivered));
        Assert.False(VendorOperationalCommandRules.CanSupersede(VendorOperationalCommandStatuses.Expired));
        Assert.False(VendorOperationalCommandRules.CanSupersede(VendorOperationalCommandStatuses.Superseded));

        // Phase 1 never allows manually setting Customer-side outcomes.
        Assert.True(VendorOperationalCommandRules.IsForbiddenPhase1ManualStatus("Applied"));
        Assert.True(VendorOperationalCommandRules.IsForbiddenPhase1ManualStatus("Acknowledged"));
        Assert.True(VendorOperationalCommandRules.IsForbiddenPhase1ManualStatus("Imported"));
        Assert.True(VendorOperationalCommandRules.IsForbiddenPhase1ManualStatus("Validated"));
        Assert.True(VendorOperationalCommandRules.IsForbiddenPhase1ManualStatus("Rejected"));
        Assert.False(VendorOperationalCommandRules.IsForbiddenPhase1ManualStatus("Delivered"));
    }

    [Fact]
    public void NonceAndDownloadFileNameMeetContractConstraints()
    {
        var nonce1 = VendorOperationalCommandRules.GenerateNonce();
        var nonce2 = VendorOperationalCommandRules.GenerateNonce();
        Assert.NotEqual(nonce1, nonce2);
        Assert.InRange(nonce1.Length, 32, 128);

        var fileName = VendorOperationalCommandRules.BuildDownloadFileName(
            "INST/001 .. prod", 7, "12345678-1234-1234-1234-1234567890ab");
        Assert.Equal("faranou-command-INST-001-..-prod-seq7-12345678.json", fileName);
    }

    [Fact]
    public async Task TrustStoreAndUnavailableSignerFailClosedAndFactoryProducesVerifiableEnvelope()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = key.ExportSubjectPublicKeyInfo();
        var spkiBase64 = Convert.ToBase64String(spki);
        const string keyId = "vendor-opcmd-2026-v1";

        var emptyStore = new OperationalCommandSigningTrustStore([]);
        Assert.Equal(0, emptyStore.ActiveTrustedKeyCount);
        Assert.False(emptyStore.TryGetTrustedPublicKey(keyId, out _));

        var revokedStore = new OperationalCommandSigningTrustStore([
            new OperationalCommandSigningTrustedKeyOptions
            {
                KeyId = keyId,
                PublicKeySubjectPublicKeyInfoBase64 = spkiBase64,
                Revoked = true
            }
        ]);
        Assert.Equal(0, revokedStore.ActiveTrustedKeyCount);
        Assert.False(revokedStore.TryGetTrustedPublicKey(keyId, out _));

        var activeStore = new OperationalCommandSigningTrustStore([
            new OperationalCommandSigningTrustedKeyOptions
            {
                KeyId = keyId,
                PublicKeySubjectPublicKeyInfoBase64 = spkiBase64,
                Revoked = false
            }
        ]);
        Assert.Equal(1, activeStore.ActiveTrustedKeyCount);
        Assert.True(activeStore.TryGetTrustedPublicKey(keyId, out var trustedSpki));

        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var payload = new VendorOperationalCommandPayload(
            SchemaVersion: VendorOperationalCommandValidator.CurrentSchemaVersion,
            CommandId: Guid.NewGuid().ToString("D"),
            Sequence: 1,
            CustomerReference: "CUS-0001",
            InstallationId: "INS-0001",
            Action: VendorOperationalCommandValidator.ActionLock,
            ReasonCode: "non_payment",
            ReasonNote: "Overdue invoice",
            ReferenceDocument: "INV-100",
            IssuedAtUtc: now,
            ExpiresAtUtc: now.AddHours(24),
            Nonce: VendorOperationalCommandRules.GenerateNonce());

        // Unavailable signer fails closed.
        var unavailableFactory = new VendorOperationalCommandEnvelopeFactory(
            new UnavailableOperationalCommandSigningProvider());
        var unavailableResult = await unavailableFactory.CreateAsync(payload, now, TestContext.Current.CancellationToken);
        Assert.False(unavailableResult.Succeeded);
        Assert.True(unavailableResult.IsUnavailable);
        Assert.Equal("operational_command_signing_unavailable", unavailableResult.ErrorCode);

        // Valid signer produces verifiable D-131 envelope.
        var factory = new VendorOperationalCommandEnvelopeFactory(new TestCommandSigner(key, keyId));
        var created = await factory.CreateAsync(payload, now, TestContext.Current.CancellationToken);
        Assert.True(created.Succeeded, created.ErrorCode);
        Assert.NotNull(created.Envelope);
        Assert.Equal(
            VendorOperationalCommandValidator.ComputePayloadSha256(created.Envelope!.PayloadJson),
            created.PayloadSha256);

        Assert.True(VendorOperationalCommandValidator.TryValidateAndVerify(
            created.Envelope,
            trustedSpki.Span,
            now,
            out var verified,
            out var verifyError), verifyError);
        Assert.NotNull(verified);
        Assert.Equal(payload.CommandId, verified!.CommandId);
        Assert.Equal(payload.Sequence, verified.Sequence);
        Assert.Equal("lock", verified.Action);
    }

    [Fact]
    public void OptionalOperationalCommandKeyOptionsValidateDistinctnessWithoutBreakingLegacyConfigs()
    {
        var pkcs11 = new Pkcs11SigningOptions
        {
            AssuranceLevel = "Software",
            ModulePath = "/usr/lib/softhsm/libsofthsm2.so",
            TokenLabel = "VendorTest",
            UserPin = "1234",
            LicenseKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-license-2026-v1" },
            ProvisioningKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-provisioning-2026-v1" },
            OfflineRevocationKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-revocation-2026-v1" }
        };
        // Omitted OperationalCommandKey remains valid for backward compatibility.
        pkcs11.Validate(isProduction: false);

        // Duplicate KeyId is rejected.
        pkcs11.OperationalCommandKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-license-2026-v1" };
        Assert.Throws<InvalidOperationException>(() => pkcs11.Validate(isProduction: false));

        // Distinct versioned KeyId is accepted.
        pkcs11.OperationalCommandKey = new Pkcs11SigningKeyOptions { KeyId = "vendor-opcmd-2026-v1" };
        pkcs11.Validate(isProduction: false);

        var cng = new WindowsCngSigningOptions
        {
            AssuranceLevel = WindowsCngSigningOptions.RequiredAssuranceLevel,
            StoreLocation = "LocalMachine",
            StoreName = "My",
            LicenseKey = new WindowsCngSigningKeyOptions
            {
                KeyId = "vendor-license-2026-v1",
                Thumbprint = "0123456789abcdef0123456789abcdef01234567"
            },
            ProvisioningKey = new WindowsCngSigningKeyOptions
            {
                KeyId = "vendor-provisioning-2026-v1",
                Thumbprint = "fedcba9876543210fedcba9876543210fedcba98"
            }
        };
        cng.Validate(isProduction: true, isWindowsHost: true);

        cng.OperationalCommandKey = new WindowsCngSigningKeyOptions
        {
            KeyId = "vendor-opcmd-2026-v1",
            Thumbprint = "0123456789abcdef0123456789abcdef01234567"
        };
        Assert.Throws<InvalidOperationException>(() => cng.Validate(isProduction: true, isWindowsHost: true));

        cng.OperationalCommandKey.Thumbprint = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        cng.Validate(isProduction: true, isWindowsHost: true);
    }

    [Fact]
    public void PermissionAndResourceCatalogsExposeOperationalCommandPolicies()
    {
        Assert.True(VendorPermissionCatalog.Contains(VendorPermissionCatalog.OperationalCommandsRead));
        Assert.True(VendorPermissionCatalog.Contains(VendorPermissionCatalog.OperationalCommandsIssue));
        Assert.True(VendorResourceCatalog.Supports("operationalCommand", VendorPermissionCatalog.OperationalCommandsRead));
        Assert.True(VendorResourceCatalog.Supports("operationalCommand", VendorPermissionCatalog.OperationalCommandsIssue));
        Assert.True(VendorResourceCatalog.Supports("installation", VendorPermissionCatalog.OperationalCommandsIssue));
        Assert.False(VendorResourceCatalog.Supports("customer", VendorPermissionCatalog.OperationalCommandsIssue));
    }

    [Theory]
    [InlineData(null, null, true)]
    [InlineData(null, "cmp-alpha-0001", true)]
    [InlineData("cmp-alpha-0001", null, true)]
    [InlineData("cmp-alpha-0001", "cmp-alpha-0001", true)]
    [InlineData("cmp-alpha-0001", "cmp-beta-0002", false)]
    [InlineData("cmp-alpha-0001", "CMP-ALPHA-0001", false)]
    public void ScopesOverlapMatchesExactInstallationAndCompanyTruthTable(
        string? firstScope,
        string? secondScope,
        bool expectedOverlap)
    {
        Assert.Equal(expectedOverlap, VendorOperationalCommandRules.ScopesOverlap(firstScope, secondScope));
    }

    [Fact]
    public void ClassifyOverlapErrorDistinguishesExactDuplicatesFromScopeOrActionConflicts()
    {
        Assert.Equal(
            "operational_command_open_duplicate",
            VendorOperationalCommandRules.ClassifyOverlapError(
                [(null, "lock")], null, "lock"));

        Assert.Equal(
            "operational_command_open_conflict",
            VendorOperationalCommandRules.ClassifyOverlapError(
                [(null, "lock")], "cmp-alpha-0001", "lock"));

        Assert.Equal(
            "operational_command_open_conflict",
            VendorOperationalCommandRules.ClassifyOverlapError(
                [("cmp-alpha-0001", "lock")], null, "lock"));

        Assert.Equal(
            "operational_command_open_duplicate",
            VendorOperationalCommandRules.ClassifyOverlapError(
                [("cmp-alpha-0001", "lock")], "cmp-alpha-0001", "lock"));

        Assert.Equal(
            "operational_command_open_conflict",
            VendorOperationalCommandRules.ClassifyOverlapError(
                [("cmp-alpha-0001", "lock")], "cmp-alpha-0001", "unlock"));
    }

    private sealed class TestCommandSigner(ECDsa key, string keyId) : IOperationalCommandSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload,
            CancellationToken cancellationToken = default)
        {
            var signature = key.SignData(
                canonicalPayload.Span,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return ValueTask.FromResult(
                LicenseSigningResult.Success(keyId, LicenseAlgorithms.EcdsaP256Sha256, signature));
        }
    }
}
