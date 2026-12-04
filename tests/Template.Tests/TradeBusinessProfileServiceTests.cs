using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Profiles;
using Xunit;

namespace Template.Tests;

public sealed class TradeBusinessProfileServiceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly TradeCompanyAccessContext Context = new(UserId, Guid.NewGuid(), Guid.NewGuid());

    private readonly FakeProfileStore store = new();
    private readonly TradeBusinessProfileService service;

    public TradeBusinessProfileServiceTests()
    {
        service = new TradeBusinessProfileService(store, new FixedTimeProvider(), new StaticTradeEntitlement(true));
    }

    private static PublishTradeBusinessProfileRequest Publish(
        int? maxItemsPerCase = 10, int? maxItemsPerProforma = 5, int? maxCurrentProformasPerCase = 1,
        bool? allowSellerChange = null, int? maxCurrentOrderRegistrationsPerCase = 1,
        IReadOnlyList<string?>? incoterms = null) => new(
        maxItemsPerCase, maxItemsPerProforma, maxCurrentProformasPerCase, allowSellerChange,
        maxCurrentOrderRegistrationsPerCase,
        incoterms ?? ["EXW", "FOB", "CIF"]);

    private static IReadOnlyDictionary<string, string[]> Errors(TradeBusinessProfileResult<TradeBusinessProfileDetail> result) =>
        result.Errors!;

    [Fact]
    public async Task GetActive_WithoutAnyVersionIsNotFound()
    {
        var result = await service.GetActiveAsync(Context, CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.NotFound, result.Outcome);
        Assert.Null(result.Value);
        Assert.Equal((Context.TenantId, Context.CompanyId), store.Queries.Single());
    }

    [Fact]
    public async Task GetActive_ReturnsTheHighestVersionWithCanonicalIncoterms()
    {
        await service.PublishAsync(Context, Publish(), CancellationToken.None);
        await service.PublishAsync(
            Context, Publish(maxItemsPerCase: 12, allowSellerChange: true), CancellationToken.None);

        var result = await service.GetActiveAsync(Context, CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.Success, result.Outcome);
        Assert.Equal(2, result.Value!.ProfileVersion);
        Assert.Equal(12, result.Value.MaxItemsPerCase);
        Assert.True(result.Value.AllowProformaSellerChange);
        Assert.False(result.Value.IsInitialVersion);
        // Canonical order of the catalog (ICC publication order), not the order the caller sent.
        Assert.Equal(["EXW", "FOB", "CIF"], result.Value.AllowedIncoterms);
        Assert.Equal(UserId, result.Value.CreatedByUserId);
        Assert.Equal(new DateTime(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc), result.Value.CreatedAtUtc);
    }

    [Fact]
    public async Task GetVersion_WithANonPositiveNumberIsRejectedWithoutReadingTheStore()
    {
        var result = await service.GetVersionAsync(Context, 0, CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("profileVersion", Errors(result).Keys);
        Assert.Empty(store.Queries);
    }

    [Fact]
    public async Task GetVersion_OfAnotherVersionNumberIsNotFound()
    {
        await service.PublishAsync(Context, Publish(), CancellationToken.None);

        var missing = await service.GetVersionAsync(Context, 9, CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.NotFound, missing.Outcome);
    }

    [Fact]
    public async Task GetVersion_ReturnsTheRequestedVersionNotTheActiveOne()
    {
        await service.PublishAsync(Context, Publish(maxItemsPerCase: 10), CancellationToken.None);
        await service.PublishAsync(Context, Publish(maxItemsPerCase: 20), CancellationToken.None);

        var first = await service.GetVersionAsync(Context, 1, CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.Success, first.Outcome);
        Assert.Equal(1, first.Value!.ProfileVersion);
        Assert.Equal(10, first.Value.MaxItemsPerCase);
        Assert.True(first.Value.IsInitialVersion);
    }

    [Fact]
    public async Task ListVersions_ReturnsTheHistoryLowestFirst()
    {
        await service.PublishAsync(Context, Publish(maxItemsPerCase: 10), CancellationToken.None);
        await service.PublishAsync(Context, Publish(maxItemsPerCase: 11), CancellationToken.None);

        var result = await service.ListVersionsAsync(Context, CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.Success, result.Outcome);
        Assert.Equal([1, 2], result.Value!.Versions.Select(version => version.ProfileVersion));
        Assert.Equal([10, 11], result.Value!.Versions.Select(version => version.MaxItemsPerCase));
    }

    [Fact]
    public async Task Publish_WithoutAnyExistingProfileCreatesVersionOne()
    {
        var result = await service.PublishAsync(Context, Publish(), CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.Success, result.Outcome);
        Assert.Equal(1, result.Value!.ProfileVersion);
        Assert.True(result.Value.IsInitialVersion);
        Assert.Single(store.Added);
        Assert.Equal(Context.TenantId, store.Added[0].Profile.TenantId);
        Assert.Equal(Context.CompanyId, store.Added[0].Profile.CompanyId);
    }

    [Fact]
    public async Task Publish_AppendsTheNextVersionAndNeverChangesEarlierOnes()
    {
        await service.PublishAsync(Context, Publish(maxItemsPerCase: 10), CancellationToken.None);
        await service.PublishAsync(
            Context, Publish(maxItemsPerCase: 30, maxItemsPerProforma: 3, maxCurrentProformasPerCase: 2,
                allowSellerChange: true, maxCurrentOrderRegistrationsPerCase: 4, incoterms: ["FCA"]),
            CancellationToken.None);

        Assert.Equal([1, 2], store.Added.Select(item => item.Profile.ProfileVersion));
        Assert.Equal([10, 30], store.Added.Select(item => item.Profile.MaxItemsPerCase));
        Assert.Equal([1, 2], store.Added.Select(item => item.Profile.MaxCurrentProformasPerCase));
        Assert.Equal([false, true], store.Added.Select(item => item.Profile.AllowProformaSellerChange));
        Assert.Equal([1, 4], store.Added.Select(item => item.Profile.MaxCurrentOrderRegistrationsPerCase));
        Assert.Equal(["FCA"], store.Added[1].Policy.AllowedCodes);
    }

    [Fact]
    public async Task Publish_WithAnInvalidCapIsRejectedPerFieldWithoutEchoingTheValue()
    {
        var result = await service.PublishAsync(
            Context,
            Publish(maxItemsPerCase: 0, maxItemsPerProforma: -3, maxCurrentProformasPerCase: 0,
                maxCurrentOrderRegistrationsPerCase: -1),
            CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.ValidationFailed, result.Outcome);
        var errors = Errors(result);
        Assert.Equal(
            ["maxCurrentOrderRegistrationsPerCase", "maxCurrentProformasPerCase", "maxItemsPerCase", "maxItemsPerProforma"],
            errors.Keys.Order().ToArray());
        Assert.Null(result.Value);
        Assert.Empty(store.Added);
        foreach (var messages in errors.Values)
        {
            Assert.All(messages, message => Assert.DoesNotContain("0", message, StringComparison.Ordinal));
            Assert.All(messages, message => Assert.DoesNotContain("-3", message, StringComparison.Ordinal));
            Assert.All(messages, message => Assert.DoesNotContain("-1", message, StringComparison.Ordinal));
        }
    }

    [Fact]
    public async Task Publish_WithNullCapsIsRejected()
    {
        var result = await service.PublishAsync(
            Context, Publish(maxItemsPerCase: null, maxItemsPerProforma: null), CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("maxItemsPerCase", Errors(result).Keys);
        Assert.Contains("maxItemsPerProforma", Errors(result).Keys);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Publish_WithAnEmptyIncotermListIsRejectedBecauseNoRestrictionIsTheFullCatalog()
    {
        var empty = await service.PublishAsync(Context, Publish(incoterms: []), CancellationToken.None);
        // A request built without the list at all: the helper would fall back to a valid default, so this
        // request carries a null list the way a bare JSON body without the field does.
        var missing = await service.PublishAsync(
            Context, new PublishTradeBusinessProfileRequest(10, 5, 1, null, 1, null), CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.ValidationFailed, empty.Outcome);
        Assert.Contains("allowedIncoterms", Errors(empty).Keys);
        Assert.Equal(TradeBusinessProfileOutcome.ValidationFailed, missing.Outcome);
        Assert.Contains("allowedIncoterms", Errors(missing).Keys);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Publish_WithAnUnknownOrDuplicateIncotermIsRejectedWithoutEchoingTheCode()
    {
        var unknown = await service.PublishAsync(
            Context, Publish(incoterms: ["FOB", "NOT-A-RULE"]), CancellationToken.None);
        var duplicate = await service.PublishAsync(
            Context, Publish(incoterms: ["FOB", "fob"]), CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.ValidationFailed, unknown.Outcome);
        Assert.Equal(TradeBusinessProfileOutcome.ValidationFailed, duplicate.Outcome);
        Assert.All(Errors(unknown).Values.SelectMany(messages => messages),
            message => Assert.DoesNotContain("NOT-A-RULE", message, StringComparison.Ordinal));
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Publish_WhenAConcurrentPublishWinsLosesWithDuplicateVersion()
    {
        await service.PublishAsync(Context, Publish(), CancellationToken.None);
        store.NextAddOutcome = TradeBusinessProfileSaveOutcome.DuplicateVersion;

        var result = await service.PublishAsync(
            Context, Publish(maxItemsPerCase: 99), CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.DuplicateVersion, result.Outcome);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Publish_ForACompanyWithoutEntitlementIsRefusedBeforeAnyStoreCall()
    {
        var deniedService = new TradeBusinessProfileService(
            store, new FixedTimeProvider(), new StaticTradeEntitlement(false));

        var read = await deniedService.GetActiveAsync(Context, CancellationToken.None);
        var publish = await deniedService.PublishAsync(Context, Publish(), CancellationToken.None);

        Assert.Equal(TradeBusinessProfileOutcome.ModuleUnavailable, read.Outcome);
        Assert.Equal(TradeBusinessProfileOutcome.ModuleUnavailable, publish.Outcome);
        Assert.Empty(store.Queries);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task EveryReadAndWriteIsBoundToTheContextPairAndNeverSeesAnotherCompany()
    {
        var other = new TradeCompanyAccessContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        await service.PublishAsync(Context, Publish(maxItemsPerCase: 10), CancellationToken.None);
        var otherActive = await service.GetActiveAsync(other, CancellationToken.None);
        var otherVersions = await service.ListVersionsAsync(other, CancellationToken.None);

        // The other pair owns no profile, so both reads answer NotFound and the first company's
        // version is never served across the company boundary.
        Assert.Equal(TradeBusinessProfileOutcome.NotFound, otherActive.Outcome);
        Assert.Equal(TradeBusinessProfileOutcome.NotFound, otherVersions.Outcome);
        Assert.Null(otherVersions.Value);
        Assert.Single(store.Queries, query => (query.Item1, query.Item2) == (Context.TenantId, Context.CompanyId));
        Assert.Equal(2, store.Queries.Count(query => (query.Item1, query.Item2) == (other.TenantId, other.CompanyId)));
    }

    private sealed class FakeProfileStore : ITradeBusinessProfileStore
    {
        public List<(Guid TenantId, Guid CompanyId)> Queries { get; } = [];
        public List<(TradeBusinessProfile Profile, CompanyIncotermPolicy Policy)> Added { get; } = [];
        public TradeBusinessProfileSaveOutcome NextAddOutcome { get; set; } = TradeBusinessProfileSaveOutcome.Saved;

        private readonly Dictionary<(Guid, Guid), List<TradeBusinessProfileSnapshot>> rows = [];

        public Task<TradeBusinessProfileSnapshot?> FindActiveAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
        {
            Queries.Add((tenantId, companyId));
            var versions = VersionsFor(tenantId, companyId);
            return Task.FromResult(versions.Count == 0 ? null : versions.MaxBy(snapshot => snapshot.Profile.ProfileVersion));
        }

        public Task<TradeBusinessProfileSnapshot?> FindVersionAsync(
            Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken)
        {
            Queries.Add((tenantId, companyId));
            var snapshot = VersionsFor(tenantId, companyId)
                .FirstOrDefault(item => item.Profile.ProfileVersion == profileVersion);
            return Task.FromResult(snapshot);
        }

        public Task<IReadOnlyList<TradeBusinessProfileVersionSummary>> ListVersionsAsync(
            Guid tenantId, Guid companyId, CancellationToken cancellationToken)
        {
            Queries.Add((tenantId, companyId));
            IReadOnlyList<TradeBusinessProfileVersionSummary> versions = VersionsFor(tenantId, companyId)
                .OrderBy(snapshot => snapshot.Profile.ProfileVersion)
                .Select(snapshot => new TradeBusinessProfileVersionSummary(
                    snapshot.Profile.ProfileVersion,
                    snapshot.Profile.MaxItemsPerCase,
                    snapshot.Profile.MaxItemsPerProforma,
                    snapshot.Profile.MaxCurrentProformasPerCase,
                    snapshot.Profile.MaxCurrentOrderRegistrationsPerCase,
                    snapshot.Profile.AllowProformaSellerChange,
                    snapshot.CreatedByUserId,
                    snapshot.CreatedAtUtc))
                .ToList();
            return Task.FromResult(versions);
        }

        public Task<bool> VersionExistsAsync(Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken) =>
            Task.FromResult(VersionsFor(tenantId, companyId).Any(item => item.Profile.ProfileVersion == profileVersion));

        public Task<TradeBusinessProfileSaveOutcome> AddAsync(
            TradeBusinessProfile profile,
            CompanyIncotermPolicy allowedIncoterms,
            Guid createdByUserId,
            DateTime createdAtUtc,
            CancellationToken cancellationToken)
        {
            Added.Add((profile, allowedIncoterms));
            if (NextAddOutcome == TradeBusinessProfileSaveOutcome.DuplicateVersion)
            {
                return Task.FromResult(TradeBusinessProfileSaveOutcome.DuplicateVersion);
            }

            var key = (profile.TenantId, profile.CompanyId);
            rows.TryAdd(key, []);
            rows[key].Add(new TradeBusinessProfileSnapshot(profile, allowedIncoterms, createdByUserId, createdAtUtc));
            return Task.FromResult(TradeBusinessProfileSaveOutcome.Saved);
        }

        private List<TradeBusinessProfileSnapshot> VersionsFor(Guid tenantId, Guid companyId) =>
            rows.TryGetValue((tenantId, companyId), out var versions) ? versions : [];
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);
    }

    private sealed class StaticTradeEntitlement(bool enabled) : ITradeModuleEntitlement
    {
        public Task<bool> IsEnabledForCompanyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(enabled);
    }
}
