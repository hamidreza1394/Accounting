using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.Units;
using Faranou.Modules.Trade.Domain.Proformas;
using Xunit;

namespace Template.Tests;

/// <summary>
/// The Proforma aggregate and its immutable Revisions (S3-3; D-104, D-116 items 1 and 3, D-123 items 6, 7 and 8).
/// Pure and schema-free; ValidUntil (A-1) and lifecycle statuses (N-1) are not modelled.
/// </summary>
public sealed class TradeProformaTests
{
    private static readonly Guid Tenant = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Company = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid OtherCompany = new("88888888-8888-4888-8888-888888888888");
    private static readonly Guid SellerParty = new("77777777-7777-4777-8777-777777777777");
    private static readonly Guid Actor = new("44444444-4444-4444-8444-444444444444");
    private static readonly DateTime Created = new(2026, 11, 20, 6, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2026, 11, 25, 6, 0, 0, DateTimeKind.Utc);
    private static readonly CompanyIncotermPolicy AllIncoterms = CompanyIncotermPolicy.CatalogDefault;

    private static readonly ImportCase Case = CaseOf(Tenant, Company);
    private static readonly ProformaSeller Seller = SellerOf(Tenant, Company);

    private static ImportCase CaseOf(Guid tenant, Guid company)
    {
        Assert.True(ImportCase.TryCreate(
            new Guid("33333333-3333-4333-8333-333333333333"), tenant, company, "1405-021", 1, 5, null, new Guid("44444444-4444-4444-8444-444444444444"),
            new DateTime(2026, 11, 19, 6, 0, 0, DateTimeKind.Utc), out var importCase, out _));
        return importCase!;
    }

    private static ProformaSeller SellerOf(Guid tenant, Guid company)
    {
        Assert.True(ProformaSeller.TryCreate(SellerParty, tenant, company, out var seller, out _));
        return seller!;
    }

    private static TradeQuantitySnapshot Qty(decimal tons)
    {
        Assert.True(TradeUnitConversion.TryCreate("TON", "KG", 1000m, new(3, TradeRoundingMode.HalfUp), out var conversion, out _));
        Assert.True(conversion.TryConvert(tons, out var snapshot, out _));
        return snapshot;
    }

    private static PaymentPlan Plan(string currency = "USD", decimal total = 5000m, decimal firstPercent = 30m)
    {
        Assert.True(PaymentPlanCalculator.TryBuild(
            currency, total, [new PaymentPlanStageInput("TT", firstPercent, null), new PaymentPlanStageInput("LC", 100m - firstPercent, null)],
            null, out var plan, out _));
        return plan!;
    }

    private static ProformaLineTerms Line(string name = "ذرت دامی", string? hs = "10059010", decimal tons = 10m, decimal price = 500m) =>
        new(hs, name, Qty(tons), price);

    private static ProformaCommercialTerms Terms(
        string currency = "USD", string? incoterm = "CFR", IReadOnlyList<ProformaLineTerms>? lines = null, PaymentPlan? plan = null) =>
        new(currency, incoterm, lines ?? [Line()], plan ?? Plan(currency));

    private static Proforma NewProforma(ProformaCommercialTerms? terms = null, int maxItems = 3, CompanyIncotermPolicy? policy = null)
    {
        Assert.True(Proforma.TryCreate(
            Guid.NewGuid(), Tenant, Company, Case, "PI-7781", Seller, terms ?? Terms(), policy ?? AllIncoterms, maxItems, Actor, Created,
            out var proforma, out var issue));
        Assert.Equal(ProformaIssue.None, issue);
        return proforma!;
    }

    private static ProformaIssue CreateIssue(
        ProformaCommercialTerms? terms = null, CompanyIncotermPolicy? policy = null, int maxItems = 3, bool nullPolicy = false)
    {
        Proforma.TryCreate(
            Guid.NewGuid(), Tenant, Company, Case, "PI-1", Seller, terms, nullPolicy ? null : policy ?? AllIncoterms, maxItems, Actor, Created,
            out var proforma, out var issue);
        Assert.Null(proforma);
        return issue;
    }

    [Fact]
    public void CreatingAProformaRecordsRevisionOneWithoutAReasonAndTheIdentity()
    {
        var proforma = NewProforma();

        Assert.Equal(Tenant, proforma.TenantId);
        Assert.Equal(Company, proforma.CompanyId);
        Assert.Equal(Case.Id, proforma.ImportCaseId);
        Assert.Equal(SellerParty, proforma.SellerPartyId);
        Assert.Equal("PI-7781", proforma.Number.Display);
        var revision = Assert.Single(proforma.Revisions);
        Assert.Same(revision, proforma.CurrentRevision);
        Assert.Equal(1, revision.RevisionNumber);
        Assert.Null(revision.Reason);
        Assert.Equal(Actor, revision.CreatedByUserId);
        Assert.Equal(Created, revision.CreatedAtUtc);
        Assert.Equal("USD", revision.Terms.CurrencyCode);
    }

