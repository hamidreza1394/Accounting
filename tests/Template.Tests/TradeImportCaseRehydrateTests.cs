using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Persistence-support tests of <see cref="ImportCase.TryRehydrate" /> (S3-2): the store rebuilds a case
/// from its rows without losing removed line numbers, the append-only history, the order-registration
/// lock or the replacement fields, and it fails closed on structurally impossible stored data.
/// </summary>
public sealed class TradeImportCaseRehydrateTests
{
    private static ImportCaseProduct Product(Guid? productId = null, string code = "P-102") =>
        ImportCaseProduct.TryCreate(productId ?? Guid.NewGuid(), TradeDomainTestData.Company, code, "ذرت دامی", "10059010", out var product, out _) ? product! : throw new InvalidOperationException();

    private static (bool Ok, ImportCase? Case, ImportCaseIssue Issue) Rehydrate(
        IEnumerable<(int LineNumber, ImportCaseProduct Product)>? items,
        IEnumerable<ImportCaseItemChangeSeed>? history,
        Guid? lockId = null,
        DateTime? lockedAt = null,
        Guid? replaces = null,
        string? replacementReason = null,
        string? evidence = null)
    {
        var ok = ImportCase.TryRehydrate(
            TradeDomainTestData.NextId(7), TradeDomainTestData.Tenant, TradeDomainTestData.Company, "1405-021",
            3, 5, replaces, replacementReason, evidence, lockId, lockedAt, items, history,
            TradeDomainTestData.Actor, TradeDomainTestData.Now.AddDays(-5),
            out var importCase, out var issue);
        return (ok, importCase, issue);
    }

    [Fact]
    public void Rehydrate_RestoresItemsHistoryLockAndReplacement_AndNeverReusesARemovedLineNumber()
    {
        var first = Product(code: "P-102");
        var second = Product(code: "P-103");
        var removed = Product(code: "P-104");
        var replacement = Product(code: "P-105");
        var user = TradeDomainTestData.Actor;

        var (ok, importCase, issue) = Rehydrate(
            items: [(1, replacement), (2, second)],
            history:
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, first, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Added, 2, null, second, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(3, ImportCaseItemChangeKind.Added, 3, null, removed, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(4, ImportCaseItemChangeKind.Removed, 3, removed, null, "کالای اشتباه در پرونده ثبت شد", user, TradeDomainTestData.Now.AddDays(-4)),
                new(5, ImportCaseItemChangeKind.Replaced, 1, first, replacement, "جایگزینی کالا", user, TradeDomainTestData.Now.AddDays(-4)),
            ],
            lockId: null,
            lockedAt: null,
            replaces: TradeDomainTestData.NextId(8),
            replacementReason: "پروندهٔ قبلی ابطال شد",
            evidence: "DOC-2026-12-01");

        Assert.True(ok, $"issue: {issue}");
        Assert.NotNull(importCase);
        Assert.Equal([1, 2], importCase!.Items.Select(item => item.LineNumber).ToArray());
        Assert.Equal("P-105", importCase.Items.Single(item => item.LineNumber == 1).Product.Code);
        Assert.Equal(5, importCase.ItemHistory.Count);
        Assert.Equal("پروندهٔ قبلی ابطال شد", importCase.ReplacementReason);

        // Line number 3 was removed and stays removed: a new line continues above the highest ever used.
        Assert.Equal(ImportCaseIssue.None, importCase.AddItem(Product(code: "P-106"), "افزودن کالای تازه", user, TradeDomainTestData.Now.AddMinutes(1)));
        Assert.Equal([1, 2, 4], importCase.Items.Select(item => item.LineNumber).ToArray());

        // The same case with its order-registration lock restored reads back frozen.
        var (lockedOk, locked, _) = Rehydrate(
            items: [(1, replacement), (2, second)],
            history: null,
            lockId: Guid.NewGuid(),
            lockedAt: TradeDomainTestData.Now);
        Assert.True(lockedOk);
        Assert.True(locked!.AreItemsLocked);
        Assert.Equal(ImportCaseIssue.ItemsLocked, locked.AddItem(Product(code: "P-107"), "پس از قفل", user, TradeDomainTestData.Now.AddMinutes(1)));
    }

