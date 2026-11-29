using Faranou.Modules.Trade.Domain.ImportCases;
using Xunit;

namespace Template.Tests;

/// <summary>
/// The ImportCase aggregate and the change cycle of its goods (S3-2; D-086 items 1 and 4, D-080 P-1, D-123 items 10
/// and 11). Pure and schema-free (N-4 option 1).
/// </summary>
public sealed class TradeImportCaseTests
{
    private static readonly Guid Tenant = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Company = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid OtherCompany = new("33333333-3333-4333-8333-333333333333");
    private static readonly Guid Actor = new("44444444-4444-4444-8444-444444444444");
    private static readonly Guid Editor = new("55555555-5555-4555-8555-555555555555");
    private static readonly DateTime Created = new(2026, 11, 20, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 11, 22, 9, 30, 0, DateTimeKind.Utc);

    private static ImportCaseProduct Product(string code, Guid? company = null, string? hs = "10059010")
    {
        Assert.True(ImportCaseProduct.TryCreate(Guid.NewGuid(), company ?? Company, code, $"کالا {code}", hs, out var product, out _));
        return product!;
    }

    private static ImportCase NewCase(int maxItems = 3, params ImportCaseProduct[] products)
    {
        Assert.True(ImportCase.TryCreate(
            Guid.NewGuid(), Tenant, Company, "1405-021", profileVersion: 2, maxItems, products, Actor, Created, out var importCase, out var issue));
        Assert.Equal(ImportCaseIssue.None, issue);
        return importCase!;
    }

    // ---- creation ----

    [Fact]
    public void ACaseKeepsIndependentTenantAndCompanyTheProfileVersionAndItsItemCap()
    {
        var corn = Product("P-1");

        var importCase = NewCase(maxItems: 2, corn);

        Assert.Equal(Tenant, importCase.TenantId);
        Assert.Equal(Company, importCase.CompanyId);
        Assert.NotEqual(importCase.TenantId, importCase.CompanyId);
        Assert.Equal("1405-021", importCase.CaseNumber.Display);
        Assert.Equal(2, importCase.ProfileVersion);
        Assert.Equal(2, importCase.MaxItemsPerCase);
        Assert.False(importCase.AreItemsLocked);
        Assert.Null(importCase.ReplacesImportCaseId);
        var item = Assert.Single(importCase.Items);
        Assert.Equal(1, item.LineNumber);
        Assert.Same(corn, item.Product);
    }

    [Fact]
    public void InitialLinesAreRecordedAsAddedWithoutAReason()
    {
        var importCase = NewCase(3, Product("P-1"), Product("P-2"));

        Assert.Collection(
            importCase.ItemHistory,
            first =>
            {
                Assert.Equal(1, first.Sequence);
                Assert.Equal(ImportCaseItemChangeKind.Added, first.Kind);
                Assert.Equal(1, first.LineNumber);
                Assert.Null(first.PreviousProduct);
                Assert.Equal("P-1", first.NewProduct!.Code);
                Assert.Null(first.Reason);
                Assert.Equal(Actor, first.ActorUserId);
                Assert.Equal(Created, first.OccurredAtUtc);
            },
            second => Assert.Equal((2, 2), (second.Sequence, second.LineNumber)));
    }

    [Fact]
    public void ACaseWithoutGoodsCanBeCreated()
    {
        var importCase = NewCase(3);

        Assert.Empty(importCase.Items);
        Assert.Empty(importCase.ItemHistory);
    }

    [Theory]
    [InlineData("", ImportCaseIssue.CaseNumberMissing)]
    [InlineData("   ", ImportCaseIssue.CaseNumberMissing)]
    [InlineData(null, ImportCaseIssue.CaseNumberMissing)]
    public void AMissingCaseNumberIsRefused(string? number, ImportCaseIssue expected)
    {
        Assert.False(ImportCase.TryCreate(Guid.NewGuid(), Tenant, Company, number, 1, 1, null, Actor, Created, out var importCase, out var issue));
        Assert.Null(importCase);
        Assert.Equal(expected, issue);
    }

