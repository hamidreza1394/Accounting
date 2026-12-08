using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Application.Licensing;
using Faranou.Modules.Trade.Application.Profiles;
using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Application.Products;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Products;
using Faranou.Modules.Trade.Domain.Profiles;
using Xunit;

namespace Template.Tests;

public sealed class TradeImportCaseServiceTests
{
    private static readonly Guid UserId = Guid.NewGuid();
    private static readonly TradeCompanyAccessContext Context = new(UserId, Guid.NewGuid(), Guid.NewGuid());
    private static readonly DateTime Now = new(2026, 12, 5, 8, 0, 0, DateTimeKind.Utc);

    private readonly FakeImportCaseStore store = new();
    private readonly FakeProductStore products = new();
    private readonly ImportCaseService service;

    public TradeImportCaseServiceTests()
    {
        service = new ImportCaseService(
            store, new FakeProfileStore(ProfileVersion: 1, MaxItemsPerCase: 2), products, new FixedTimeProvider(), new StaticTradeEntitlement(true));
    }

    private static CreateImportCaseRequest Create(
        string? caseNumber = "FM-1001",
        IReadOnlyList<Guid?>? productIds = null,
        Guid? replacesImportCaseId = null,
        string? replacementReason = null,
        string? replacementEvidenceReference = null) => new(
        caseNumber, productIds ?? [], replacesImportCaseId, replacementReason, replacementEvidenceReference);

    private static IReadOnlyDictionary<string, string[]> Errors(ImportCaseResult<ImportCaseDetail> result) => result.Errors!;

    // ---- list and detail ----

    [Fact]
    public async Task List_ClampsThePageAndPassesTheSearchToTheStore()
    {
        var result = await service.ListAsync(Context, new ImportCaseListQuery("fm-1001", Page: -3, PageSize: 500), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.Success, result.Outcome);
        Assert.Equal(1, result.Value!.Page);
        Assert.Equal(100, result.Value.PageSize);
        Assert.Equal("fm-1001", store.LastListFilter!.Search);
        Assert.Equal((Context.TenantId, Context.CompanyId), store.Queries.Single());
    }

    [Fact]
    public async Task List_AndGet_ForACompanyWithoutEntitlementAreRefusedBeforeAnyStoreCall()
    {
        var denied = new ImportCaseService(
            store, new FakeProfileStore(ProfileVersion: 1, MaxItemsPerCase: 2), products, new FixedTimeProvider(), new StaticTradeEntitlement(false));

        var list = await denied.ListAsync(Context, new ImportCaseListQuery(null, 1, 20), CancellationToken.None);
        var get = await denied.GetAsync(Context, Guid.NewGuid(), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ModuleUnavailable, list.Outcome);
        Assert.Equal(ImportCaseOutcome.ModuleUnavailable, get.Outcome);
        Assert.Empty(store.Queries);
    }

    [Fact]
    public async Task Get_OfAnotherCompanyIsNotFoundAndNeverServesForeignRows()
    {
        var created = await service.CreateAsync(Context, Create(), CancellationToken.None);
        Assert.Equal(ImportCaseOutcome.Success, created.Outcome);

        var other = new TradeCompanyAccessContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var foreign = await service.GetAsync(other, created.Value!.Id, CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.NotFound, foreign.Outcome);
        // The other pair is resolved server-side too; the store simply owns no row for it.
        Assert.Equal((other.TenantId, other.CompanyId), store.Queries.Last());
    }

    // ---- create ----

