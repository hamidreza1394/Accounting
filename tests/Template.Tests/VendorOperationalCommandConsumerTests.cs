using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Infrastructure.VendorCommands;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Unit tests of the Vendor operational command consumer (D-131/D-134): provenance, binding,
/// idempotency, replay, ordering, disabled-by-default behavior and the single-write guarantee of
/// a refusal. They run on the InMemory provider with a real ECDSA P-256 Vendor key; transaction
/// atomicity and the real application lock are proven only by the SQL Server tests.
/// </summary>
public sealed class VendorOperationalCommandConsumerTests
{
    private const string VendorKeyId = "vendor-command-key-1";
    private const string InstallationId = "installation-command-unit";
    private const string CustomerReference = "customer-command-unit";
    private const string CompanyReference = "company-ref-0001";

    [Fact]
    public async Task ADisabledConsumerRefusesBeforeReadingAnything()
    {
        await using var harness = await Harness.CreateAsync(enabled: false);

        var result = await harness.Consumer.ConsumeAsync(harness.Envelope(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.ConsumerNotConfigured, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task AValidLockCommandIsRecordedAsValidatedAndNotApplied()
    {
        await using var harness = await Harness.CreateAsync();
        var envelope = harness.Envelope();

        var first = await harness.Consumer.ConsumeAsync(envelope, CancellationToken.None);

        Assert.True(first.Success, first.ErrorCode);
        Assert.False(first.Replayed);
        var stored = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        // Stage 1 authenticates, validates and records. Nothing locks, so nothing may claim Applied.
        Assert.Equal("Validated", stored.State);
        Assert.Null(stored.AppliedAtUtc);
        Assert.Equal("lock", stored.Action);
        Assert.Equal(VendorKeyId, stored.VendorKeyId);
        Assert.Equal(1, stored.Sequence);
        Assert.Equal(harness.DeliveredPayload.CommandId, stored.CommandId.ToString("D"));
        await harness.AssertSingleRecordedAuditAsync();
    }

    [Fact]
    public async Task AnIdenticalDeliveryIsReplayedFromTheStoredRow()
    {
        await using var harness = await Harness.CreateAsync();
        var envelope = harness.Envelope();
        Assert.True((await harness.Consumer.ConsumeAsync(envelope, CancellationToken.None)).Success);

        var replay = await harness.Consumer.ConsumeAsync(envelope, CancellationToken.None);

        Assert.True(replay.Success, replay.ErrorCode);
        Assert.True(replay.Replayed);
        var count = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking()
                .CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, count);
        await harness.AssertSingleRecordedAuditAsync();
    }

    [Fact]
    public async Task TheEndpointNeverReportsARecordedCommandAsAppliedNotEvenOnReplay()
    {
        await using var harness = await Harness.CreateAsync();
        var envelope = harness.Envelope();

        var first = await harness.DeliverThroughEndpointAsync(envelope);
        var replay = await harness.DeliverThroughEndpointAsync(envelope);

        Assert.Equal("""{"applied":false,"replayed":false}""", first);
        Assert.Equal("""{"applied":false,"replayed":true}""", replay);
        var stored = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Validated", stored.State);
        Assert.Null(stored.AppliedAtUtc);
        await harness.AssertSingleRecordedAuditAsync();
    }

    [Fact]
    public void TheRecordedStateIsTheContractStateThatPrecedesApplied()
    {
        var recorded = Enum.Parse<VendorMessageDeliveryState>(new VendorOperationalCommandInbox().State);

        Assert.Equal(VendorMessageDeliveryState.Validated, recorded);
        Assert.True(VendorMessageDeliveryStates.CanTransition(recorded, VendorMessageDeliveryState.Applied));
        Assert.Null(new VendorOperationalCommandInbox().AppliedAtUtc);
    }

    [Fact]
    public async Task ARefusedCommandDoesNotConsumeItsSequence()
    {
        await using var harness = await Harness.CreateAsync();
        // Refused inside the transaction, for the same installation and sequence that follow.
        var refused = await harness.Consumer.ConsumeAsync(
            harness.Envelope(sequence: 1, companyReference: "company-ref-unmapped"), CancellationToken.None);
        Assert.Equal(VendorCommandCodes.BindingMismatch, refused.ErrorCode);
        await harness.AssertNothingWasStoredAsync();

        var accepted = await harness.Consumer.ConsumeAsync(harness.Envelope(sequence: 1), CancellationToken.None);

        Assert.True(accepted.Success, accepted.ErrorCode);
    }

    [Fact]
    public async Task TheSameCommandIdWithDifferentContentIsAConflictNeverAnUpdate()
    {
        await using var harness = await Harness.CreateAsync();
        Assert.True((await harness.Consumer.ConsumeAsync(harness.Envelope(), CancellationToken.None)).Success);
        var deliveredCommandId = harness.DeliveredPayload.CommandId;

        // Same command id and sequence, different reason note: the stored row must not be replaced.
        var tampered = harness.Envelope(commandId: deliveredCommandId, sequence: 1, note: "second delivery");

        var result = await harness.Consumer.ConsumeAsync(tampered, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        var stored = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal("unit test", stored.ReasonNote);
    }

    [Fact]
    public async Task AReplayedNonceUnderADifferentCommandIdIsRefusedAndChangesNothing()
    {
        await using var harness = await Harness.CreateAsync();
        Assert.True((await harness.Consumer.ConsumeAsync(harness.Envelope(), CancellationToken.None)).Success);

        var replayedNonce = harness.Envelope(sequence: 2, nonce: harness.DeliveredPayload.Nonce);

        var result = await harness.Consumer.ConsumeAsync(replayedNonce, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.ReplayDetected, result.ErrorCode);
        var count = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking()
                .CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task AnEqualOrOlderSequenceIsRefusedEvenForANewCommand()
    {
        await using var harness = await Harness.CreateAsync();
        Assert.True((await harness.Consumer.ConsumeAsync(harness.Envelope(sequence: 5), CancellationToken.None)).Success);

        var sameSequence = await harness.Consumer.ConsumeAsync(harness.Envelope(sequence: 5), CancellationToken.None);
        var olderSequence = await harness.Consumer.ConsumeAsync(harness.Envelope(sequence: 4), CancellationToken.None);
        var newerSequence = await harness.Consumer.ConsumeAsync(harness.Envelope(sequence: 6), CancellationToken.None);

        Assert.Equal(VendorCommandCodes.SequenceInvalid, sameSequence.ErrorCode);
        Assert.Equal(VendorCommandCodes.SequenceInvalid, olderSequence.ErrorCode);
        Assert.True(newerSequence.Success, newerSequence.ErrorCode);
    }

    [Fact]
    public async Task ACommandForAnotherInstallationIsRefusedAsABindingMismatch()
    {
        await using var harness = await Harness.CreateAsync();

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(installationId: "installation-somewhere-else"), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ASignedCommandWithoutACurrentInstallationIdentityIsRefused()
    {
        await using var harness = await Harness.CreateAsync(seedInstallationIdentity: false);

        var result = await harness.Consumer.ConsumeAsync(harness.Envelope(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ANonCanonicalPayloadIsRefusedByTheContractBeforeItIsAuthenticated()
    {
        await using var harness = await Harness.CreateAsync();

        // Non-canonical but valid JSON, signed with the same trusted key: the canonical-form rule
        // is part of the contract, and the consumer must not bend it.
        var payload = harness.Payload with { ReasonNote = "canonical" };
        var canonical = VendorOperationalCommandValidator.Serialize(payload);
        var nonCanonical = canonical.Replace("\"reasonNote\":\"canonical\"", "\"reasonNote\": \"canonical\"");
        var envelope = harness.Sign(nonCanonical);

        var result = await harness.Consumer.ConsumeAsync(envelope, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.PayloadNoncanonical, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ASignatureFromAnUntrustedKeyIsRefusedWithoutReadingThePayload()
    {
        await using var harness = await Harness.CreateAsync();
        using var untrustedKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var envelope = harness.Envelope();

        var forged = envelope! with
        {
            SignatureBase64 = Harness.SignPayload(Encoding.UTF8.GetBytes(envelope.PayloadJson), untrustedKey)
        };
        var result = await harness.Consumer.ConsumeAsync(forged, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.SignatureInvalid, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task AnUnknownKeyIdIsRefusedAsATrustFailure()
    {
        await using var harness = await Harness.CreateAsync();
        var envelope = harness.Envelope()! with { KeyId = "vendor-command-key-unknown" };

        var result = await harness.Consumer.ConsumeAsync(envelope, CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.TrustedKeyInvalid, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ARevokedVendorCommandKeyStopsBeingTrusted()
    {
        await using var harness = await Harness.CreateAsync(revokeVendorKey: true);

        var result = await harness.Consumer.ConsumeAsync(harness.Envelope(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.TrustedKeyInvalid, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ACompanyScopedCommandResolvesItsScopeThroughTheSignedSetupRecord()
    {
        await using var harness = await Harness.CreateAsync(seedCompany: true);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(companyReference: CompanyReference), CancellationToken.None);

        Assert.True(result.Success, result.ErrorCode);
        var stored = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal(harness.CompanyId, stored.CompanyId);
        Assert.Equal(harness.TenantId, stored.TenantId);
    }

    [Fact]
    public async Task ACompanyReferenceWithoutASignedMappingIsRefused()
    {
        await using var harness = await Harness.CreateAsync(seedCompany: false);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(companyReference: CompanyReference), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ACommandForAnInactiveTenantIsRefused()
    {
        await using var harness = await Harness.CreateAsync(seedTenantActive: false);

        var result = await harness.Consumer.ConsumeAsync(harness.Envelope(), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task AnExpiredCommandIsReportedAsExpiredAndStoresNothing()
    {
        await using var harness = await Harness.CreateAsync();

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(expiresIn: TimeSpan.FromMinutes(-1)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.Expired, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task AnAcceptedCommandRetriedAfterExpiryReturnsTheStoredSuccessWithoutRecordingAgain()
    {
        // Greptile: a retry of an already accepted command after its deadline must learn the stored
        // success, not a spurious expiry. The clock is advanced past ExpiresAtUtc after the first
        // acceptance; the byte-identical envelope is then delivered again and answered from the row.
        var start = DateTimeOffset.UtcNow;
        var clock = new MutableTimeProvider(start);
        await using var harness = await Harness.CreateAsync(timeProvider: clock);
        var envelope = harness.Envelope(expiresIn: TimeSpan.FromMinutes(2));

        var first = await harness.Consumer.ConsumeAsync(envelope, CancellationToken.None);
        Assert.True(first.Success, first.ErrorCode);
        Assert.False(first.Replayed);

        clock.Set(start.AddMinutes(3));
        var retry = await harness.Consumer.ConsumeAsync(envelope, CancellationToken.None);

        Assert.True(retry.Success, retry.ErrorCode);
        Assert.True(retry.Replayed);
        Assert.Null(retry.ErrorCode);
        // The retry is answered from the stored row: it never records again nor writes a second audit.
        await harness.AssertSingleRecordedAuditAsync();
    }

    [Fact]
    public async Task ACommandThatExpiresAfterTheLockWaitIsRejectedBeforeInsert()
    {
        // Greptile: the verifier checks the deadline before the lock wait; the consumer must check it
        // again before inserting. The first clock read (verifier) is still inside the deadline and the
        // second read (the post-lock re-check) is past it, so the command is refused with no write.
        var start = DateTimeOffset.UtcNow;
        var clock = new FirstReadThenTimeProvider(start, start.AddMinutes(3));
        await using var harness = await Harness.CreateAsync(timeProvider: clock);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(expiresIn: TimeSpan.FromMinutes(2)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.Expired, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ACommandThatExpiresDuringTheBindingReadsIsRejectedBeforeInsert()
    {
        // The binding queries run inside the transaction and can wait on other sessions. The first
        // two clock reads (verifier, post-lock check) are inside the deadline; the read right before
        // staging the rows is past it, so nothing may be written.
        var start = DateTimeOffset.UtcNow;
        var clock = new FirstReadThenTimeProvider(start, start.AddMinutes(3), firstReads: 2);
        await using var harness = await Harness.CreateAsync(timeProvider: clock);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(expiresIn: TimeSpan.FromMinutes(2)), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.Expired, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ACompanyReferenceProvisionedForAnotherInstallationIsRefused()
    {
        // CodeRabbit: the company scope must be bound to this installation, not only to the reference.
        // A setup record that carries the same company reference but another installation never targets
        // a company here, so the command is a binding mismatch and nothing is stored.
        await using var harness = await Harness.CreateAsync(seedCompany: false);
        var company = new Company { Name = "شرکت نصب دیگر", TenantId = harness.TenantId, IsActive = true };
        harness.Database.Companies.Add(company);
        harness.Database.CompanySetupRecords.Add(new CompanySetupRecord
        {
            CompanyId = company.Id,
            CompanyReference = CompanyReference,
            InstallationId = "installation-other-than-this",
            CreatedAtUtc = DateTime.UtcNow,
        });
        await harness.Database.SaveChangesAsync(TestContext.Current.CancellationToken);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(companyReference: CompanyReference), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task AnUnlockAfterALockIsAcceptedAndDoesNotRemoveTheEarlierCommand()
    {
        await using var harness = await Harness.CreateAsync();
        Assert.True((await harness.Consumer.ConsumeAsync(harness.Envelope(action: "lock", sequence: 1), CancellationToken.None)).Success);
        Assert.True((await harness.Consumer.ConsumeAsync(harness.Envelope(action: "unlock", sequence: 2), CancellationToken.None)).Success);

        var actions = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking()
                .OrderBy(item => item.Sequence)
                .Select(item => item.Action)
                .ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(new[] { "lock", "unlock" }, actions);
    }

    [Fact]
    public async Task AnExecutedCommandWithACurrentLicenseIsApplied()
    {
        await using var harness = await Harness.CreateAsync(executeCommands: true);
        const string licenseId = "license-test-0001";
        await harness.SeedInstalledLicenseAsync(licenseId, 2, Domain.InstalledLicense.StateCurrent);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(licenseId: licenseId, licenseSequence: 2), CancellationToken.None);

        Assert.True(result.Success, result.ErrorCode);
        var stored = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Applied", stored.State);
        Assert.Equal(licenseId, stored.LicenseId);
        Assert.Equal(2, stored.LicenseSequence);
    }

    [Fact]
    public async Task AnExecutedCommandFailsAgainstAnOnlySupersededLicense()
    {
        // Issue #936: a Superseded row must never authorize execution, even when its sequence is
        // high enough to satisfy the binding check.
        await using var harness = await Harness.CreateAsync(executeCommands: true);
        const string licenseId = "license-test-0002";
        await harness.SeedInstalledLicenseAsync(licenseId, 3, Domain.InstalledLicense.StateSuperseded);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(licenseId: licenseId, licenseSequence: 2), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task ASupersededHighestSequenceCannotAuthorizeACommandAboveTheCurrentRow()
    {
        // Issue #936 regression: a Superseded row with sequence 3 must not authorize a command
        // that requires sequence 3, just because its sequence is numerically sufficient. Only a
        // Current row at sequence >= 3 can authorize it, and no such row exists here.
        await using var harness = await Harness.CreateAsync(executeCommands: true);
        const string licenseId = "license-test-0003";
        await harness.SeedInstalledLicenseAsync(licenseId, 2, Domain.InstalledLicense.StateCurrent);
        await harness.SeedInstalledLicenseAsync(licenseId, 3, Domain.InstalledLicense.StateSuperseded);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(licenseId: licenseId, licenseSequence: 3), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task TheRecordOnlyPathNeverChecksTheInstalledLicense()
    {
        // Record-only execution (Enabled + ExecuteCommands=false) is never allowed to block on the
        // license rows: the executed path is the only place that re-binds against installed state.
        await using var harness = await Harness.CreateAsync();
        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(licenseId: "license-test-0005", licenseSequence: 1), CancellationToken.None);

        Assert.True(result.Success, result.ErrorCode);
        var stored = await harness.WithDatabaseAsync(database =>
            database.VendorOperationalCommandInbox.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Validated", stored.State);
    }

    [Fact]
    public async Task ACommandAgainstAnInstallmentWithNoMatchingLicenseRowIsRefused()
    {
        await using var harness = await Harness.CreateAsync(executeCommands: true);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(licenseId: "license-test-0006", licenseSequence: 1), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task AnExecutedCommandWithACurrentLicenseBelowTheRequiredSequenceIsRefused()
    {
        // A Current row alone is not enough: the installed sequence must be >= the signed one.
        await using var harness = await Harness.CreateAsync(executeCommands: true);
        const string licenseId = "license-test-0007";
        await harness.SeedInstalledLicenseAsync(licenseId, 1, Domain.InstalledLicense.StateCurrent);

        var result = await harness.Consumer.ConsumeAsync(
            harness.Envelope(licenseId: licenseId, licenseSequence: 5), CancellationToken.None);

        Assert.False(result.Success);
        Assert.Equal(VendorCommandCodes.BindingMismatch, result.ErrorCode);
        await harness.AssertNothingWasStoredAsync();
    }

    [Fact]
    public async Task AStoredInboxRowIsAppendOnly()
    {
        await using var harness = await Harness.CreateAsync();
        Assert.True((await harness.Consumer.ConsumeAsync(harness.Envelope(), CancellationToken.None)).Success);

        await using var database = harness.NewContext();
        var stored = await database.VendorOperationalCommandInbox
            .SingleAsync(TestContext.Current.CancellationToken);
        stored.Action = "unlock";

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            database.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    private sealed class AllowAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
    }

    private sealed class Harness : IAsyncDisposable
    {
        private readonly ECDsa _vendorKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly string _databaseName = "VendorCommandUnit_" + Guid.NewGuid().ToString("N");
        private readonly DbContextOptions<Data.DatabaseContext> _databaseOptions;

        private Harness(
            CustomerProvisioningSettings settings,
            bool enabled,
            bool executeCommands,
            bool revokedVendorKey,
            TimeProvider timeProvider)
        {
            Settings = settings;
            Payload = CreatePayload();
            Configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    [ConfigurationCustomerVendorCommandTrustStore.SectionPath + ":" + VendorKeyId] =
                        Convert.ToBase64String(_vendorKey.ExportSubjectPublicKeyInfo()),
                    [ConfigurationCustomerVendorCommandTrustStore.RevokedSectionPath + ":" + VendorKeyId] =
                        revokedVendorKey ? "true" : null,
                })
                .Build();
            // Every context of this harness shares these options. EF Core builds a separate internal
            // service provider, and therefore a separate InMemory store under the same database name,
            // for options that differ (for example in the warnings configuration), so assertions made
            // through differently configured contexts would read an empty database.
            _databaseOptions = new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(_databaseName)
                // The consumer always opens a transaction; the InMemory provider only needs to
                // tolerate it. Atomicity is proven on SQL Server, never here.
                .ConfigureWarnings(warnings => warnings.Ignore(InMemoryEventId.TransactionIgnoredWarning))
                .Options;
            Database = NewContext();
            Consumer = new VendorOperationalCommandConsumer(
                Database,
                new CustomerVendorCommandVerifier(
                    new ConfigurationCustomerVendorCommandTrustStore(Configuration),
                    Options.Create(settings),
                    timeProvider),
                Options.Create(new VendorOperationalCommandConsumerOptions { Enabled = enabled, ExecuteCommands = executeCommands }),
                timeProvider,
                NullLogger<VendorOperationalCommandConsumer>.Instance);
        }

        public CustomerProvisioningSettings Settings { get; }

        public VendorOperationalCommandPayload Payload { get; }

        /// <summary>The payload of the last envelope produced by <see cref="Envelope" />.</summary>
        public VendorOperationalCommandPayload DeliveredPayload { get; private set; } = null!;

        public IConfiguration Configuration { get; }

        public Data.DatabaseContext Database { get; }

        public VendorOperationalCommandConsumer Consumer { get; }

        public Guid TenantId { get; private set; }

        public Guid CompanyId { get; private set; }

        public static async Task<Harness> CreateAsync(
            bool enabled = true,
            bool executeCommands = false,
            bool revokeVendorKey = false,
            bool seedInstallationIdentity = true,
            bool seedTenantActive = true,
            bool seedCompany = false,
            TimeProvider? timeProvider = null)
        {
            var settings = new CustomerProvisioningSettings
            {
                CustomerReference = CustomerReference,
                InstallationId = InstallationId,
                CustomerBoundaryId = Guid.NewGuid(),
            };
            var harness = new Harness(settings, enabled, executeCommands, revokeVendorKey, timeProvider ?? TimeProvider.System);

            if (seedInstallationIdentity)
            {
                harness.Database.InstallationIdentities.Add(new InstallationIdentity
                {
                    InstallationId = InstallationId,
                    KeyId = "identity-command-unit",
                    KeyVersion = 1,
                    ProviderName = "Microsoft Platform Crypto Provider",
                    AssuranceLevel = InstallationIdentity.AssuranceHardwareTpm,
                    OsInstallationMarkerDigest = new string('a', 64),
                    PublicKeyFingerprint = new string('b', 64),
                    PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                    State = InstallationIdentity.StateCurrent,
                });
            }

            var tenant = new Tenant
            {
                Name = "مشتری فرمان",
                CustomerReference = CustomerReference,
                IsActive = seedTenantActive,
            };
            harness.Database.Tenants.Add(tenant);
            harness.TenantId = tenant.Id;

            if (seedCompany)
            {
                var company = new Company { Name = "شرکت دامنه", TenantId = tenant.Id, IsActive = true };
                harness.Database.Companies.Add(company);
                harness.Database.CompanySetupRecords.Add(new CompanySetupRecord
                {
                    CompanyId = company.Id,
                    CompanyReference = CompanyReference,
                    InstallationId = InstallationId,
                    CreatedAtUtc = DateTime.UtcNow,
                });
                harness.CompanyId = company.Id;
            }

            await harness.Database.SaveChangesAsync(TestContext.Current.CancellationToken);
            return harness;
        }

        public VendorOperationalCommandEnvelope Envelope(
            string? commandId = null,
            int sequence = 1,
            string? nonce = null,
            string? installationId = null,
            string? companyReference = null,
            string action = "lock",
            string? note = null,
            TimeSpan? expiresIn = null,
            string? licenseId = null,
            int? licenseSequence = null)
        {
            var payload = Payload with
            {
                CommandId = commandId ?? Guid.NewGuid().ToString("D"),
                Sequence = sequence,
                Nonce = nonce ?? Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                InstallationId = installationId ?? Payload.InstallationId,
                CompanyReference = companyReference,
                Action = action,
                ReasonNote = note ?? Payload.ReasonNote,
                ExpiresAtUtc = Payload.IssuedAtUtc.Add(expiresIn ?? TimeSpan.FromHours(2)),
                LicenseId = licenseId,
                LicenseSequence = licenseSequence,
            };
            DeliveredPayload = payload;
            return Sign(VendorOperationalCommandValidator.Serialize(payload));
        }

        public VendorOperationalCommandEnvelope Sign(string payloadJson) =>
            new(
                VendorOperationalCommandValidator.CurrentFormatVersion,
                VendorKeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                payloadJson,
                SignPayload(Encoding.UTF8.GetBytes(payloadJson), _vendorKey));

        public static string SignPayload(byte[] data, ECDsa key) =>
            Convert.ToBase64String(key.SignData(
                data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        /// <summary>
        /// Seeds one <see cref="InstalledLicense" /> row for this installation. The row is bound to
        /// the seeded Current installation identity, exactly like a real import would leave it.
        /// </summary>
        public async Task SeedInstalledLicenseAsync(string licenseId, int sequence, string state)
        {
            var identityId = await WithDatabaseAsync(database =>
                database.InstallationIdentities.AsNoTracking()
                    .Where(item => item.InstallationId == InstallationId)
                    .Select(item => item.Id)
                    .SingleAsync(TestContext.Current.CancellationToken));
            await WithDatabaseAsync(database =>
            {
                database.InstalledLicenses.Add(new InstalledLicense
                {
                    InstallationIdentityId = identityId,
                    InstallationId = InstallationId,
                    LicenseId = licenseId,
                    Sequence = sequence,
                    FormatVersion = 1,
                    Kid = "license-key-1",
                    Algorithm = LicenseAlgorithms.EcdsaP256Sha256,
                    PayloadJson = "{}",
                    SignatureBase64 = "c2lnbmF0dXJl",
                    EnvelopeJson = "{}",
                    PayloadDigest = new string('c', 64),
                    ImportedAtUtc = DateTime.UtcNow,
                    State = state,
                });
                return database.SaveChangesAsync(TestContext.Current.CancellationToken);
            });
        }

        public Data.DatabaseContext NewContext() => new(_databaseOptions);

        public async Task<T> WithDatabaseAsync<T>(Func<Data.DatabaseContext, Task<T>> action)
        {
            await using var database = NewContext();
            return await action(database);
        }

        /// <summary>Delivers through the real endpoint handler and returns the success body as JSON.</summary>
        public async Task<string> DeliverThroughEndpointAsync(VendorOperationalCommandEnvelope envelope)
        {
            var result = await Server.Api.ApiEndpoints.ApplyVendorCommandAsync(
                new DefaultHttpContext(), envelope, new AllowAntiforgery(), Consumer,
                TestContext.Current.CancellationToken);
            var value = Assert.IsAssignableFrom<IValueHttpResult>(result).Value;
            return JsonSerializer.Serialize(value, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }

        public async Task AssertNothingWasStoredAsync()
        {
            var counts = await WithDatabaseAsync(async database => new
            {
                Inbox = await database.VendorOperationalCommandInbox.AsNoTracking()
                    .CountAsync(TestContext.Current.CancellationToken),
                Audit = await database.SecurityAuditEvents.AsNoTracking()
                    .Where(item => item.EntityType == "VendorOperationalCommand")
                    .CountAsync(TestContext.Current.CancellationToken)
            });
            Assert.Equal(0, counts.Inbox);
            Assert.Equal(0, counts.Audit);
        }

        public async Task AssertSingleRecordedAuditAsync()
        {
            var audits = await WithDatabaseAsync(database =>
                database.SecurityAuditEvents.AsNoTracking()
                    .Where(item => item.EntityType == "VendorOperationalCommand")
                    .ToListAsync(TestContext.Current.CancellationToken));
            var audit = Assert.Single(audits);
            Assert.Equal("VendorCommandRecorded", audit.EventType);
            Assert.Equal(DeliveredPayload.CommandId, audit.EntityId);
        }

        private static VendorOperationalCommandPayload CreatePayload()
        {
            var now = DateTimeOffset.UtcNow;
            return new VendorOperationalCommandPayload(
                VendorOperationalCommandValidator.CurrentSchemaVersion,
                Guid.NewGuid().ToString("D"),
                1,
                CustomerReference,
                InstallationId,
                "lock",
                "payment_overdue",
                "unit test",
                null,
                now.AddMinutes(-1),
                now.AddHours(2),
                Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
        }

        public async ValueTask DisposeAsync()
        {
            await Database.DisposeAsync();
            _vendorKey.Dispose();
        }
    }

    /// <summary>A clock the test can set explicitly, to move past a command deadline between calls.</summary>
    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public MutableTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Set(DateTimeOffset now) => _now = now;
    }

    /// <summary>
    /// A clock that returns one instant for its first reads (one by default) and a later instant on
    /// every read after them. The verifier reads first, then the consumer's post-lock re-check, then
    /// its check right before staging the rows; the count chooses which wait outlives the deadline.
    /// </summary>
    private sealed class FirstReadThenTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _first;
        private readonly DateTimeOffset _then;
        private int _remaining;

        public FirstReadThenTimeProvider(DateTimeOffset first, DateTimeOffset then, int firstReads = 1)
        {
            _first = first;
            _then = then;
            _remaining = firstReads;
        }

        public override DateTimeOffset GetUtcNow()
        {
            if (_remaining <= 0)
                return _then;
            _remaining--;
            return _first;
        }
    }
}
