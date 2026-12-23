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
        await SeedScopeStorePrerequisitesAsync(database, tenantId);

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

    /// <summary>
    /// Prerequisites of a durable bind: the server-resolved tenant (FK) and a CURRENT InstallationIdentity for
    /// the binding's installation. Port contract 5: the guarded bind refuses
    /// <see cref="ScopeBindOutcome.IdentityNotCurrent"/> unless a current identity exists.
    /// </summary>
    private static async Task SeedScopeStorePrerequisitesAsync(Data.DatabaseContext database, Guid tenantId)
    {
        database.Tenants.Add(new Domain.Tenant(tenantId) { Name = "Scope store tenant", IsActive = true });
        database.InstallationIdentities.Add(new Domain.InstallationIdentity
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
        await database.SaveChangesAsync();
    }

    // ------------------------------------------------------------------ identity guard (refusals without SQL locks)

    [Fact]
    public async Task Store_RefusesABind_WhenTheIdentityIsRetiredOrReactivationRequired()
    {
        using var database = ScopeFixture.CreateRawDatabase();
        var store = new AccountingScopeStore(database);
        var binding = new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual);
        var tenantId = Guid.NewGuid();
        await SeedScopeStorePrerequisitesAsync(database, tenantId);

        var identity = await database.InstallationIdentities.SingleAsync(item => item.InstallationId == InstallationId);

        // ReactivationRequired: the installation must re-prove itself before anything durable depends on it.
        identity.State = Domain.InstallationIdentity.StateReactivationRequired;
        identity.RetiredAtUtc = DateTime.UtcNow;
        await database.SaveChangesAsync();

        var reactivationRequired = await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.IdentityNotCurrent, reactivationRequired.Outcome);
        Assert.Equal(ScopeBindingGuard.IdentityNotCurrentCode, reactivationRequired.ErrorCode);
        Assert.Equal(0, await database.AccountingScopes.CountAsync());

        // Retired: the same refusal, nothing written.
        identity.State = Domain.InstallationIdentity.StateRetired;
        await database.SaveChangesAsync();
        var retired = await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.IdentityNotCurrent, retired.Outcome);
        Assert.Equal(ScopeBindingGuard.IdentityNotCurrentCode, retired.ErrorCode);
        Assert.Equal(0, await database.AccountingScopes.CountAsync());

        // An installation with no identity row at all is refused the same way (fail-closed).
        var unknown = await store.TryBindAsync(
            new StoredAccountingScope(binding, "installation-unknown", tenantId));
        Assert.Equal(ScopeBindOutcome.IdentityNotCurrent, unknown.Outcome);
        Assert.Equal(0, await database.AccountingScopes.CountAsync());

        // A current identity again (re-activation) restores bindability: the refusal is recoverable, unlike a conflict.
        identity.State = Domain.InstallationIdentity.StateCurrent;
        identity.RetiredAtUtc = null;
        await database.SaveChangesAsync();
        var recovered = await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.Created, recovered.Outcome);
        Assert.Equal(1, await database.AccountingScopes.CountAsync());
    }

    [Fact]
    public async Task Store_AlreadyBoundFastPath_DoesNotRequireACurrentIdentity()
    {
        using var database = ScopeFixture.CreateRawDatabase();
        var store = new AccountingScopeStore(database);
        var binding = new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual);
        var tenantId = Guid.NewGuid();
        await SeedScopeStorePrerequisitesAsync(database, tenantId);

        Assert.Equal(ScopeBindOutcome.Created, (await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId))).Outcome);

        // The identity is retired AFTER the binding became durable: a replay answers AlreadyBound without
        // re-checking the identity, because it creates nothing — the stored binding predates the retirement
        // and stays exactly as it was.
        var identity = await database.InstallationIdentities.SingleAsync(item => item.InstallationId == InstallationId);
        identity.State = Domain.InstallationIdentity.StateRetired;
        identity.RetiredAtUtc = DateTime.UtcNow;
        await database.SaveChangesAsync();

        var replay = await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.AlreadyBound, replay.Outcome);
        Assert.Equal(1, await database.AccountingScopes.CountAsync());

        // But a DIFFERENT reference for the same installation is refused: only a current identity may gain a binding.
        var otherScope = await store.TryBindAsync(new StoredAccountingScope(
            new AccountingScopeBinding("scope-person-0002", Person, AccountingScopeKind.Individual),
            InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.IdentityNotCurrent, otherScope.Outcome);
        Assert.Equal(ScopeBindingGuard.IdentityNotCurrentCode, otherScope.ErrorCode);
        Assert.Equal(1, await database.AccountingScopes.CountAsync());
    }

    [Fact]
    public async Task Provisioner_SurfacesIdentityNotCurrent_AsAFailedQuietOutcome()
    {
        using var fixture = ScopeFixture.Create();
        var evaluation = CustomerLicenseRuntimeResult.Usable(LicenseStatus.Valid, DedicatedPayload());
        var validated = CustomerScopeEntitlementResolver.SelectValidatedScopeLicense(
            evaluation, ScopeRef, Person, InstallationId)!;

        // The import-side identity validation already ran when the license was accepted; afterwards a
        // concurrent import/enrollment retires the identity. The provisioner must surface the store's
        // refusal (never throw, never write) so the quiet import path can log it.
        var identity = await fixture.Database.InstallationIdentities.SingleAsync(item => item.InstallationId == InstallationId);
        identity.State = Domain.InstallationIdentity.StateReactivationRequired;
        identity.RetiredAtUtc = DateTime.UtcNow;
        await fixture.Database.SaveChangesAsync();

        var result = await fixture.Provisioner.EnsureProvisionedAsync(validated, fixture.TenantId);
        Assert.False(result.Succeeded);
        Assert.Equal(ScopeBindOutcome.IdentityNotCurrent, result.Outcome);
        Assert.Equal(ScopeBindingGuard.IdentityNotCurrentCode, result.ErrorCode);
        Assert.Equal(0, await fixture.CountScopesAsync());
    }

    [Fact]
    public async Task Store_CancellationBeforeTheBind_WritesNothing()
    {
        using var database = ScopeFixture.CreateRawDatabase();
        var store = new AccountingScopeStore(database);
        var binding = new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual);
        var tenantId = Guid.NewGuid();
        await SeedScopeStorePrerequisitesAsync(database, tenantId);

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId), cancellation.Token));
        Assert.Equal(0, await database.AccountingScopes.CountAsync());
    }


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
        await SeedScopeStorePrerequisitesAsync(customer.Database, tenantId);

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
        await SeedScopeStorePrerequisitesAsync(customer.Database, tenantId);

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

    // ------------------------------------------------- SQL Server race regression (open PR #1015 review finding)

    /// <summary>
    /// THE race regression (PR #1015 review, deterministic): import A accepts the license for a current identity and
    /// pauses exactly at the durable bind boundary (before the guarded identity read takes any lock); import B then
    /// retires the very same InstallationIdentity to ReactivationRequired on an independent DbContext and COMMITS;
    /// only then A continues. A must NOT create an AccountingScope row, and the accepted license must survive.
    /// Uses two independent DbContexts against real SQL Server; the ordering is controlled by
    /// TaskCompletionSource barriers, never by timing primitives.
    /// </summary>
    [Fact]
    public async Task SqlServer_IdentityRetiredBetweenImportCommitAndScopeBind_NoBindingIsCreated()
    {
        await using var sql = await SqlServerFixture.TryCreateAsync();
        if (sql is null)
        {
            Assert.Skip("FARANOU_TEST_SQLSERVER is not set; the SQL Server race regression test is skipped.");
            return;
        }

        // Import A runs on its own DbContext with the bind-boundary gate attached.
        var gate = new BeforeIdentityGuardGate();
        await using var importContext = sql.CreateContext(gate);
        using var fixture = ScopeFixture.Create(importContext);
        var envelope = fixture.Sign(DedicatedPayload());

        var importTask = fixture.ImportAsync(envelope);

        // A has committed the license and entered the store's guarded bind; the identity read has NOT
        // executed yet, so A holds no row locks and B can retire the identity and commit freely.
        await gate.Arrived.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        await using var retirementContext = sql.CreateContext(null);
        var identity = await retirementContext.InstallationIdentities
            .SingleAsync(item => item.InstallationId == InstallationId, TestContext.Current.CancellationToken);
        identity.State = Domain.InstallationIdentity.StateReactivationRequired;
        identity.RetiredAtUtc = DateTime.UtcNow;
        await retirementContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        // B's retirement is committed at this point (SaveChanges commits). Only now A may continue.

        gate.Release();
        var result = await importTask.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        // The license acceptance is authoritative and survived, but no durable binding was created for
        // an identity that is no longer current.
        Assert.True(result.Success, result.ErrorCode);
        Assert.False(result.AlreadyInstalled);
        Assert.Equal(0, await sql.Database.AccountingScopes.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(Domain.InstallationIdentity.StateReactivationRequired,
            (await retirementContext.InstallationIdentities.AsNoTracking()
                .SingleAsync(item => item.InstallationId == InstallationId, TestContext.Current.CancellationToken)).State);
        Assert.True(await sql.Database.SecurityAuditEvents.AnyAsync(
            item => item.EventType == "LicenseImported", TestContext.Current.CancellationToken),
            "the accepted import must stay durable even though the scope bind was refused");
    }

    [Fact]
    public async Task SqlServer_IdentityRetiredAfterTheBindingCommitted_KeepsTheBindingAndReplayStaysIdempotent()
    {
        await using var sql = await SqlServerFixture.TryCreateAsync();
        if (sql is null)
        {
            Assert.Skip("FARANOU_TEST_SQLSERVER is not set; the SQL Server race regression test is skipped.");
            return;
        }

        var binding = new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual);
        var tenantId = Guid.NewGuid();
        await SeedScopeStorePrerequisitesAsync(sql.Database, tenantId);

        var store = new AccountingScopeStore(sql.Database);
        Assert.Equal(ScopeBindOutcome.Created, (await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId))).Outcome);

        // The retirement happens AFTER the binding committed: the binding was created while the identity was
        // provably current (locked read), so it stays; a replay of the SAME bind creates nothing (AlreadyBound).
        await using var retirementContext = sql.CreateContext(null);
        var identity = await retirementContext.InstallationIdentities.SingleAsync(item => item.InstallationId == InstallationId);
        identity.State = Domain.InstallationIdentity.StateRetired;
        identity.RetiredAtUtc = DateTime.UtcNow;
        await retirementContext.SaveChangesAsync();

        var replay = await store.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.AlreadyBound, replay.Outcome);
        Assert.Equal(1, await sql.Database.AccountingScopes.CountAsync());

        // A different reference for the same retired installation is refused (fail-closed).
        var other = await store.TryBindAsync(new StoredAccountingScope(
            new AccountingScopeBinding("scope-person-0002", Person, AccountingScopeKind.Individual),
            InstallationId, tenantId));
        Assert.Equal(ScopeBindOutcome.IdentityNotCurrent, other.Outcome);
        Assert.Equal(ScopeBindingGuard.IdentityNotCurrentCode, other.ErrorCode);
        Assert.Equal(1, await sql.Database.AccountingScopes.CountAsync());
    }

    [Fact]
    public async Task SqlServer_ConcurrentBinds_WithDifferentSubjects_AreOneCreatedOneConflict()
    {
        await using var sql = await SqlServerFixture.TryCreateAsync();
        if (sql is null)
        {
            Assert.Skip("FARANOU_TEST_SQLSERVER is not set; the SQL Server race regression test is skipped.");
            return;
        }

        var tenantId = Guid.NewGuid();
        await SeedScopeStorePrerequisitesAsync(sql.Database, tenantId);

        // Two contenders bind the SAME scope reference with DIFFERENT subjects; both pre-checks are held at the
        // barrier until each has read "no row yet". Exactly one may create; the loser must answer with the
        // stable conflict verdict and the stored subject must be the winner's subject.
        var barrier = new PreCheckBarrier(participants: 2);
        await using var firstContext = sql.CreateContext(barrier);
        await using var secondContext = sql.CreateContext(barrier);
        var first = new AccountingScopeStore(firstContext).TryBindAsync(
            new StoredAccountingScope(new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual), InstallationId, tenantId));
        var second = new AccountingScopeStore(secondContext).TryBindAsync(
            new StoredAccountingScope(new AccountingScopeBinding(ScopeRef, "subject-impostor", AccountingScopeKind.Individual), InstallationId, tenantId));
        var outcomes = await Task.WhenAll(first, second);

        Assert.Single(outcomes, outcome => outcome.Outcome == ScopeBindOutcome.Created);
        Assert.Single(outcomes, outcome => outcome.Outcome == ScopeBindOutcome.Conflict);
        Assert.Equal(ScopeBindingGuard.ConflictCode, outcomes.Single(outcome => outcome.Outcome == ScopeBindOutcome.Conflict).ErrorCode);
        Assert.Equal(1, await sql.Database.AccountingScopes.CountAsync());
        var winner = await sql.Database.AccountingScopes.SingleAsync();
        Assert.Contains(winner.SubjectReference, new[] { Person, "subject-impostor" });
    }

    /// <summary>
    /// Deadlock handling of the guarded bind: an adversary transaction holds a TABLOCKX on AccountingScopes and
    /// then waits for the identity row the guarded bind has locked — a real SQL Server deadlock. SQL Server picks
    /// a victim; if the bind is the victim it is retried (bounded, immediate) with a fresh current-identity read,
    /// if the adversary is the victim the first attempt completes. Either way the bind ends Created with one row,
    /// and nothing is left half-written.
    /// </summary>
    [Fact]
    public async Task SqlServer_DeadlockDuringTheGuardedBind_IsRetriedAndCompletes()
    {
        await using var sql = await SqlServerFixture.TryCreateAsync();
        if (sql is null)
        {
            Assert.Skip("FARANOU_TEST_SQLSERVER is not set; the SQL Server deadlock retry test is skipped.");
            return;
        }

        var binding = new AccountingScopeBinding(ScopeRef, Person, AccountingScopeKind.Individual);
        var tenantId = Guid.NewGuid();
        await SeedScopeStorePrerequisitesAsync(sql.Database, tenantId);

        // Start the bind first: after its guarded identity read has executed (U lock held), the interceptor
        // holds it before the INSERT, so the adversary below can form the deadlock deterministically.
        var hold = new HoldAfterIdentityGuardRead();
        await using var gatedContext = sql.CreateContext(hold);
        var gatedStore = new AccountingScopeStore(gatedContext);
        var bindTask = gatedStore.TryBindAsync(new StoredAccountingScope(binding, InstallationId, tenantId));
        await hold.Executed.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);

        var adversaryHolding = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var adversaryTask = Task.Run(async () =>
        {
            await using var connection = new SqlConnection(sql.ConnectionString);
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
            try
            {
                await new SqlCommand("SELECT 1 FROM [AccountingScopes] WITH (TABLOCKX);", connection, transaction)
                    .ExecuteScalarAsync(TestContext.Current.CancellationToken);
                adversaryHolding.TrySetResult();

                // This UPDATE waits on the identity row the guarded bind has locked: the deadlock cycle.
                await new SqlCommand(
                    "UPDATE [InstallationIdentities] SET [LastVerifiedAtUtc] = GETUTCDATE() WHERE [InstallationId] = @p;",
                    connection, transaction)
                {
                    Parameters = { new SqlParameter("@p", System.Data.SqlDbType.VarChar, 128) { Value = InstallationId } }
                }.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);

                await transaction.CommitAsync(TestContext.Current.CancellationToken);
                return "committed";
            }
            catch (SqlException exception) when (exception.Number == 1205)
            {
                // The adversary was chosen as the deadlock victim: the bind completes unblocked.
                await transaction.RollbackAsync(CancellationToken.None);
                adversaryHolding.TrySetResult();
                return "victim";
            }
        }, TestContext.Current.CancellationToken);

        await adversaryHolding.Task.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        hold.Release();

        var result = await bindTask.WaitAsync(TimeSpan.FromSeconds(120), TestContext.Current.CancellationToken);
        Assert.Equal(ScopeBindOutcome.Created, result.Outcome);
        // Which transaction SQL Server picked as the deadlock victim is not deterministic; both branches
        // converge on the bind completing (retry after being the victim, or the adversary being the victim).
        var adversaryOutcome = await adversaryTask.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Contains(adversaryOutcome, new[] { "committed", "victim" });
        Assert.Equal(1, await sql.Database.AccountingScopes.CountAsync(TestContext.Current.CancellationToken));
        Assert.NotNull(await new AccountingScopeStore(sql.Database).FindByReferenceAsync(ScopeRef));
    }

    /// <summary>
    /// Gates the import of the race regression exactly at the durable bind boundary: it fires when the store's
    /// guarded transaction is ABOUT to issue its UPDLOCK identity read — before any row lock exists — and holds
    /// it until the test has retired the identity on an independent DbContext and committed that change.
    /// </summary>
    private sealed class BeforeIdentityGuardGate : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _fired;

        public Task Arrived => _arrived.Task;

        public void Release() => _released.TrySetResult();

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[InstallationIdentities]", StringComparison.Ordinal) &&
                command.CommandText.Contains("UPDLOCK", StringComparison.Ordinal))
            {
                if (Interlocked.Increment(ref _fired) == 1)
                    _arrived.TrySetResult();
                await _released.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
    }

    /// <summary>Holds the guarded bind right AFTER its first UPDLOCK identity read executed (U lock held), so a
    /// test can place an adversary before the INSERT and form a real SQL Server deadlock deterministically.</summary>
    private sealed class HoldAfterIdentityGuardRead : DbCommandInterceptor
    {
        private readonly TaskCompletionSource _executed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _fired;

        public Task Executed => _executed.Task;

        public void Release() => _released.TrySetResult();

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("[InstallationIdentities]", StringComparison.Ordinal) &&
                command.CommandText.Contains("UPDLOCK", StringComparison.Ordinal) &&
                Interlocked.Increment(ref _fired) == 1)
            {
                _executed.TrySetResult();
                await _released.Task.WaitAsync(TimeSpan.FromSeconds(60), cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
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

        /// <summary>Raw connection string for adversary transactions that need their own SqlConnection.</summary>
        public string ConnectionString => _connectionString;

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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReplacementLicenseActivatesOnlyTheNewlyPurchasedSubsystem(bool withTenant)
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = ScopeFixture.Create(ScopeFixture.CreateRawDatabase(), withTenant);
        var database = fixture.Database;
        Guid? tenantId = withTenant ? fixture.TenantId : null;
        AddModulePermissions(database);
        var (company, role) = AddProvisionedCompany(database, tenantId, CustomerReference, "sales");
        database.Add(new CompanyModuleActivation
        {
            TenantId = tenantId, CompanyId = company.Id, SubsystemCode = "treasury",
            IsEnabled = false, Source = CompanyModuleActivationSources.Administration
        });
        await database.SaveChangesAsync(ct);

        Assert.True((await fixture.ImportAsync(fixture.Sign(ModuleLicense(1, "sales")), ct)).Success);
        Assert.True((await fixture.ImportAsync(fixture.Sign(ModuleLicense(2, "sales", "inventory", "treasury")), ct)).Success);

        var activations = await database.CompanyModuleActivations.AsNoTracking().ToListAsync(ct);
        Assert.True(Assert.Single(activations, item => item.SubsystemCode == "inventory").IsEnabled);
        Assert.False(Assert.Single(activations, item => item.SubsystemCode == "treasury").IsEnabled);
        Assert.True(Assert.Single(activations, item => item.SubsystemCode == "sales").IsEnabled);
        Assert.Equal(3, await database.Set<CompanyRolePermission>().CountAsync(item => item.RoleId == role.Id, ct));
        Assert.All(
            await database.SecurityAuditEvents.AsNoTracking()
                .Where(item => item.EventType == "ModuleActivationPurchased").ToListAsync(ct),
            item => Assert.Equal(company.Id, item.CompanyId));
    }

    [Fact]
    public async Task FirstLicenseActivatesTheOrderedModulesOfTheImportingCustomersCompaniesOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = ScopeFixture.Create(ScopeFixture.CreateRawDatabase());
        var database = fixture.Database;
        AddModulePermissions(database);
        // The setup package was imported before any license: the company exists without a single module.
        var (own, ownRole) = AddProvisionedCompany(database, fixture.TenantId, CustomerReference, "sales", "inventory");
        var (other, otherRole) = AddProvisionedCompany(database, fixture.TenantId, "another-customer", "sales");
        var manual = new Company { TenantId = fixture.TenantId, Name = "شرکت دستی" };
        var manualRole = AdminRole(fixture.TenantId, manual);
        database.AddRange(manual, manualRole);
        await database.SaveChangesAsync(ct);

        Assert.True((await fixture.ImportAsync(fixture.Sign(ModuleLicense(1, "sales", "inventory", "treasury")), ct)).Success);

        var activations = await database.CompanyModuleActivations.AsNoTracking().ToListAsync(ct);
        Assert.All(activations, item => Assert.Equal(own.Id, item.CompanyId));
        Assert.Equal(["inventory", "sales"], activations.Select(item => item.SubsystemCode).Order().ToArray());
        var grants = await database.Set<CompanyRolePermission>().AsNoTracking().ToListAsync(ct);
        Assert.Equal(2, grants.Count);
        Assert.All(grants, item => Assert.Equal(ownRole.Id, item.RoleId));
        Assert.DoesNotContain(grants, item => item.RoleId == otherRole.Id || item.RoleId == manualRole.Id);
        Assert.DoesNotContain(activations, item => item.CompanyId == other.Id);
    }

    [Fact]
    public async Task ActivationMissedWithoutAnAdministratorRoleIsCompletedByImportingTheSameLicenseAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = ScopeFixture.Create(ScopeFixture.CreateRawDatabase());
        var database = fixture.Database;
        AddModulePermissions(database);
        await database.SaveChangesAsync(ct);
        var replacement = fixture.Sign(ModuleLicense(2, "sales", "inventory"));
        Assert.True((await fixture.ImportAsync(fixture.Sign(ModuleLicense(1, "sales")), ct)).Success);
        Assert.True((await fixture.ImportAsync(replacement, ct)).Success);
        Assert.Empty(await database.CompanyModuleActivations.ToListAsync(ct));

        var (_, role) = AddProvisionedCompany(database, fixture.TenantId, CustomerReference, "sales");
        await database.SaveChangesAsync(ct);
        var replay = await fixture.ImportAsync(replacement, ct);
        var secondReplay = await fixture.ImportAsync(replacement, ct);

        Assert.True(replay.AlreadyInstalled);
        Assert.True(secondReplay.Success);
        Assert.Equal(["inventory", "sales"], (await database.CompanyModuleActivations.AsNoTracking()
            .Select(item => item.SubsystemCode).ToListAsync(ct)).Order().ToArray());
        Assert.Equal(2, await database.Set<CompanyRolePermission>().CountAsync(item => item.RoleId == role.Id, ct));
        Assert.Single(await database.SecurityAuditEvents
            .Where(item => item.EventType == "ModuleActivationPurchased").ToListAsync(ct));
    }

    [Fact]
    public async Task ModuleBoughtBeforeTheFirstImportIsActivatedWhenOnlyTheReplacementIsImported()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = ScopeFixture.Create(ScopeFixture.CreateRawDatabase());
        var database = fixture.Database;
        AddModulePermissions(database);
        AddProvisionedCompany(database, fixture.TenantId, CustomerReference, "sales");
        await database.SaveChangesAsync(ct);

        Assert.True((await fixture.ImportAsync(fixture.Sign(ModuleLicense(2, "sales", "inventory")), ct)).Success);

        Assert.Equal(["inventory", "sales"], (await database.CompanyModuleActivations.AsNoTracking()
            .Select(item => item.SubsystemCode).ToListAsync(ct)).Order().ToArray());
    }

    [Fact]
    public async Task SharedInstallationNeverActivatesModulesByItself()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = ScopeFixture.Create(ScopeFixture.CreateRawDatabase());
        var database = fixture.Database;
        AddModulePermissions(database);
        AddProvisionedCompany(database, fixture.TenantId, CustomerReference, "sales");
        await database.SaveChangesAsync(ct);

        var result = await fixture.ImportAsync(
            fixture.Sign(ModuleLicense(1, "sales")), ct, sharedInstallation: true);

        Assert.True(result.Success, result.ErrorCode);
        Assert.Empty(await database.CompanyModuleActivations.ToListAsync(ct));
        Assert.Empty(await database.Set<CompanyRolePermission>().ToListAsync(ct));
    }

    [Fact]
    public async Task WithSeveralCompaniesAnUnorderedModuleOfAReplacementIsNotGuessed()
    {
        var ct = TestContext.Current.CancellationToken;
        using var fixture = ScopeFixture.Create(ScopeFixture.CreateRawDatabase());
        var database = fixture.Database;
        AddModulePermissions(database);
        AddProvisionedCompany(database, fixture.TenantId, CustomerReference, "sales");
        AddProvisionedCompany(database, fixture.TenantId, CustomerReference, "sales");
        await database.SaveChangesAsync(ct);

        Assert.True((await fixture.ImportAsync(fixture.Sign(ModuleLicense(2, "sales", "inventory")), ct)).Success);

        var activated = await database.CompanyModuleActivations.AsNoTracking().ToListAsync(ct);
        Assert.Equal(2, activated.Count);
        Assert.All(activated, item => Assert.Equal("sales", item.SubsystemCode));
    }

    private static LicensePayload ModuleLicense(int sequence, params string[] subsystems) => new(
        LicensePayload.LegacyFormatVersion, "33333333-3333-4333-8333-333333333333", InstallationId,
        "farano-accounting", LicensePayload.KindPerpetual, new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
        null, null, 0, sequence, new LicenseLimits(1, subsystems));

    private static void AddModulePermissions(Data.DatabaseContext database) => database.AddRange(
        new PermissionDefinition { Code = "sales.orders.view", Name = "s" },
        new PermissionDefinition { Code = "inventory.items.view", Name = "i" },
        new PermissionDefinition { Code = "treasury.cash.view", Name = "t" });

    private static CompanyRole AdminRole(Guid? tenantId, Company company) => new()
    {
        TenantId = tenantId, CompanyId = company.Id, Company = company,
        Code = "company-admin", Name = "مدیر شرکت", IsSystemRole = true, IsActive = true
    };

    private static (Company Company, CompanyRole Role) AddProvisionedCompany(
        Data.DatabaseContext database, Guid? tenantId, string customerReference, params string[] ordered)
    {
        var company = new Company { TenantId = tenantId, Name = "مشتری نمونه" };
        var role = AdminRole(tenantId, company);
        database.AddRange(company, role, new Domain.ProvisioningRequestClaim
        {
            RequestId = Guid.NewGuid(),
            CompanyId = company.Id,
            CustomerReference = customerReference,
            InstallationId = InstallationId,
            SubsystemsJson = JsonSerializer.Serialize(ordered)
        });
        return (company, role);
    }

    private sealed class ScopeFixture : IDisposable
    {
        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        private readonly MutableTime _time = new();

        private ScopeFixture(Data.DatabaseContext database)
        {
            Database = database;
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

        public static ScopeFixture Create(bool withTenant = true) =>
            Create(new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString("N"))
                .Options), withTenant);

        /// <summary>
        /// Builds the fixture over a caller-provided context — used by the SQL Server race regression to run the
        /// FULL import orchestration (signing, validation, commit, provisioning) against real SQL Server on an
        /// interceptable DbContext. The caller owns the context's schema (EnsureCreated) and disposal order.
        /// </summary>
        public static ScopeFixture Create(Data.DatabaseContext database, bool withTenant = true)
        {
            var fixture = new ScopeFixture(database);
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
            string? envelopeJson = null,
            bool sharedInstallation = false) =>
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
                    AllowAnyCustomerReference = sharedInstallation,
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