    [Fact]
    public async Task Create_WithoutAnActiveProfileIsRefusedWithProfileUnavailable()
    {
        var noProfile = new ImportCaseService(
            store, new FakeProfileStore(NoProfile: true), products, new FixedTimeProvider(), new StaticTradeEntitlement(true));

        var result = await noProfile.CreateAsync(Context, Create(), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ProfileUnavailable, result.Outcome);
        Assert.Null(result.Value);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Create_RecordsTheActiveProfileVersionAndCapWithTheCreationHistory()
    {
        var result = await service.CreateAsync(Context, Create(productIds: [products.Seed("PRD-1")]), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.Success, result.Outcome);
        var added = Assert.Single(store.Added);
        Assert.Equal(Context.TenantId, added.TenantId);
        Assert.Equal(Context.CompanyId, added.CompanyId);
        Assert.Equal("FM-1001", added.CaseNumber.Display);
        Assert.Equal(1, added.ProfileVersion);
        Assert.Equal(2, added.MaxItemsPerCase);
        Assert.Equal(UserId, added.CreatedByUserId);
        Assert.Equal(Now, added.CreatedAtUtc);
        var line = Assert.Single(added.Items);
        Assert.Equal(1, line.LineNumber);
        Assert.Equal("PRD-1", line.Product.Code);
        Assert.Equal(Context.CompanyId, line.Product.CompanyId);
        var history = Assert.Single(added.ItemHistory);
        Assert.Equal(ImportCaseItemChangeKind.Added, history.Kind);
        Assert.Null(history.Reason);
        Assert.Equal(UserId, history.ActorUserId);
    }

    [Fact]
    public async Task Create_ResolvesProductsUnderBothTheTenantAndTheCompanyOfTheContext()
    {
        products.Seed("PRD-1");

        var result = await service.CreateAsync(
            Context, Create(productIds: [products.IdOf("PRD-1")]), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.Success, result.Outcome);
        var line = Assert.Single(result.Value!.Items);
        Assert.Equal("PRD-1", line.Product.Code);
        Assert.NotEmpty(products.Lookups);
        Assert.All(products.Lookups, lookup => Assert.Equal((Context.TenantId, Context.CompanyId), lookup));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Create_NeverResolvesAProductOfAnotherTenantOrAnotherCompany(bool foreignTenant)
    {
        var productId = products.SeedUnder(
            foreignTenant ? Guid.NewGuid() : Context.TenantId, foreignTenant ? Context.CompanyId : Guid.NewGuid(), "PRD-F");

        var result = await service.CreateAsync(Context, Create(productIds: [productId]), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Create_RejectsAnOverCapProductListBeforeResolvingProducts()
    {
        // The profile cap (2 here) is already known: an over-cap list is refused before any product
        // lookup, so a request full of repeated identifiers cannot drive a lookup per identifier.
        products.Seed("PRD-1");
        var overCap = new List<Guid?> { products.IdOf("PRD-1"), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        var result = await service.CreateAsync(Context, Create(productIds: overCap), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("productIds", Errors(result).Keys);
        Assert.Empty(products.Lookups);
    }

    [Fact]
    public async Task Create_WithAnUnknownProductIsRejectedWithoutEchoingTheIdentifier()
    {
        var unknownId = Guid.NewGuid();
        var result = await service.CreateAsync(Context, Create(productIds: [unknownId]), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("productIds", Errors(result).Keys);
        Assert.All(Errors(result).Values.SelectMany(messages => messages),
            message => Assert.DoesNotContain(unknownId.ToString(), message, StringComparison.Ordinal));
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Create_WithTheSameProductTwiceIsRejected()
    {
        var productId = products.Seed("PRD-1");
        var result = await service.CreateAsync(Context, Create(productIds: [productId, productId]), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("productIds", Errors(result).Keys);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Create_WithMoreProductsThanTheProfileCapIsRejected()
    {
        products.Seed("PRD-1");
        products.Seed("PRD-2");
        products.Seed("PRD-3");
        var result = await service.CreateAsync(
            Context, Create(productIds: [products.IdOf("PRD-1"), products.IdOf("PRD-2"), products.IdOf("PRD-3")]), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("productIds", Errors(result).Keys);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Create_WithAMissingCaseNumberIsRejectedPerFieldWithoutAnyStoreRead()
    {
        var result = await service.CreateAsync(Context, Create(caseNumber: "   "), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("caseNumber", Errors(result).Keys);
        Assert.Empty(store.Queries);
        Assert.Empty(store.Added);
    }

    [Fact]
    public async Task Create_WithADuplicateCaseNumberAnswersDuplicateBeforeTheStoreInsert()
    {
        var first = await service.CreateAsync(Context, Create(), CancellationToken.None);
        Assert.Equal(ImportCaseOutcome.Success, first.Outcome);

        var second = await service.CreateAsync(Context, Create(), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.DuplicateCaseNumber, second.Outcome);
        Assert.Single(store.Added);
    }

    [Fact]
    public async Task Create_WhenAConcurrentCaseWinsTheUniqueIndexLosesWithDuplicateCaseNumber()
    {
        store.NextAddOutcome = ImportCaseSaveOutcome.DuplicateCaseNumber;

        var result = await service.CreateAsync(Context, Create(), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.DuplicateCaseNumber, result.Outcome);
        Assert.Null(result.Value);
    }

    [Fact]
    public async Task Create_ReplacementCarriesItsReasonEvidenceAndReplacedCase()
    {
        var original = await service.CreateAsync(Context, Create(productIds: [products.Seed("PRD-1")]), CancellationToken.None);
        Assert.Equal(ImportCaseOutcome.Success, original.Outcome);
        products.Seed("PRD-2");

        var replacement = await service.CreateAsync(
            Context,
            Create(
                caseNumber: "FM-1002",
                productIds: [products.IdOf("PRD-2")],
                replacesImportCaseId: original.Value!.Id,
                replacementReason: "شمارهٔ پرونده در سامانهٔ تجارت اشتباه ثبت شد.",
                replacementEvidenceReference: "letter/2026/077"),
            CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.Success, replacement.Outcome);
        var added = store.Added[1];
        Assert.Equal(original.Value.Id, added.ReplacesImportCaseId);
        Assert.Equal("شمارهٔ پرونده در سامانهٔ تجارت اشتباه ثبت شد.", added.ReplacementReason);
        Assert.Equal("letter/2026/077", added.ReplacementEvidenceReference);
        // The replaced case itself is untouched: creation only reads it; a save is an item-change path.
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task Create_ReplacementWithoutReasonOrEvidenceIsRejectedPerField()
    {
        var result = await service.CreateAsync(
            Context, Create(replacesImportCaseId: Guid.NewGuid()), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("replacementReason", Errors(result).Keys);
        Assert.Contains("replacementEvidenceReference", Errors(result).Keys);
        Assert.Empty(store.Queries);
    }

    [Fact]
    public async Task Create_ReplacementOfACaseOfAnotherCompanyIsRejected()
    {
        var result = await service.CreateAsync(
            Context,
            Create(replacesImportCaseId: Guid.NewGuid(), replacementReason: "دلیل", replacementEvidenceReference: "ev/1"),
            CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("replacesImportCaseId", Errors(result).Keys);
        Assert.Empty(store.Added);
    }

    // ---- goods changes ----

    [Fact]
    public async Task AddItem_RecordsTheReasonInHistoryAndSavesWithTheReadRowVersion()
    {
        var created = await service.CreateAsync(Context, Create(), CancellationToken.None);
        store.Saved.Clear();
        products.Seed("PRD-1");

        var result = await service.AddItemAsync(
            Context, created.Value!.Id, new AddImportCaseItemRequest(products.IdOf("PRD-1"), "کالای فراموش‌شدهٔ پروانه"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.Success, result.Outcome);
        Assert.Equal(2, result.Value!.MaxItemsPerCase);
        var line = Assert.Single(result.Value.Items);
        Assert.Equal(1, line.LineNumber);
        var change = Assert.Single(result.Value.ItemHistory.Where(entry => entry.Kind == "Added"));
        Assert.Equal("کالای فراموش‌شدهٔ پروانه", change.Reason);
        Assert.Equal(UserId, change.ActorUserId);
        var save = Assert.Single(store.Saved);
        Assert.Equal(Context.TenantId, save.TenantId);
        Assert.Equal(Context.CompanyId, save.CompanyId);
        Assert.Equal(UserId, save.ActorUserId);
        Assert.Equal(Now, save.OccurredAtUtc);
        Assert.Equal([1, 2, 3], save.OriginalRowVersion);
    }

    [Fact]
    public async Task AddItem_WithAMissingReasonIsRejectedBeforeAnyStoreCall()
    {
        var result = await service.AddItemAsync(Context, Guid.NewGuid(), new AddImportCaseItemRequest(Guid.NewGuid(), "   "), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("reason", Errors(result).Keys);
        Assert.Empty(store.Queries);
    }

    [Fact]
    public async Task AddItem_OfAMissingCaseIsNotFound()
    {
        products.Seed("PRD-1");
        var result = await service.AddItemAsync(
            Context, Guid.NewGuid(), new AddImportCaseItemRequest(products.IdOf("PRD-1"), "دلیل"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.NotFound, result.Outcome);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task AddItem_OnALockedCaseIsRefusedWithItemsLocked()
    {
        var created = await service.CreateAsync(Context, Create(), CancellationToken.None);
        var locked = store.AggregateOf(created.Value!.Id);
        Assert.True(locked.LockItemsForOrderRegistration(Guid.NewGuid(), Now) == ImportCaseIssue.None);
        products.Seed("PRD-1");

        var result = await service.AddItemAsync(
            Context, created.Value.Id, new AddImportCaseItemRequest(products.IdOf("PRD-1"), "دلیل"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ItemsLocked, result.Outcome);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task AddItem_BeyondTheRecordedCapIsRejected()
    {
        products.Seed("PRD-1");
        products.Seed("PRD-2");
        products.Seed("PRD-3");
        var created = await service.CreateAsync(
            Context, Create(productIds: [products.IdOf("PRD-1"), products.IdOf("PRD-2")]), CancellationToken.None);

        var result = await service.AddItemAsync(
            Context, created.Value!.Id, new AddImportCaseItemRequest(products.IdOf("PRD-3"), "دلیل"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("productId", Errors(result).Keys);
        Assert.Empty(store.Saved);
    }

    [Fact]
    public async Task ReplaceItem_KeepsTheLineNumberAndRecordsBothSnapshots()
    {
        products.Seed("PRD-1");
        products.Seed("PRD-2");
        var created = await service.CreateAsync(Context, Create(productIds: [products.IdOf("PRD-1")]), CancellationToken.None);

        var result = await service.ReplaceItemAsync(
            Context, created.Value!.Id, 1, new ReplaceImportCaseItemRequest(products.IdOf("PRD-2"), "کالای اشتباه بارگیری شد"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.Success, result.Outcome);
        var line = Assert.Single(result.Value!.Items);
        Assert.Equal(1, line.LineNumber);
        Assert.Equal("PRD-2", line.Product.Code);
        Assert.Equal(2, result.Value.ItemHistory.Count);
        var replacement = result.Value.ItemHistory.Single(entry => entry.Kind == "Replaced");
        Assert.Equal(1, replacement.LineNumber);
        Assert.Equal("PRD-1", replacement.PreviousProduct!.Code);
        Assert.Equal("PRD-2", replacement.NewProduct!.Code);
        Assert.Equal("کالای اشتباه بارگیری شد", replacement.Reason);
    }

    [Fact]
    public async Task ReplaceItem_OfAMissingLineIsNotFound()
    {
        products.Seed("PRD-1");
        var created = await service.CreateAsync(Context, Create(productIds: [products.IdOf("PRD-1")]), CancellationToken.None);

        var result = await service.ReplaceItemAsync(
            Context, created.Value!.Id, 9, new ReplaceImportCaseItemRequest(products.IdOf("PRD-1"), "دلیل"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.NotFound, result.Outcome);
    }

    [Fact]
    public async Task ReplaceItem_WithTheSameProductIsRejected()
    {
        products.Seed("PRD-1");
        var created = await service.CreateAsync(Context, Create(productIds: [products.IdOf("PRD-1")]), CancellationToken.None);

        var result = await service.ReplaceItemAsync(
            Context, created.Value!.Id, 1, new ReplaceImportCaseItemRequest(products.IdOf("PRD-1"), "دلیل"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ValidationFailed, result.Outcome);
        Assert.Contains("productId", Errors(result).Keys);
    }

    [Fact]
    public async Task RemoveItem_RecordsTheRemovalAndKeepsTheDetailConsistent()
    {
        products.Seed("PRD-1");
        var created = await service.CreateAsync(Context, Create(productIds: [products.IdOf("PRD-1")]), CancellationToken.None);

        var result = await service.RemoveItemAsync(
            Context, created.Value!.Id, 1, new RemoveImportCaseItemRequest("کالا از پروندهٔ سامانه حذف شد"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.Success, result.Outcome);
        Assert.Empty(result.Value!.Items);
        var removal = Assert.Single(result.Value.ItemHistory.Where(entry => entry.Kind == "Removed"));
        Assert.Equal(1, removal.LineNumber);
        Assert.Equal("PRD-1", removal.PreviousProduct!.Code);
        Assert.Null(removal.NewProduct);
        Assert.Equal("کالا از پروندهٔ سامانه حذف شد", removal.Reason);
    }

    [Fact]
    public async Task Mutation_WhenAnotherWriterChangedTheRowFirstAnswersConcurrencyConflict()
    {
        products.Seed("PRD-1");
        var created = await service.CreateAsync(Context, Create(productIds: [products.IdOf("PRD-1")]), CancellationToken.None);
        store.NextSaveOutcome = ImportCaseSaveOutcome.ConcurrencyConflict;
        products.Seed("PRD-2");

        var result = await service.AddItemAsync(
            Context, created.Value!.Id, new AddImportCaseItemRequest(products.IdOf("PRD-2"), "دلیل"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.ConcurrencyConflict, result.Outcome);
    }

    [Fact]
    public async Task EveryMutationIsBoundToTheResolvedPair()
    {
        products.Seed("PRD-1");
        var created = await service.CreateAsync(Context, Create(productIds: [products.IdOf("PRD-1")]), CancellationToken.None);
        var other = new TradeCompanyAccessContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        var add = await service.AddItemAsync(
            other, created.Value!.Id, new AddImportCaseItemRequest(products.IdOf("PRD-1"), "دلیل"), CancellationToken.None);
        var replace = await service.ReplaceItemAsync(
            other, created.Value.Id, 1, new ReplaceImportCaseItemRequest(products.IdOf("PRD-1"), "دلیل"), CancellationToken.None);
        var remove = await service.RemoveItemAsync(other, created.Value.Id, 1, new RemoveImportCaseItemRequest("دلیل"), CancellationToken.None);

        Assert.Equal(ImportCaseOutcome.NotFound, add.Outcome);
        Assert.Equal(ImportCaseOutcome.NotFound, replace.Outcome);
        Assert.Equal(ImportCaseOutcome.NotFound, remove.Outcome);
        Assert.Empty(store.Saved);
    }

    // ---- fakes ----

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    private sealed class StaticTradeEntitlement(bool enabled) : ITradeModuleEntitlement
    {
        public Task<bool> IsEnabledForCompanyAsync(Guid tenantId, CancellationToken cancellationToken = default) =>
            Task.FromResult(enabled);
    }

    private sealed class FakeProfileStore(
        bool NoProfile = false,
        int ProfileVersion = 1,
        int MaxItemsPerCase = 2) : ITradeBusinessProfileStore
    {
        public Task<TradeBusinessProfileSnapshot?> FindActiveAsync(Guid tenantId, Guid companyId, CancellationToken cancellationToken)
        {
            if (NoProfile || tenantId == Guid.Empty || companyId == Guid.Empty)
            {
                return Task.FromResult<TradeBusinessProfileSnapshot?>(null);
            }

            TradeBusinessProfile.TryCreate(
                tenantId, companyId, ProfileVersion, MaxItemsPerCase,
                maxItemsPerProforma: 5, maxCurrentProformasPerCase: 1, allowProformaSellerChange: false,
                maxCurrentOrderRegistrationsPerCase: 1, out var profile, out _);
            CompanyIncotermPolicy.TryCreate(["EXW", "FOB"], out var policy, out _);
            return Task.FromResult<TradeBusinessProfileSnapshot?>(
                new TradeBusinessProfileSnapshot(profile!, policy!, UserId, Now));
        }

        public Task<TradeBusinessProfileSnapshot?> FindVersionAsync(
            Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken) =>
            Task.FromResult<TradeBusinessProfileSnapshot?>(null);

        public Task<IReadOnlyList<TradeBusinessProfileVersionSummary>> ListVersionsAsync(
            Guid tenantId, Guid companyId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TradeBusinessProfileVersionSummary>>([]);

        public Task<bool> VersionExistsAsync(Guid tenantId, Guid companyId, int profileVersion, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<TradeBusinessProfileSaveOutcome> AddAsync(
            TradeBusinessProfile profile, CompanyIncotermPolicy allowedIncoterms, Guid createdByUserId, DateTime createdAtUtc, CancellationToken cancellationToken) =>
            Task.FromResult(TradeBusinessProfileSaveOutcome.Saved);
    }

    private sealed class FakeProductStore : IProductStore
    {
        private readonly Dictionary<string, Product> rows = [];

        /// <summary>Ownership pairs the service requested, in order.</summary>
        public List<(Guid TenantId, Guid CompanyId)> Lookups { get; } = [];

        public Guid Seed(string code) => SeedUnder(Context.TenantId, Context.CompanyId, code);

        /// <summary>Seeds a product under an explicit owner.</summary>
        public Guid SeedUnder(Guid tenantId, Guid companyId, string code)
        {
            var product = new Product(tenantId, companyId, code, $"کالای {code}", UserId, Now, hsCode: "1001.19", baseUnitCode: "KGM");
            rows[code] = product;
            return product.Id;
        }

        public Guid IdOf(string code) => rows[code].Id;

        public Task<Product?> FindAsync(Guid tenantId, Guid companyId, Guid productId, CancellationToken cancellationToken)
        {
            Lookups.Add((tenantId, companyId));
            return Task.FromResult(rows.Values.FirstOrDefault(product => product.Id == productId && product.TenantId == tenantId && product.CompanyId == companyId));
        }

        public Task<ProductPage> ListAsync(Guid tenantId, Guid companyId, ProductListFilter filter, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The import case service never lists products.");

        public Task<Product?> FindForUpdateAsync(Guid tenantId, Guid companyId, Guid productId, CancellationToken cancellationToken) =>
            throw new NotSupportedException("The import case service never updates products.");

        public Task<bool> ActiveCodeExistsAsync(Guid tenantId, Guid companyId, string code, Guid? excludingProductId, CancellationToken cancellationToken) =>
            Task.FromResult(false);

        public Task<ProductSaveOutcome> AddAsync(Product product, CancellationToken cancellationToken) =>
            Task.FromResult(ProductSaveOutcome.Saved);

        public Task<ProductSaveOutcome> SaveChangesAsync(Product product, byte[] originalRowVersion, CancellationToken cancellationToken) =>
            Task.FromResult(ProductSaveOutcome.Saved);
    }

    private sealed class FakeImportCaseStore : IImportCaseStore
    {
        public List<(Guid TenantId, Guid CompanyId)> Queries { get; } = [];
        public List<ImportCase> Added { get; } = [];
        public List<(Guid TenantId, Guid CompanyId, Guid ActorUserId, DateTime OccurredAtUtc, byte[] OriginalRowVersion)> Saved { get; } = [];
        public ImportCaseListFilter? LastListFilter { get; private set; }
        public ImportCaseSaveOutcome NextAddOutcome { get; set; } = ImportCaseSaveOutcome.Saved;
        public ImportCaseSaveOutcome NextSaveOutcome { get; set; } = ImportCaseSaveOutcome.Saved;

        private readonly Dictionary<Guid, ImportCase> rows = [];
        private static readonly byte[] RowVersion = [1, 2, 3];

        public Task<ImportCasePage> ListAsync(Guid tenantId, Guid companyId, ImportCaseListFilter filter, CancellationToken cancellationToken)
        {
            Queries.Add((tenantId, companyId));
            LastListFilter = filter;
            IReadOnlyList<ImportCaseSummary> items = rows.Values
                .Where(importCase => importCase.TenantId == tenantId && importCase.CompanyId == companyId)
                .Select(importCase => new ImportCaseSummary(
                    importCase.Id, importCase.CaseNumber.Display, importCase.ProfileVersion, importCase.MaxItemsPerCase,
                    importCase.CreatedByUserId, importCase.CreatedAtUtc, importCase.ReplacesImportCaseId,
                    importCase.ItemsLockedByOrderRegistrationId, importCase.Items.Count))
                .ToList();
            return Task.FromResult(new ImportCasePage(items, items.Count));
        }

        public Task<ImportCase?> FindAsync(Guid tenantId, Guid companyId, Guid importCaseId, CancellationToken cancellationToken)
        {
            Queries.Add((tenantId, companyId));
            return Task.FromResult(rows.TryGetValue(importCaseId, out var importCase) &&
                importCase.TenantId == tenantId && importCase.CompanyId == companyId
                    ? importCase
                    : null);
        }

        public async Task<ImportCaseUpdateState?> FindForUpdateAsync(Guid tenantId, Guid companyId, Guid importCaseId, CancellationToken cancellationToken)
        {
            var importCase = await FindAsync(tenantId, companyId, importCaseId, cancellationToken);
            return importCase is null ? null : new ImportCaseUpdateState(importCase, RowVersion);
        }

        public Task<bool> CaseNumberExistsAsync(Guid tenantId, Guid companyId, string normalizedCaseNumber, Guid? excludingImportCaseId, CancellationToken cancellationToken) =>
            Task.FromResult(rows.Values.Any(importCase =>
                importCase.TenantId == tenantId &&
                importCase.CompanyId == companyId &&
                importCase.CaseNumber.Normalized == normalizedCaseNumber &&
                (excludingImportCaseId is null || importCase.Id != excludingImportCaseId)));

        public Task<ImportCaseSaveOutcome> AddAsync(ImportCase importCase, CancellationToken cancellationToken)
        {
            if (NextAddOutcome == ImportCaseSaveOutcome.DuplicateCaseNumber)
            {
                return Task.FromResult(ImportCaseSaveOutcome.DuplicateCaseNumber);
            }

            rows[importCase.Id] = importCase;
            Added.Add(importCase);
            return Task.FromResult(ImportCaseSaveOutcome.Saved);
        }

        public Task<ImportCaseSaveOutcome> SaveChangesAsync(
            Guid tenantId, Guid companyId, ImportCase importCase, Guid actorUserId, DateTime occurredAtUtc, byte[] originalRowVersion, CancellationToken cancellationToken)
        {
            Saved.Add((tenantId, companyId, actorUserId, occurredAtUtc, originalRowVersion));
            if (NextSaveOutcome == ImportCaseSaveOutcome.ConcurrencyConflict)
            {
                return Task.FromResult(ImportCaseSaveOutcome.ConcurrencyConflict);
            }

            rows[importCase.Id] = importCase;
            return Task.FromResult(ImportCaseSaveOutcome.Saved);
        }

        public ImportCase AggregateOf(Guid importCaseId) => rows[importCaseId];
    }
}