    [Fact]
    public void ATooLongCaseNumberIsRefused()
    {
        Assert.False(ImportCase.TryCreate(Guid.NewGuid(), Tenant, Company, new string('9', 65), 1, 1, null, Actor, Created, out _, out var issue));
        Assert.Equal(ImportCaseIssue.CaseNumberTooLong, issue);
    }

    [Fact]
    public void PersianDigitsInTheCaseNumberAreNormalizedForUniquenessButShownAsEntered()
    {
        Assert.True(ImportCase.TryCreate(Guid.NewGuid(), Tenant, Company, "۱۴۰۵-۰۲۱", 1, 1, null, Actor, Created, out var importCase, out _));
        Assert.Equal("1405-021", importCase!.CaseNumber.Normalized);
        Assert.Equal("۱۴۰۵-۰۲۱", importCase.CaseNumber.Display);
    }

    public static TheoryData<Guid, Guid, Guid, int, int, Guid, DateTime, ImportCaseIssue> InvalidHeaders => new()
    {
        { Guid.Empty, Tenant, Company, 1, 1, Actor, Created, ImportCaseIssue.IdMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Guid.Empty, Company, 1, 1, Actor, Created, ImportCaseIssue.TenantMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Guid.Empty, 1, 1, Actor, Created, ImportCaseIssue.CompanyMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, 0, 1, Actor, Created, ImportCaseIssue.ProfileVersionInvalid },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, 1, 0, Actor, Created, ImportCaseIssue.ItemCapInvalid },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, 1, -1, Actor, Created, ImportCaseIssue.ItemCapInvalid },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, 1, 1, Guid.Empty, Created, ImportCaseIssue.ActorMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, 1, 1, Actor, new DateTime(2026, 11, 20, 6, 0, 0, DateTimeKind.Local), ImportCaseIssue.TimeNotUtc },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, 1, 1, Actor, new DateTime(2026, 11, 20, 6, 0, 0, DateTimeKind.Unspecified), ImportCaseIssue.TimeNotUtc },
    };

    [Theory]
    [MemberData(nameof(InvalidHeaders))]
    public void InvalidHeadersAreRefused(Guid id, Guid tenant, Guid company, int version, int cap, Guid actor, DateTime at, ImportCaseIssue expected)
    {
        Assert.False(ImportCase.TryCreate(id, tenant, company, "C-1", version, cap, null, actor, at, out var importCase, out var issue));
        Assert.Null(importCase);
        Assert.Equal(expected, issue);
    }

    [Fact]
    public void InitialGoodsAboveTheCapAreRefused()
    {
        Assert.False(ImportCase.TryCreate(
            Guid.NewGuid(), Tenant, Company, "C-1", 1, 1, [Product("P-1"), Product("P-2")], Actor, Created, out var importCase, out var issue));
        Assert.Null(importCase);
        Assert.Equal(ImportCaseIssue.TooManyItems, issue);
    }

    [Fact]
    public void InitialGoodsOfAnotherCompanyAreRefused()
    {
        Assert.False(ImportCase.TryCreate(
            Guid.NewGuid(), Tenant, Company, "C-1", 1, 3, [Product("P-1", OtherCompany)], Actor, Created, out _, out var issue));
        Assert.Equal(ImportCaseIssue.ProductFromAnotherCompany, issue);
    }

    [Fact]
    public void TheSameProductTwiceInTheInitialGoodsIsRefused()
    {
        var corn = Product("P-1");
        Assert.False(ImportCase.TryCreate(Guid.NewGuid(), Tenant, Company, "C-1", 1, 3, [corn, corn], Actor, Created, out _, out var issue));
        Assert.Equal(ImportCaseIssue.ProductAlreadyOnCase, issue);
    }

    // ---- change cycle ----

    [Fact]
    public void AddingAProductAppendsANewLineAndAHistoryEntryWithReasonActorAndTime()
    {
        var importCase = NewCase(3, Product("P-1"));
        var soy = Product("P-2");

        Assert.Equal(ImportCaseIssue.None, importCase.AddItem(soy, "  seller added soybean meal  ", Editor, Later));

        Assert.Equal([1, 2], importCase.Items.Select(item => item.LineNumber));
        var change = importCase.ItemHistory[^1];
        Assert.Equal(ImportCaseItemChangeKind.Added, change.Kind);
        Assert.Equal(2, change.LineNumber);
        Assert.Same(soy, change.NewProduct);
        Assert.Equal("seller added soybean meal", change.Reason);
        Assert.Equal(Editor, change.ActorUserId);
        Assert.Equal(Later, change.OccurredAtUtc);
    }

    [Fact]
    public void ReplacingAProductKeepsTheLineNumberAndRecordsBothProducts()
    {
        var corn = Product("P-1");
        var feedCorn = Product("P-1F");
        var importCase = NewCase(3, corn);

        Assert.Equal(ImportCaseIssue.None, importCase.ReplaceItem(1, feedCorn, "wrong grade on the case", Editor, Later));

        var line = Assert.Single(importCase.Items);
        Assert.Equal(1, line.LineNumber);
        Assert.Same(feedCorn, line.Product);
        var change = importCase.ItemHistory[^1];
        Assert.Equal(ImportCaseItemChangeKind.Replaced, change.Kind);
        Assert.Same(corn, change.PreviousProduct);
        Assert.Same(feedCorn, change.NewProduct);
    }

    [Fact]
    public void RemovingALineRecordsThePreviousProductAndItsNumberIsNeverReused()
    {
        var importCase = NewCase(3, Product("P-1"), Product("P-2"));

        Assert.Equal(ImportCaseIssue.None, importCase.RemoveItem(2, "dropped by seller", Editor, Later));
        Assert.Equal(ImportCaseIssue.None, importCase.AddItem(Product("P-3"), "replacement item", Editor, Later));

        Assert.Equal([1, 3], importCase.Items.Select(item => item.LineNumber));
        var removal = importCase.ItemHistory[2];
        Assert.Equal(ImportCaseItemChangeKind.Removed, removal.Kind);
        Assert.Equal("P-2", removal.PreviousProduct!.Code);
        Assert.Null(removal.NewProduct);
    }

    [Fact]
    public void HistoryIsAppendOnlyAndNumberedInOrder()
    {
        var importCase = NewCase(3, Product("P-1"));
        importCase.AddItem(Product("P-2"), "r1", Editor, Later);
        importCase.ReplaceItem(1, Product("P-3"), "r2", Editor, Later);
        importCase.RemoveItem(2, "r3", Editor, Later);

        Assert.Equal([1, 2, 3, 4], importCase.ItemHistory.Select(change => change.Sequence));
        Assert.Equal(
            [ImportCaseItemChangeKind.Added, ImportCaseItemChangeKind.Added, ImportCaseItemChangeKind.Replaced, ImportCaseItemChangeKind.Removed],
            importCase.ItemHistory.Select(change => change.Kind));
        Assert.False(importCase.ItemHistory is List<ImportCaseItemChange>);
    }

    [Fact]
    public void ALaterEditOfTheProductMasterDoesNotChangeTheCaseOrItsHistory()
    {
        var productId = Guid.NewGuid();
        Assert.True(ImportCaseProduct.TryCreate(productId, Company, "P-1", "ذرت", "10059010", out var asAgreed, out _));
        var importCase = NewCase(3, asAgreed!);

        // The product master is renamed later; a new snapshot of the same product is a different value.
        Assert.True(ImportCaseProduct.TryCreate(productId, Company, "P-1", "ذرت دامی", "10059090", out var renamed, out _));

        Assert.Equal("ذرت", importCase.Items[0].Product.Name);
        Assert.Equal("10059010", importCase.ItemHistory[0].NewProduct!.HsCode);
        Assert.NotEqual(asAgreed, renamed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void EveryChangeAfterCreationNeedsAReason(string? reason)
    {
        var importCase = NewCase(3, Product("P-1"));

        Assert.Equal(ImportCaseIssue.ReasonMissing, importCase.AddItem(Product("P-2"), reason, Editor, Later));
        Assert.Equal(ImportCaseIssue.ReasonMissing, importCase.ReplaceItem(1, Product("P-3"), reason, Editor, Later));
        Assert.Equal(ImportCaseIssue.ReasonMissing, importCase.RemoveItem(1, reason, Editor, Later));
        Assert.Single(importCase.ItemHistory);
    }

    [Fact]
    public void AReasonAtTheLengthLimitIsAcceptedAndOneLongerIsRefused()
    {
        var importCase = NewCase(3, Product("P-1"));

        Assert.Equal(ImportCaseIssue.ReasonTooLong, importCase.AddItem(Product("P-2"), new string('x', ImportCase.MaxReasonLength + 1), Editor, Later));
        Assert.Equal(ImportCaseIssue.None, importCase.AddItem(Product("P-3"), new string('x', ImportCase.MaxReasonLength), Editor, Later));
    }

    [Fact]
    public void TheItemCapComesFromTheRecordedProfileVersionAndIsEnforcedOnAdd()
    {
        var importCase = NewCase(2, Product("P-1"));

        Assert.Equal(ImportCaseIssue.None, importCase.AddItem(Product("P-2"), "second", Editor, Later));
        Assert.Equal(ImportCaseIssue.TooManyItems, importCase.AddItem(Product("P-3"), "third", Editor, Later));
        Assert.Equal(2, importCase.Items.Count);
    }

    [Fact]
    public void ReplacingAtTheCapIsAllowedBecauseTheCountDoesNotGrow()
    {
        var importCase = NewCase(1, Product("P-1"));

        Assert.Equal(ImportCaseIssue.None, importCase.ReplaceItem(1, Product("P-2"), "exchange", Editor, Later));
    }

    [Fact]
    public void ARemovedLineFreesAPlaceUnderTheCap()
    {
        var importCase = NewCase(1, Product("P-1"));

        Assert.Equal(ImportCaseIssue.None, importCase.RemoveItem(1, "off", Editor, Later));
        Assert.Equal(ImportCaseIssue.None, importCase.AddItem(Product("P-2"), "on", Editor, Later));
    }

    [Fact]
    public void AProductOfAnotherCompanyIsRefusedOnAddAndReplace()
    {
        var importCase = NewCase(3, Product("P-1"));
        var foreign = Product("X-1", OtherCompany);

        Assert.Equal(ImportCaseIssue.ProductFromAnotherCompany, importCase.AddItem(foreign, "r", Editor, Later));
        Assert.Equal(ImportCaseIssue.ProductFromAnotherCompany, importCase.ReplaceItem(1, foreign, "r", Editor, Later));
        Assert.Single(importCase.ItemHistory);
    }

    [Fact]
    public void AProductAlreadyOnTheCaseIsRefusedOnAddAndOnReplaceOfAnotherLine()
    {
        var corn = Product("P-1");
        var soy = Product("P-2");
        var importCase = NewCase(3, corn, soy);

        Assert.Equal(ImportCaseIssue.ProductAlreadyOnCase, importCase.AddItem(corn, "r", Editor, Later));
        Assert.Equal(ImportCaseIssue.ProductAlreadyOnCase, importCase.ReplaceItem(2, corn, "r", Editor, Later));
    }

    [Fact]
    public void ReplacingALineWithItsOwnProductIsRefused()
    {
        var corn = Product("P-1");
        var importCase = NewCase(3, corn);

        Assert.Equal(ImportCaseIssue.SameProduct, importCase.ReplaceItem(1, corn, "r", Editor, Later));
    }

    [Fact]
    public void UnknownLinesAreRefused()
    {
        var importCase = NewCase(3, Product("P-1"));

        Assert.Equal(ImportCaseIssue.LineNotFound, importCase.ReplaceItem(7, Product("P-2"), "r", Editor, Later));
        Assert.Equal(ImportCaseIssue.LineNotFound, importCase.RemoveItem(7, "r", Editor, Later));
        Assert.Equal(ImportCaseIssue.LineNotFound, importCase.RemoveItem(0, "r", Editor, Later));
    }

    [Fact]
    public void ARemovedLineCannotBeRemovedOrReplacedAgain()
    {
        var importCase = NewCase(3, Product("P-1"), Product("P-2"));
        importCase.RemoveItem(1, "off", Editor, Later);

        Assert.Equal(ImportCaseIssue.LineNotFound, importCase.RemoveItem(1, "again", Editor, Later));
        Assert.Equal(ImportCaseIssue.LineNotFound, importCase.ReplaceItem(1, Product("P-3"), "again", Editor, Later));
    }

    [Fact]
    public void ChangesNeedAnActorAndUtcTimeAndMissingProductsAreRefused()
    {
        var importCase = NewCase(3, Product("P-1"));

        Assert.Equal(ImportCaseIssue.ActorMissing, importCase.AddItem(Product("P-2"), "r", Guid.Empty, Later));
        Assert.Equal(ImportCaseIssue.TimeNotUtc, importCase.AddItem(Product("P-2"), "r", Editor, DateTime.SpecifyKind(Later, DateTimeKind.Local)));
        Assert.Equal(ImportCaseIssue.ProductMissing, importCase.AddItem(null, "r", Editor, Later));
        Assert.Equal(ImportCaseIssue.ProductMissing, importCase.ReplaceItem(1, null, "r", Editor, Later));
        Assert.Single(importCase.ItemHistory);
    }

    // ---- lock after order registration ----

    [Fact]
    public void AfterTheOrderRegistrationNumberEveryChangeOfTheGoodsIsRefused()
    {
        var importCase = NewCase(3, Product("P-1"), Product("P-2"));
        var orderRegistration = Guid.NewGuid();

        Assert.Equal(ImportCaseIssue.None, importCase.LockItemsForOrderRegistration(orderRegistration, Later));

        Assert.True(importCase.AreItemsLocked);
        Assert.Equal(orderRegistration, importCase.ItemsLockedByOrderRegistrationId);
        Assert.Equal(Later, importCase.ItemsLockedAtUtc);
        Assert.Equal(ImportCaseIssue.ItemsLocked, importCase.AddItem(Product("P-3"), "r", Editor, Later));
        Assert.Equal(ImportCaseIssue.ItemsLocked, importCase.ReplaceItem(1, Product("P-4"), "r", Editor, Later));
        Assert.Equal(ImportCaseIssue.ItemsLocked, importCase.RemoveItem(2, "r", Editor, Later));
        Assert.Equal(2, importCase.Items.Count);
        Assert.Equal(2, importCase.ItemHistory.Count);
    }

    [Fact]
    public void TheLockWinsOverAnyOtherInputProblem()
    {
        var importCase = NewCase(3, Product("P-1"));
        importCase.LockItemsForOrderRegistration(Guid.NewGuid(), Later);

        Assert.Equal(ImportCaseIssue.ItemsLocked, importCase.AddItem(null, null, Guid.Empty, Later));
        Assert.Equal(ImportCaseIssue.ItemsLocked, importCase.RemoveItem(99, null, Editor, Later));
    }

    [Fact]
    public void TheFirstOrderRegistrationKeepsTheLock()
    {
        var importCase = NewCase(3, Product("P-1"));
        var first = Guid.NewGuid();
        importCase.LockItemsForOrderRegistration(first, Later);

        Assert.Equal(ImportCaseIssue.None, importCase.LockItemsForOrderRegistration(Guid.NewGuid(), Later.AddDays(3)));

        Assert.Equal(first, importCase.ItemsLockedByOrderRegistrationId);
        Assert.Equal(Later, importCase.ItemsLockedAtUtc);
    }

    [Fact]
    public void LockingNeedsAnOrderRegistrationAndUtcTime()
    {
        var importCase = NewCase(3, Product("P-1"));

        Assert.Equal(ImportCaseIssue.OrderRegistrationMissing, importCase.LockItemsForOrderRegistration(Guid.Empty, Later));
        Assert.Equal(ImportCaseIssue.TimeNotUtc, importCase.LockItemsForOrderRegistration(Guid.NewGuid(), DateTime.SpecifyKind(Later, DateTimeKind.Unspecified)));
        Assert.False(importCase.AreItemsLocked);
        Assert.Equal(ImportCaseIssue.None, importCase.AddItem(Product("P-2"), "still open", Editor, Later));
    }

    // ---- replacement case ----

    [Fact]
    public void AReplacementCaseRecordsTheOldCaseReasonAndEvidenceAndLeavesTheOldCaseUntouched()
    {
        var old = NewCase(3, Product("P-1"));
        old.LockItemsForOrderRegistration(Guid.NewGuid(), Later);
        var historyBefore = old.ItemHistory.Count;

        Assert.True(ImportCase.TryCreateReplacement(
            old, "  order registration cancelled  ", "  letter 1405/123  ",
            Guid.NewGuid(), Tenant, Company, "1405-022", 3, 2, [Product("P-1")], Actor, Later, out var replacement, out var issue));

        Assert.Equal(ImportCaseIssue.None, issue);
        Assert.Equal(old.Id, replacement!.ReplacesImportCaseId);
        Assert.Equal("order registration cancelled", replacement.ReplacementReason);
        Assert.Equal("letter 1405/123", replacement.ReplacementEvidenceReference);
        Assert.Equal(3, replacement.ProfileVersion);
        Assert.False(replacement.AreItemsLocked);
        Assert.Single(replacement.Items);
        Assert.Equal(historyBefore, old.ItemHistory.Count);
        Assert.True(old.AreItemsLocked);
    }

    [Fact]
    public void AReplacementCaseNeedsTheOldCaseAReasonAndEvidence()
    {
        var old = NewCase(3);

        Assert.False(ImportCase.TryCreateReplacement(null, "r", "e", Guid.NewGuid(), Tenant, Company, "C-2", 1, 1, null, Actor, Later, out _, out var noCase));
        Assert.False(ImportCase.TryCreateReplacement(old, " ", "e", Guid.NewGuid(), Tenant, Company, "C-2", 1, 1, null, Actor, Later, out _, out var noReason));
        Assert.False(ImportCase.TryCreateReplacement(old, "r", null, Guid.NewGuid(), Tenant, Company, "C-2", 1, 1, null, Actor, Later, out _, out var noEvidence));
        Assert.False(ImportCase.TryCreateReplacement(old, "r", new string('e', ImportCase.MaxEvidenceReferenceLength + 1), Guid.NewGuid(), Tenant, Company, "C-2", 1, 1, null, Actor, Later, out _, out var longEvidence));

        Assert.Equal(ImportCaseIssue.ReplacedCaseMissing, noCase);
        Assert.Equal(ImportCaseIssue.ReasonMissing, noReason);
        Assert.Equal(ImportCaseIssue.EvidenceMissing, noEvidence);
        Assert.Equal(ImportCaseIssue.EvidenceTooLong, longEvidence);
    }

    [Fact]
    public void AReplacementCaseCannotReplaceACaseOfAnotherCompanyOrTenantOrItself()
    {
        var old = NewCase(3);

        Assert.False(ImportCase.TryCreateReplacement(old, "r", "e", Guid.NewGuid(), Tenant, OtherCompany, "C-2", 1, 1, null, Actor, Later, out _, out var otherCompany));
        Assert.False(ImportCase.TryCreateReplacement(old, "r", "e", Guid.NewGuid(), Guid.NewGuid(), Company, "C-2", 1, 1, null, Actor, Later, out _, out var otherTenant));
        Assert.False(ImportCase.TryCreateReplacement(old, "r", "e", old.Id, Tenant, Company, "C-2", 1, 1, null, Actor, Later, out _, out var itself));

        Assert.Equal(ImportCaseIssue.ReplacedCaseFromAnotherCompany, otherCompany);
        Assert.Equal(ImportCaseIssue.ReplacedCaseFromAnotherCompany, otherTenant);
        Assert.Equal(ImportCaseIssue.ReplacesItself, itself);
    }

    [Fact]
    public void AReplacementCaseStillValidatesItsOwnHeaderAndGoods()
    {
        var old = NewCase(3);

        Assert.False(ImportCase.TryCreateReplacement(old, "r", "e", Guid.NewGuid(), Tenant, Company, "", 1, 1, null, Actor, Later, out _, out var number));
        Assert.False(ImportCase.TryCreateReplacement(old, "r", "e", Guid.NewGuid(), Tenant, Company, "C-2", 1, 1, [Product("P-1"), Product("P-2")], Actor, Later, out _, out var cap));

        Assert.Equal(ImportCaseIssue.CaseNumberMissing, number);
        Assert.Equal(ImportCaseIssue.TooManyItems, cap);
    }

    // ---- product snapshot ----

    [Fact]
    public void AProductSnapshotTrimsItsTextAndKeepsAnEmptyHsCodeAsNull()
    {
        Assert.True(ImportCaseProduct.TryCreate(Guid.NewGuid(), Company, "  P-1 ", "  ذرت  ", "   ", out var product, out var issue));
        Assert.Equal(ImportCaseProductIssue.None, issue);
        Assert.Equal("P-1", product!.Code);
        Assert.Equal("ذرت", product.Name);
        Assert.Null(product.HsCode);
    }

    public static TheoryData<Guid, Guid, string?, string?, string?, ImportCaseProductIssue> InvalidProducts => new()
    {
        { Guid.Empty, Company, "P", "N", null, ImportCaseProductIssue.ProductMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Guid.Empty, "P", "N", null, ImportCaseProductIssue.CompanyMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Company, " ", "N", null, ImportCaseProductIssue.CodeMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Company, new string('p', 65), "N", null, ImportCaseProductIssue.CodeTooLong },
        { new Guid("66666666-6666-4666-8666-666666666666"), Company, "P", null, null, ImportCaseProductIssue.NameMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Company, "P", new string('n', 201), null, ImportCaseProductIssue.NameTooLong },
        { new Guid("66666666-6666-4666-8666-666666666666"), Company, "P", "N", new string('1', 17), ImportCaseProductIssue.HsCodeTooLong },
    };

    [Theory]
    [MemberData(nameof(InvalidProducts))]
    public void InvalidProductSnapshotsAreRefused(Guid id, Guid company, string? code, string? name, string? hs, ImportCaseProductIssue expected)
    {
        Assert.False(ImportCaseProduct.TryCreate(id, company, code, name, hs, out var product, out var issue));
        Assert.Null(product);
        Assert.Equal(expected, issue);
    }

    [Fact]
    public void TheDomainTypesHaveNoPublicSetters()
    {
        foreach (var type in new[] { typeof(ImportCase), typeof(ImportCaseItemChange), typeof(ImportCaseProduct) })
        {
            Assert.DoesNotContain(type.GetProperties(), property => property.SetMethod is { IsPublic: true });
        }

        Assert.Empty(typeof(ImportCaseItemChange).GetConstructors());
    }
}
