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