    [Fact]
    public void Rehydrate_FailsClosed_OnIncoherentHistoryOrForeignProductOrBadLock()
    {
        var product = Product();
        var user = TradeDomainTestData.Actor;
        var validItems = new[] { (1, product) };

        // A history that does not start at 1.
        Assert.Equal(ImportCaseIssue.TimeNotUtc, Rehydrate(validItems,
            [new(2, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now)]).Issue);

        // A replaced entry without its previous product.
        Assert.Equal(ImportCaseIssue.HistoryIncoherent, Rehydrate(validItems,
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Replaced, 1, null, Product(code: "P-200"), "جایگزینی", user, TradeDomainTestData.Now),
            ]).Issue);

        // A post-creation change without a reason.
        Assert.Equal(ImportCaseIssue.HistoryIncoherent, Rehydrate(validItems,
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Removed, 1, product, null, null, user, TradeDomainTestData.Now),
            ]).Issue);

        // An unknown change kind.
        Assert.Equal(ImportCaseIssue.TimeNotUtc, Rehydrate(validItems,
            [new(1, (ImportCaseItemChangeKind)99, 1, null, product, null, user, TradeDomainTestData.Now)]).Issue);

        // A current line of another company.
        var foreign = ImportCaseProduct.TryCreate(
            Guid.NewGuid(), TradeDomainTestData.OtherCompany, "P-300", "دیگر", null, out var foreignProduct, out _) ? foreignProduct : null;
        Assert.Equal(ImportCaseIssue.ProductFromAnotherCompany, Rehydrate([(1, foreignProduct!)], null).Issue);

        // A lock without its time.
        Assert.Equal(ImportCaseIssue.TimeNotUtc, Rehydrate(validItems, null, lockId: Guid.NewGuid(), lockedAt: null).Issue);

        // An unknown kind carries the time failure path before the coherence check; a duplicated line fails fast.
        Assert.Equal(ImportCaseIssue.LineNotFound, Rehydrate([(1, product), (1, Product(code: "P-301"))], null).Issue);
    }

    [Fact]
    public void Rehydrate_RequiresReasonsForLaterAdditions_AndRefusesDuplicateProductsOrCapOverflow()
    {
        var product = Product();
        var second = Product(code: "P-201");
        var other = Product(code: "P-202");
        var user = TradeDomainTestData.Actor;

        // The lines added at creation stay valid without a reason.
        var (initialOk, _, initialIssue) = Rehydrate([(1, product)], null);
        Assert.True(initialOk, $"issue: {initialIssue}");

        // A later addition (after a reasoned change) must still carry its reason: a cleared reason
        // on a post-creation entry is corrupt data, not a creation addition.
        Assert.Equal(ImportCaseIssue.HistoryIncoherent, Rehydrate([(2, second)],
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Removed, 1, product, null, "حذف", user, TradeDomainTestData.Now.AddDays(-4)),
                new(3, ImportCaseItemChangeKind.Added, 3, null, second, null, user, TradeDomainTestData.Now),
            ]).Issue);

        // The same later addition with its reason round-trips.
        var (laterOk, laterCase, laterIssue) = Rehydrate([(2, second), (3, other)],
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Added, 2, null, second, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(3, ImportCaseItemChangeKind.Removed, 1, product, null, "حذف", user, TradeDomainTestData.Now.AddDays(-4)),
                new(4, ImportCaseItemChangeKind.Added, 3, null, other, "افزودن مجدد", user, TradeDomainTestData.Now),
            ]);
        Assert.True(laterOk, $"issue: {laterIssue}");
        Assert.NotNull(laterCase);

        // The same product on two active lines is unreachable through the domain (TryCreate and
        // AddItem both refuse it), so the stored state fails closed.
        Assert.Equal(ImportCaseIssue.ProductAlreadyOnCase, Rehydrate(
            [(1, product), (2, Product(productId: product.ProductId, code: "P-203"))], null).Issue);

        // An active count above the recorded cap (5 in this fixture) is unreachable through the
        // domain and behind it.
        Assert.Equal(ImportCaseIssue.TooManyItems, Rehydrate(
            [
                (1, product), (2, second), (3, other),
                (4, Product(code: "P-204")), (5, Product(code: "P-205")), (6, Product(code: "P-206")),
            ],
            null).Issue);
    }

    [Fact]
    public void Rehydrate_FailsClosed_OnForeignHistoryProducts_BlankReplacementFields_AndHistoryActiveDisagreement()
    {
        var product = Product();
        var foreign = ImportCaseProduct.TryCreate(
            Guid.NewGuid(), TradeDomainTestData.OtherCompany, "P-300", "دیگر", null, out var foreignProduct, out _) ? foreignProduct : null;
        var user = TradeDomainTestData.Actor;

        // A history change naming a product of another company is not reproducible data (D-119).
        Assert.Equal(ImportCaseIssue.ProductFromAnotherCompany, Rehydrate([(1, product)],
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Replaced, 1, product, foreignProduct!, "جایگزینی", user, TradeDomainTestData.Now),
            ]).Issue);

        // A replacement carries its reason and its evidence (D-123 item 10): blank content is not
        // content, even though the SQL CHECK only demands non-null.
        Assert.Equal(ImportCaseIssue.ReasonMissing, Rehydrate([(1, product)], null,
            replaces: TradeDomainTestData.NextId(8), replacementReason: "   ", evidence: "DOC-1").Issue);
        Assert.Equal(ImportCaseIssue.EvidenceMissing, Rehydrate([(1, product)], null,
            replaces: TradeDomainTestData.NextId(8), replacementReason: "دلیل", evidence: " ").Issue);
        var (replacementOk, _, replacementIssue) = Rehydrate([(1, product)], null,
            replaces: TradeDomainTestData.NextId(8), replacementReason: "دلیل معتبر", evidence: "DOC-2");
        Assert.True(replacementOk, $"issue: {replacementIssue}");

        // An active line whose final change is Removed is structurally impossible.
        Assert.Equal(ImportCaseIssue.HistoryIncoherent, Rehydrate([(1, product)],
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Removed, 1, product, null, "حذف", user, TradeDomainTestData.Now),
            ]).Issue);

        // A line whose final change is not Removed must be active.
        Assert.Equal(ImportCaseIssue.HistoryIncoherent, Rehydrate([(1, product)],
            [
                new(1, ImportCaseItemChangeKind.Added, 1, null, product, null, user, TradeDomainTestData.Now.AddDays(-5)),
                new(2, ImportCaseItemChangeKind.Added, 2, null, Product(code: "P-301"), null, user, TradeDomainTestData.Now.AddDays(-5)),
            ]).Issue);
    }

    [Fact]
    public void Rehydrate_RejectsNonUtcCreatedAndLockTimes_AndEmptyIdentifiers()
    {
        var product = Product();
        var items = new[] { (1, product) };

        Assert.Equal(ImportCaseIssue.TimeNotUtc, Rehydrate(items, null, lockId: Guid.NewGuid(), lockedAt: DateTime.Now).Issue);

        var emptyTenantOk = ImportCase.TryRehydrate(
            Guid.NewGuid(), Guid.Empty, TradeDomainTestData.Company, "1405-021", 1, 5, null, null, null,
            null, null, items, null, TradeDomainTestData.Actor, TradeDomainTestData.Now,
            out _, out var issue);
        Assert.False(emptyTenantOk);
        Assert.Equal(ImportCaseIssue.TenantMissing, issue);
    }
}
