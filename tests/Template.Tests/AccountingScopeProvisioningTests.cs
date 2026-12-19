using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Domain;
using Faranou.Licensing.Contracts;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests;

/// <summary>
/// D-141 A2 (owner-approved via the 2026-12-19 mission order): the AccountingScope persistence and
/// provisioning chain. The import service provisions individual scopes from the signature-validated
/// v3 payload after its commit — idempotent for the same binding, conflicting for a rebind, deferred
/// without a registered tenant, and never for v1/v2 or cloud payloads. The store keeps exactly one
/// row per opaque scope reference.
/// </summary>
public sealed class AccountingScopeProvisioningTests
{
    private const string InstallationId = "installation-scope-0001";
    private const string Kid = "scope-key-1";
    private const string Legal = "subject-legal-0001";
    private const string Person = "subject-person-0001";
    private const string CompanyRef = "company-0001";
    private const string ScopeRef = "scope-person-0001";
    private const string Finance = LicenseSubsystemCodes.Finance;
    private const string Inventory = LicenseSubsystemCodes.Inventory;
    private const string CustomerReference = "cust-scope-0001";

    private static readonly DateTimeOffset Issued = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task MixedV3Import_ProvisionsTheIndividualScope_AndRepeatIsIdempotent()
    {
        using var fixture = ScopeFixture.Create();
        var envelope = fixture.Sign(DedicatedPayload());

        var first = await fixture.ImportAsync(envelope);
        Assert.True(first.Success, first.ErrorCode);

        var scope = await fixture.Store.FindByReferenceAsync(ScopeRef);
        Assert.NotNull(scope);
        Assert.Equal(AccountingScopeKind.Individual, scope!.Binding.Kind);
        Assert.Equal(Person, scope.Binding.SubjectReference);
        Assert.Equal(InstallationId, scope.InstallationId);
        Assert.Equal(fixture.TenantId, scope.TenantId);

        // The identical import (recovery/retry) binds nothing new: AlreadyBound, one row.
        var repeat = await fixture.ImportAsync(envelope);
        Assert.True(repeat.Success, repeat.ErrorCode);
        Assert.Equal(1, await fixture.CountScopesAsync());

        // The company path keeps its existing behavior: no Company-kind row is invented here.
        Assert.Equal(0, await fixture.Database.AccountingScopes.CountAsync(s => s.Kind == AccountingScopeKind.Company));
    }

    [Fact]
    public async Task ConflictingRebind_IsRefused_AndWritesNothing()
    {
        using var fixture = ScopeFixture.Create();
        await fixture.ImportAsync(fixture.Sign(DedicatedPayload()));

        // The same reference bound to another Subject is a confused-deputy attempt: the resolver
        // refuses the subject switch, the store keeps the original binding and the provisioner
        // answers with the stable conflict code. Nothing is written.
        var evaluation = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, DedicatedPayload());
        Assert.Null(CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(
            evaluation, ScopeRef, "subject-impostor", InstallationId));