    [Fact]
    public void LinesMayCarryDifferentHsCodes()
    {
        var proforma = NewProforma(Terms(lines: [Line("ذرت", "10059010"), Line("کنجاله سویا", "23040000")]));

        Assert.Equal(["10059010", "23040000"], proforma.CurrentRevision.Terms.Lines.Select(line => line.HsCode));
    }

    [Fact]
    public void AChangeOfCommercialTermsCreatesTheNextRevisionAndKeepsTheEarlierOneUnchanged()
    {
        var proforma = NewProforma();
        var first = proforma.CurrentRevision;

        Assert.Equal(ProformaIssue.None, proforma.CreateRevision(Terms(lines: [Line(price: 480m)]), AllIncoterms, "  price agreed lower  ", Actor, Later));

        Assert.Equal([1, 2], proforma.Revisions.Select(revision => revision.RevisionNumber));
        Assert.Same(first, proforma.Revisions[0]);
        Assert.Equal(500m, proforma.Revisions[0].Terms.Lines[0].UnitPrice);
        Assert.Equal(480m, proforma.CurrentRevision.Terms.Lines[0].UnitPrice);
        Assert.Equal("price agreed lower", proforma.CurrentRevision.Reason);
        Assert.Equal(Later, proforma.CurrentRevision.CreatedAtUtc);
    }

    [Fact]
    public void EqualTermsAreNotStoredAsANewRevision()
    {
        var proforma = NewProforma();

        Assert.Equal(ProformaIssue.NoCommercialChange, proforma.CreateRevision(Terms(), AllIncoterms, "no change", Actor, Later));
        Assert.Single(proforma.Revisions);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void ARevisionNeedsAReason(string? reason)
    {
        var proforma = NewProforma();

        Assert.Equal(ProformaIssue.ReasonMissing, proforma.CreateRevision(Terms(incoterm: "FOB"), AllIncoterms, reason, Actor, Later));
        Assert.Equal(ProformaIssue.ReasonTooLong,
            proforma.CreateRevision(Terms(incoterm: "FOB"), AllIncoterms, new string('r', Proforma.MaxReasonLength + 1), Actor, Later));
        Assert.Single(proforma.Revisions);
    }

    [Fact]
    public void ARevisionNeedsAnActorAndUtcTime()
    {
        var proforma = NewProforma();

        Assert.Equal(ProformaIssue.ActorMissing, proforma.CreateRevision(Terms(incoterm: "FOB"), AllIncoterms, "r", Guid.Empty, Later));
        Assert.Equal(ProformaIssue.TimeNotUtc,
            proforma.CreateRevision(Terms(incoterm: "FOB"), AllIncoterms, "r", Actor, DateTime.SpecifyKind(Later, DateTimeKind.Local)));
    }

    [Fact]
    public void TheStoredRevisionIsACopySoTheCallersListCannotChangeIt()
    {
        var lines = new List<ProformaLineTerms> { Line() };
        var proforma = NewProforma(Terms(lines: lines));

        lines[0] = Line(price: 1m);
        lines.Add(Line("other"));

        var stored = proforma.CurrentRevision.Terms.Lines;
        Assert.Single(stored);
        Assert.Equal(500m, stored[0].UnitPrice);
        Assert.Throws<NotSupportedException>(() => ((IList<ProformaLineTerms>)stored).Add(Line()));
    }

    // D-123 item 6: the seller is part of the identity; there is no operation to change it.
    [Fact]
    public void TheSellerAndTheImportCaseCannotBeChanged()
    {
        Assert.Null(typeof(Proforma).GetProperty(nameof(Proforma.SellerPartyId))!.SetMethod);
        Assert.Null(typeof(Proforma).GetProperty(nameof(Proforma.ImportCaseId))!.SetMethod);
        Assert.DoesNotContain(typeof(Proforma).GetMethods(), method => !method.IsSpecialName && method.Name.Contains("Seller", StringComparison.Ordinal));
    }

    // D-123 item 7: one currency per Revision.
    [Fact]
    public void APaymentPlanInAnotherCurrencyIsRefused()
    {
        Assert.Equal(ProformaIssue.PaymentPlanCurrencyMismatch, CreateIssue(Terms(currency: "USD", plan: Plan("EUR"))));
    }

    [Theory]
    [InlineData("XXX")]
    [InlineData("usd")]
    [InlineData("")]
    public void AnUnknownOrNonCanonicalCurrencyIsRefused(string currency)
    {
        Assert.Equal(ProformaIssue.PaymentPlanCurrencyMismatch, CreateIssue(Terms(currency: currency, plan: Plan("USD"))));
    }

    // D-123 item 8: Incoterm from the company's allowed list, which is a subset of ICC 2020.
    [Fact]
    public void AnIncotermOutsideTheCompanyListIsRefusedOnCreateAndRevision()
    {
        Assert.True(CompanyIncotermPolicy.TryCreate(["FOB", "CFR"], out var seaOnly, out _));

        Assert.Equal(ProformaIssue.IncotermNotAllowed, CreateIssue(Terms(incoterm: "DAP"), seaOnly));

        var proforma = NewProforma(Terms(incoterm: "CFR"), policy: seaOnly);
        Assert.Equal(ProformaIssue.IncotermNotAllowed, proforma.CreateRevision(Terms(incoterm: "EXW"), seaOnly, "r", Actor, Later));
        Assert.Equal(ProformaIssue.None, proforma.CreateRevision(Terms(incoterm: "FOB"), seaOnly, "r", Actor, Later));
    }

    [Fact]
    public void AnIncotermOutsideTheIcc2020CatalogIsRefusedEvenWithTheCatalogPolicy()
    {
        Assert.Equal(ProformaIssue.IncotermNotAllowed, CreateIssue(Terms(incoterm: "DDU")));
    }

    [Fact]
    public void AMissingIncotermPolicyFailsClosed()
    {
        Assert.Equal(ProformaIssue.IncotermPolicyMissing, CreateIssue(Terms(), nullPolicy: true));
    }

    [Fact]
    public void TheLineCountRespectsTheItemCapOnCreateAndRevision()
    {
        Assert.Equal(ProformaIssue.TooManyLines, CreateIssue(Terms(lines: [Line("a"), Line("b")]), maxItems: 1));

        var proforma = NewProforma(maxItems: 2);
        Assert.Equal(ProformaIssue.TooManyLines, proforma.CreateRevision(Terms(lines: [Line("a"), Line("b"), Line("c")]), AllIncoterms, "r", Actor, Later));
        Assert.Equal(ProformaIssue.None, proforma.CreateRevision(Terms(lines: [Line("a"), Line("b")]), AllIncoterms, "r", Actor, Later));
    }

    public static TheoryData<ProformaLineTerms?, ProformaIssue> InvalidLines => new()
    {
        { null, ProformaIssue.LineMissing },
        { new ProformaLineTerms("1005", null, Qty(1m), 1m), ProformaIssue.LineProductNameMissing },
        { new ProformaLineTerms("1005", " ", Qty(1m), 1m), ProformaIssue.LineProductNameMissing },
        { new ProformaLineTerms("1005", new string('n', 201), Qty(1m), 1m), ProformaIssue.LineProductNameTooLong },
        { new ProformaLineTerms(new string('1', 17), "n", Qty(1m), 1m), ProformaIssue.LineHsCodeTooLong },
        { new ProformaLineTerms("1005", "n", Qty(1m), 0m), ProformaIssue.LineUnitPriceNotPositive },
        { new ProformaLineTerms("1005", "n", Qty(1m), -5m), ProformaIssue.LineUnitPriceNotPositive },
        { new ProformaLineTerms("1005", "n", null!, 1m), ProformaIssue.LineMissing },
    };

    [Theory]
    [MemberData(nameof(InvalidLines))]
    public void InvalidLinesAreRefused(ProformaLineTerms? line, ProformaIssue expected)
    {
        Assert.Equal(expected, CreateIssue(Terms(lines: [line!])));
    }

    [Fact]
    public void ALineWithoutHsCodeIsAccepted()
    {
        var proforma = NewProforma(Terms(lines: [Line(hs: null)]));
        Assert.Null(proforma.CurrentRevision.Terms.Lines[0].HsCode);
    }

    [Fact]
    public void MissingTermsOrLinesAreRefused()
    {
        Assert.Equal(ProformaIssue.TermsMissing, CreateIssue(null));
        Assert.Equal(ProformaIssue.LinesMissing, CreateIssue(Terms(lines: [])));
    }

    public static TheoryData<Guid, Guid, Guid, bool, string?, bool, int, Guid, DateTime, ProformaIssue> InvalidHeaders => new()
    {
        { Guid.Empty, Tenant, Company, true, "PI-1", true, 1, Actor, Created, ProformaIssue.IdMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Guid.Empty, Company, true, "PI-1", true, 1, Actor, Created, ProformaIssue.TenantMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Guid.Empty, true, "PI-1", true, 1, Actor, Created, ProformaIssue.CompanyMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, false, "PI-1", true, 1, Actor, Created, ProformaIssue.ImportCaseMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, true, " ", true, 1, Actor, Created, ProformaIssue.NumberMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, true, new string('1', 65), true, 1, Actor, Created, ProformaIssue.NumberTooLong },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, true, "PI-1", false, 1, Actor, Created, ProformaIssue.SellerMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, true, "PI-1", true, 0, Actor, Created, ProformaIssue.ItemCapInvalid },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, true, "PI-1", true, 1, Guid.Empty, Created, ProformaIssue.ActorMissing },
        { new Guid("66666666-6666-4666-8666-666666666666"), Tenant, Company, true, "PI-1", true, 1, Actor, new DateTime(2026, 11, 20, 6, 0, 0, DateTimeKind.Unspecified), ProformaIssue.TimeNotUtc },
    };

    [Theory]
    [MemberData(nameof(InvalidHeaders))]
    public void InvalidHeadersAreRefused(Guid id, Guid tenant, Guid company, bool withCase, string? number, bool withSeller, int cap, Guid actor, DateTime at, ProformaIssue expected)
    {
        // Case and seller are owned by the context under test, so only the listed field is wrong.
        var importCase = withCase ? (tenant == Guid.Empty || company == Guid.Empty ? Case : CaseOf(tenant, company)) : null;
        var seller = withSeller ? (tenant == Guid.Empty || company == Guid.Empty ? Seller : SellerOf(tenant, company)) : null;

        Assert.False(Proforma.TryCreate(id, tenant, company, importCase, number, seller, Terms(), AllIncoterms, cap, actor, at, out var proforma, out var issue));
        Assert.Null(proforma);
        Assert.Equal(expected, issue);
    }

    // Ownership (D-087, D-119): the case and the seller must belong to the Proforma's own tenant and company.
    [Fact]
    public void AnImportCaseOfAnotherCompanyOrTenantIsRefused()
    {
        foreach (var foreignCase in new[] { CaseOf(Tenant, OtherCompany), CaseOf(Guid.NewGuid(), Company) })
        {
            Assert.False(Proforma.TryCreate(
                Guid.NewGuid(), Tenant, Company, foreignCase, "PI-1", Seller, Terms(), AllIncoterms, 3, Actor, Created, out var proforma, out var issue));
            Assert.Null(proforma);
            Assert.Equal(ProformaIssue.ImportCaseFromAnotherCompany, issue);
        }
    }

    [Fact]
    public void ASellerOfAnotherCompanyOrTenantIsRefused()
    {
        foreach (var foreignSeller in new[] { SellerOf(Tenant, OtherCompany), SellerOf(Guid.NewGuid(), Company) })
        {
            Assert.False(Proforma.TryCreate(
                Guid.NewGuid(), Tenant, Company, Case, "PI-1", foreignSeller, Terms(), AllIncoterms, 3, Actor, Created, out var proforma, out var issue));
            Assert.Null(proforma);
            Assert.Equal(ProformaIssue.SellerFromAnotherCompany, issue);
        }
    }

    [Fact]
    public void TheProformaTakesItsCaseIdentifierFromTheOwnedCase()
    {
        var proforma = NewProforma();

        Assert.Equal(Case.Id, proforma.ImportCaseId);
        Assert.Equal(Case.TenantId, proforma.TenantId);
        Assert.Equal(Case.CompanyId, proforma.CompanyId);
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void ASellerReferenceNeedsPartyTenantAndCompany(bool noParty, bool noTenant, bool noCompany)
    {
        Assert.False(ProformaSeller.TryCreate(
            noParty ? Guid.Empty : SellerParty, noTenant ? Guid.Empty : Tenant, noCompany ? Guid.Empty : Company, out var seller, out var issue));
        Assert.Null(seller);
        Assert.Equal(noParty ? ProformaSellerIssue.PartyMissing : noTenant ? ProformaSellerIssue.TenantMissing : ProformaSellerIssue.CompanyMissing, issue);
    }

    // Layering: the aggregate and its value types live in the domain layer, which does not reference the application layer.
    [Fact]
    public void TheProformaAggregateLivesInTheDomainLayerWithoutApplicationDependencies()
    {
        Assert.Equal(typeof(ImportCase).Assembly, typeof(Proforma).Assembly);
        Assert.Equal(typeof(ImportCase).Assembly, typeof(PaymentPlan).Assembly);
        Assert.Equal(typeof(ImportCase).Assembly, typeof(ProformaCommercialTerms).Assembly);
        Assert.DoesNotContain(
            typeof(Proforma).Assembly.GetReferencedAssemblies(),
            name => name.Name is "Trade.Application" or "Trade.Infrastructure" || name.Name!.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal));
    }

    [Fact]
    public void ThereIsNoWayToEditOrRemoveARevision()
    {
        Assert.Empty(typeof(ProformaRevision).GetConstructors());
        Assert.DoesNotContain(typeof(ProformaRevision).GetProperties(), property => property.SetMethod is { IsPublic: true });
        Assert.DoesNotContain(typeof(Proforma).GetProperties(), property => property.SetMethod is { IsPublic: true });
        Assert.False(NewProforma().Revisions is List<ProformaRevision>);
    }
}