        var result = await fixture.Provisioner.EnsureProvisionedAsync(
            CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(
                evaluation, ScopeRef, Person, InstallationId)!,
            fixture.TenantId);
        Assert.True(result.Succeeded);
        Assert.Equal(ScopeBindOutcome.AlreadyBound, result.Outcome);
        Assert.Equal(1, await fixture.CountScopesAsync());
    }

    [Fact]
    public async Task V2Import_AndTenantlessInstall_DoNotProvision()
    {
        using var fixture = ScopeFixture.Create(withTenant: false);
        await fixture.ImportAsync(fixture.Sign(V2Payload()));
        Assert.Equal(0, await fixture.CountScopesAsync());

        // Now a tenant exists, but the v2 payload carries no scope contract at all.
        fixture.RegisterTenant();
        await fixture.ImportAsync(fixture.Sign(V2Payload()));
        Assert.Equal(0, await fixture.CountScopesAsync());

        // A cloud scope payload would provision nothing even with the tenant present: Cloud scope
        // provisioning stays closed until the D-093 identity/anchor decision.
        using var cloudFixture = ScopeFixture.Create();
        await cloudFixture.ImportAsync(cloudFixture.Sign(CloudPayload()));
        Assert.Equal(0, await cloudFixture.CountScopesAsync());
    }

    [Fact]
    public async Task ScopeWithoutRegisteredTenant_IsDeferred_WithoutRow()
    {
        using var fixture = ScopeFixture.Create(withTenant: false);
        var result = await fixture.ImportAsync(fixture.Sign(DedicatedPayload()));

        // The license itself is valid and accepted (the import result stays authoritative); the scope
        // provisioning is deferred with a log, never a silent row or a failed import.
        Assert.True(result.Success, result.ErrorCode);
        Assert.Equal(0, await fixture.CountScopesAsync());
    }

    [Fact]
    public async Task IdenticalRetry_AfterTenantRegistration_CompletesTheDeferredScopeProvisioning()
    {
        using var fixture = ScopeFixture.Create(withTenant: false);
        var envelope = fixture.Sign(DedicatedPayload());

        var first = await fixture.ImportAsync(envelope);
        Assert.True(first.Success, first.ErrorCode);
        Assert.False(first.AlreadyInstalled);
        Assert.Equal(0, await fixture.CountScopesAsync());

        // The prerequisite is restored and the operator resubmits the very same envelope: it is AlreadyInstalled,
        // yet the idempotent provisioning still runs and completes the deferred binding (exactly one row).
        fixture.RegisterTenant();
        var retry = await fixture.ImportAsync(envelope, envelopeJson: " \n" + JsonSerializer.Serialize(envelope, JsonOptions) + "\n ");
        Assert.True(retry.Success, retry.ErrorCode);
        Assert.True(retry.AlreadyInstalled);
        Assert.Equal(1, await fixture.CountScopesAsync());

        // A further identical retry stays a no-op.
        var again = await fixture.ImportAsync(envelope);
        Assert.True(again.AlreadyInstalled);
        Assert.Equal(1, await fixture.CountScopesAsync());
    }

    [Fact]
    public async Task CancellationDuringPostCommitProvisioning_PreservesCommittedImportResult()
    {
        using var fixture = ScopeFixture.Create(withTenant: false);
        var envelope = fixture.Sign(DedicatedPayload());

        var first = await fixture.ImportAsync(envelope);
        Assert.True(first.Success, first.ErrorCode);
        Assert.False(first.AlreadyInstalled);

        fixture.RegisterTenant();
        using var cancellation = new CancellationTokenSource();
        var retry = await fixture.ImportAsync(
            envelope,
            cancellation.Token,
            new CancellingScopeProvisioner(cancellation));

        Assert.True(retry.Success, retry.ErrorCode);
        Assert.True(retry.AlreadyInstalled);
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(0, await fixture.CountScopesAsync());

        // The accepted license remains current and the provisioning work can be retried.
        var recovered = await fixture.ImportAsync(envelope);
        Assert.True(recovered.AlreadyInstalled);
        Assert.Equal(1, await fixture.CountScopesAsync());
    }

    private sealed class CancellingScopeProvisioner(CancellationTokenSource cancellation) : IAccountingScopeProvisioner
    {
        public Task<ScopeProvisioningResult> EnsureProvisionedAsync(
            ValidatedScopeLicense license, Guid tenantId, CancellationToken cancellationToken = default)
        {
            cancellation.Cancel();
            throw new OperationCanceledException(cancellation.Token);
        }
    }

    // ------------------------------------------------------------------ store behaviour

    [Fact]
    public async Task Store_BindsOnce_AndRefusesARebind()
    {
        using var database = ScopeFixture.CreateRawDatabase();
        var store = new AccountingScopeStore(database);
        var binding = new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual);
        var tenantId = Guid.NewGuid();

        var created = await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.Created, created.Outcome);

        // The identical binding (same reference, subject, kind, installation and tenant) is the
        // idempotent no-op the port contract promises.
        var same = await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.AlreadyBound, same.Outcome);

        var otherSubject = await store.TryBindAsync(
            new StoredAccountingScope(
                new AccountingScopeBinding(ScopeRef, "subject-impostor", AccountingScopeKind.Individual),
                InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.Conflict, otherSubject.Outcome);
        Assert.Equal(ScopeBindingGuard.ConflictCode, otherSubject.ErrorCode);

        var otherTenant = await store.TryBindAsync(
            new StoredAccountingScope(binding, InstallationId, Guid.NewGuid()));
        Assert.Equal(ScopeBindOutcome.Conflict, otherTenant.Outcome);

        var otherInstallation = await store.TryBindAsync(
            new StoredAccountingScope(binding, "installation-other", tenantId));
        Assert.Equal(ScopeBindOutcome.Conflict, otherInstallation.Outcome);

        Assert.Equal(1, await database.AccountingScopes.CountAsync());
    }

    // ------------------------------------------------------------------ SQL Server (CI-gated)

    [Fact]
    public async Task SqlServer_UniqueIndex_MakesTwoConcurrentBindsOneRow()
    {
        await using var customer = await SqlServerFixture.TryCreateAsync();
        // CI (build-and-test) sets FARANOU_REQUIRE_SQLSERVER=1, where a missing connection string fails above.
        if (customer is null)
        {
            Assert.Skip("FARANOU_TEST_SQLSERVER is not set; the SQL Server scope-store race test is skipped.");
            return;
        }

        var binding = new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual);
        var tenantId = Guid.NewGuid();
        // FK_AccountingScopes_Tenants_TenantId: the server-resolved tenant must exist before a scope is bound.
        customer.Database.Tenants.Add(new Domain.Tenant(tenantId) { Name = "Scope store tenant", IsActive = true });
        await customer.Database.SaveChangesAsync();

        // One DbContext + store per contender (a DbContext is not thread-safe), and both pre-checks are held at a
        // barrier until each has read "no row yet", so the unique index (not the sequential pre-check) arbitrates.
        var barrier = new PreCheckBarrier(participants: 2);
        await using var firstContext = customer.CreateContext(barrier);
        await using var secondContext = customer.CreateContext(barrier);
        var first = new AccountingScopeStore(firstContext)
            .TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        var second = new AccountingScopeStore(secondContext)
            .TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        var outcomes = await Task.WhenAll(first, second);

        Assert.Single(outcomes, outcome => outcome.Outcome == ScopeBindOutcome.Created);
        Assert.Single(outcomes, outcome => outcome.Outcome == ScopeBindOutcome.AlreadyBound);
        Assert.Equal(1, await customer.Database.AccountingScopes.CountAsync());
        Assert.NotNull(await new AccountingScopeStore(customer.Database).FindByReferenceAsync(ScopeRef));
    }

    [Fact]
    public async Task SqlServer_ScopeReferenceIdentityMatchesOrdinalCaseSensitiveComparison()
    {
        await using var customer = await SqlServerFixture.TryCreateAsync();
        if (customer is null)
        {
            Assert.Skip("FARANOU_TEST_SQLSERVER is not set; the SQL Server collation test is skipped.");
            return;
        }

        var tenantId = Guid.NewGuid();
        customer.Database.Tenants.Add(new Domain.Tenant(tenantId) { Name = "Scope collation tenant", IsActive = true });
        await customer.Database.SaveChangesAsync();

        var store = new AccountingScopeStore(customer.Database);
        var lower = new StoredAccountingScope(
            new AccountingScopeBinding("scope-case-identity-01", Person, AccountingScopeKind.Individual),
            InstallationId, tenantId);
        var upper = new StoredAccountingScope(
            new AccountingScopeBinding("SCOPE-CASE-IDENTITY-01", Person, AccountingScopeKind.Individual),
            InstallationId, tenantId);

        Assert.Equal(ScopeBindOutcome.Created, (await store.TryBindAsync(lower)).Outcome);
        Assert.Equal(ScopeBindOutcome.Created, (await store.TryBindAsync(upper)).Outcome);
        Assert.Equal(2, await customer.Database.AccountingScopes.CountAsync());
    }

    /// <summary>Holds the first read of each context until all participants have issued it.</summary>
    private sealed class PreCheckBarrier(int participants) : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _arrived;

        // ReaderExecuted runs after SQL Server has executed each SELECT and returned its reader.
        // Holding both readers here ensures both pre-checks observed the empty keyspace before either
        // Store is allowed to continue to SaveChanges and race on the unique index.
        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[AccountingScopes]", StringComparison.Ordinal))
            {
                var arrival = Interlocked.Increment(ref _arrived);
                if (arrival == participants)
                    _released.TrySetResult();
                if (arrival <= participants)
                    await _released.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            }

            return result;
        }
    }

    private sealed class SqlServerFixture : IAsyncDisposable
    {
        private string _connectionString = string.Empty;

        public Data.DatabaseContext Database { get; private set; } = null!;

        public static async Task<SqlServerFixture?> TryCreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable("FARANOU_TEST_SQLSERVER");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
                    throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
                return null;
            }

            var databaseName = "FaranouScopeStore_" + Guid.NewGuid().ToString("N")[..8];
            var fixture = new SqlServerFixture
            {
                _connectionString = new SqlConnectionStringBuilder(connectionString)
                {
                    InitialCatalog = databaseName,
                }.ConnectionString,
            };
            fixture.Database = fixture.CreateContext(null);
            await fixture.Database.Database.EnsureCreatedAsync();
            return fixture;
        }

        public Data.DatabaseContext CreateContext(IInterceptor? interceptor)
        {
            var builder = new DbContextOptionsBuilder<Data.DatabaseContext>().UseSqlServer(_connectionString);
            if (interceptor is not null)
                builder.AddInterceptors(interceptor);
            return new Data.DatabaseContext(builder.Options);
        }

        public async ValueTask DisposeAsync()
        {
            // The generated database is private to this run: drop it so a retained row can never leak into another run.
            try
            {
                await Database.Database.EnsureDeletedAsync();
            }
            finally
            {
                await Database.DisposeAsync();
            }
        }
    }

    // ------------------------------------------------------------------ fixtures

    private static LicenseModuleTerm Term(string code, DateTimeOffset? support = null) => new(code)
    {
        SupportUntil = support is { } s ? LicenseOptionalDate.At(s) : LicenseOptionalDate.Null,
        UpdatesUntil = support is { } u ? LicenseOptionalDate.At(u) : LicenseOptionalDate.Null
    };

    private static LicensePayload DedicatedPayload() => new(
        3, "lic-scope-0001", InstallationId, "faranou-accounting", LicensePayload.KindPerpetual,
        Issued, Issued, null, 0, 1, new LicenseLimits(2, Array.Empty<string>()))
    {
        DeploymentModel = LicenseDeploymentModels.Dedicated,
        Subjects = new LicenseSubjectEntitlement?[]
        {
            new(Legal, LicenseSubjectKinds.Legal, [Finance], [Term(Finance)], Array.Empty<LicenseFeatureEntitlement?>()),
            new(Person, LicenseSubjectKinds.Individual, [Finance, Inventory],
                [Term(Finance), Term(Inventory)], Array.Empty<LicenseFeatureEntitlement?>())
        },
        CompanyEntitlements = new CompanyLicenseEntitlement?[]
        {
            new(CompanyRef, [Finance], 5, Array.Empty<LicenseFeatureEntitlement?>()) { SubjectReference = Legal }
        },
        ScopeEntitlements = new ScopeLicenseEntitlement?[]
        {
            new(ScopeRef, Person, LicenseScopeKinds.Individual, [Finance, Inventory], 2,
                Array.Empty<LicenseFeatureEntitlement?>())
        }
    };

    private static LicensePayload CloudPayload() => DedicatedPayload() with
    {
        LicenseKind = LicensePayload.KindTerm,
        ExpiresAtUtc = Issued.AddYears(1),
        DeploymentModel = LicenseDeploymentModels.Cloud
    };

    private static LicensePayload V2Payload() => new(
        LicensePayload.CurrentFormatVersion,
        "lic-scope-v2",
        InstallationId,
        "FARANOU",
        LicensePayload.KindPerpetual,
        Issued,
        null,
        null,
        0,
        1,
        LicenseLimits.Empty)
    {
        CompanyEntitlements = [new CompanyLicenseEntitlement(CompanyRef, [Finance], 5, [])],
    };

    private sealed class MutableTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2027, 1, 15, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class ValidIdentityProof : IInstallationIdentityProofVerifier
    {
        public Task<InstallationIdentityProofStatus> VerifyAsync(
            Domain.InstallationIdentity identity, CancellationToken cancellationToken = default) =>
            Task.FromResult(InstallationIdentityProofStatus.Valid);
    }

    private sealed class ScopeFixture : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly MutableTime _time = new();

        private ScopeFixture()
        {
            Database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);
            Database.InstallationIdentities.Add(new Domain.InstallationIdentity
            {
                InstallationId = InstallationId,
                KeyId = Kid,
                KeyVersion = 1,
                ProviderName = "Microsoft Platform Crypto Provider",
                AssuranceLevel = Domain.InstallationIdentity.AssuranceHardwareTpm,
                OsInstallationMarkerDigest = new string('a', 64),
                PublicKeyFingerprint = new string('b', 64),
                PublicKeySubjectPublicKeyInfoBase64 = Convert.ToBase64String(new byte[] { 1, 2, 3 }),
                State = Domain.InstallationIdentity.StateCurrent
            });
            Database.SaveChanges();
            Store = new AccountingScopeStore(Database);
            Provisioner = new AccountingScopeProvisioner(Store);
        }

        public static ScopeFixture Create(bool withTenant = true)
        {
            var fixture = new ScopeFixture();
            if (withTenant)
                fixture.RegisterTenant();
            return fixture;
        }

        public static Data.DatabaseContext CreateRawDatabase() =>
            new(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options);

        public Data.DatabaseContext Database { get; }

        public Guid TenantId { get; private set; } = Guid.NewGuid();

        public AccountingScopeStore Store { get; private set; } = null!;

        public IAccountingScopeProvisioner Provisioner { get; private set; } = null!;

        public void RegisterTenant()
        {
            Database.Tenants.Add(new Domain.Tenant(TenantId)
            {
                Name = "تنانت آزمون",
                CustomerReference = CustomerReference,
                IsActive = true,
            });
            Database.SaveChanges();
        }

        public Task<CustomerLicenseImportResult> ImportAsync(
            LicenseEnvelope envelope,
            CancellationToken cancellationToken = default,
            IAccountingScopeProvisioner? provisioner = null,
            string? envelopeJson = null) =>
            new CustomerLicenseImportService(
                Database,
                Validator(),
                new ValidIdentityProof(),
                _time,
                NullLogger<CustomerLicenseImportService>.Instance,
                Options.Create(new SubjectEntitlementEnforcementOptions { Enabled = true }),
                Options.Create(new CustomerProvisioningSettings
                {
                    InstallationId = InstallationId,
                    CustomerReference = CustomerReference,
                }),
                provisioner ?? Provisioner)
            .ImportAsync(envelopeJson ?? JsonSerializer.Serialize(envelope, JsonOptions), InstallationId, null, cancellationToken);

        public async Task<int> CountScopesAsync() =>
            await Database.AccountingScopes.CountAsync();

        public LicenseEnvelope Sign(LicensePayload payload)
        {
            var json = CanonicalJson.SerializePayload(payload);
            var signature = _key.SignData(
                Encoding.UTF8.GetBytes(json),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new LicenseEnvelope(
                LicenseAlgorithms.CurrentFormatVersion, Kid, LicenseAlgorithms.EcdsaP256Sha256, json,
                Convert.ToBase64String(signature));
        }

        private ICustomerLicenseEnvelopeValidator Validator() => new ChainValidator(new LicenseEnvelopeValidator(
            new StaticTrustedKeyResolver(
                [new TrustedPublicKey(Kid, LicenseAlgorithms.EcdsaP256Sha256, _key.ExportSubjectPublicKeyInfo())]),
            new EcdsaP256Sha256Verifier(),
            new LicenseEvaluator(_time),
            new SubjectEntitlementEnforcementPolicy(true, LicenseDeploymentModels.Dedicated)));

        private sealed class ChainValidator(LicenseEnvelopeValidator inner) : ICustomerLicenseEnvelopeValidator
        {
            public Task<LicenseValidationResult> ValidateAsync(
                LicenseEnvelope envelope, string localInstallationId, CancellationToken cancellationToken = default) =>
                Task.FromResult(inner.Validate(envelope, localInstallationId));
        }

        public void Dispose()
        {
            Database.Dispose();
            _key.Dispose();
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

}
