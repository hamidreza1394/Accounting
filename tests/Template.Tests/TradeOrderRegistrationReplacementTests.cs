using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.OrderRegistrations;
using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Domain.Units;
using Xunit;

namespace Template.Tests;

/// <summary>
/// Re-registration after a cancelled order registration (D-080 item 7 and P-1, Accepted): a new independent record with a new
/// number in a new ImportCase that replaces the old one; the old record stays unchanged. Pure and schema-free.
/// </summary>
public sealed class TradeOrderRegistrationReplacementTests
{
    private static readonly Guid Tenant = new("11111111-1111-4111-8111-111111111111");
    private static readonly Guid Company = new("22222222-2222-4222-8222-222222222222");
    private static readonly Guid OtherTenant = new("99999999-9999-4999-8999-999999999999");
    private static readonly Guid OtherCompany = new("88888888-8888-4888-8888-888888888888");
    private static readonly Guid Actor = new("44444444-4444-4444-8444-444444444444");
    private static readonly DateTime Now = new(2026, 11, 24, 8, 0, 0, DateTimeKind.Utc);
    private static readonly DateOnly ValidDate = new(2026, 12, 24);
    private static int sequence;

    private sealed class Ledger : IOrderRegistrationLedger
    {
        public HashSet<string> Numbers { get; } = [];

        public bool HasRegistrationForProforma(Guid proformaId) => false;

        public bool IsNumberUsed(TradeDocumentNumber number) => Numbers.Contains(number.Normalized);
    }

    private static Guid NextId(int block) => new($"{block:x8}-0000-4000-8000-{Interlocked.Increment(ref sequence):x12}");

    private static ImportCase CaseOf(Guid tenant, Guid company, string number)
    {
        Assert.True(ImportCase.TryCreate(NextId(1), tenant, company, number, 1, 5, null, Actor, Now.AddDays(-5), out var importCase, out _));
        return importCase!;
    }

    private static ImportCase ReplacementCaseOf(ImportCase replaced, string number)
    {
        Assert.True(ImportCase.TryCreateReplacement(
            replaced, "ابطال ثبت‌سفارش", "نامهٔ ابطال ۱۲", NextId(1), replaced.TenantId, replaced.CompanyId, number, 1, 5, null, Actor, Now.AddDays(2),
            out var importCase, out var issue));
        Assert.Equal(ImportCaseIssue.None, issue);
        return importCase!;
    }

    private static Proforma ProformaOf(ImportCase importCase, DateOnly? validUntil = null)
    {
        Assert.True(ProformaSeller.TryCreate(NextId(2), importCase.TenantId, importCase.CompanyId, out var seller, out _));
        Assert.True(TradeUnitConversion.TryCreate("TON", "KG", 1000m, new(3, TradeRoundingMode.HalfUp), out var conversion, out _));
        Assert.True(conversion.TryConvert(10m, out var quantity, out _));
        Assert.True(PaymentPlanCalculator.TryBuild(
            "USD", 5000m, [new PaymentPlanStageInput("TT", 30m, null), new PaymentPlanStageInput("LC", 70m, null)], null, out var plan, out _));
        var terms = new ProformaCommercialTerms("USD", "CFR", [new ProformaLineTerms("10059010", "ذرت دامی", quantity, 500m)], plan!);
        Assert.True(Proforma.TryCreate(
            NextId(3), importCase.TenantId, importCase.CompanyId, importCase, $"PI-{Interlocked.Increment(ref sequence)}", seller, NextId(9), validUntil ?? ValidDate, terms,
            CompanyIncotermPolicy.CatalogDefault, 3, Actor, Now.AddDays(-4), out var proforma, out _));
        Assert.Equal(ProformaIssue.None, proforma!.FinalizeRevision(Actor, Now.AddDays(-3)));
        return proforma!;
    }

    private static OrderRegistration Registered(ImportCase importCase, string number = "OR-100", bool cancel = true)
    {
        Assert.True(OrderRegistration.TryCreate(
            NextId(4), importCase.TenantId, importCase.CompanyId, importCase, ProformaOf(importCase), number, new Ledger(), 1, [], null, null,
            Actor, Now, out var registration, out _));
        if (cancel)
        {
            Assert.Equal(OrderRegistrationIssue.None, registration!.Cancel("ثبت اشتباه", Actor, Now.AddDays(1)));
        }

        return registration!;
    }

    private static (OrderRegistration Cancelled, ImportCase OldCase, ImportCase NewCase) Chain()
    {
        var oldCase = CaseOf(Tenant, Company, "1405-021");
        var cancelled = Registered(oldCase);
        return (cancelled, oldCase, ReplacementCaseOf(oldCase, "1405-022"));
    }

    private static OrderRegistrationIssue Replace(
        OrderRegistration? replaced, ImportCase importCase, string? number = "OR-200", Ledger? ledger = null, Guid? tenant = null, Guid? company = null)
    {
        var admitted = OrderRegistration.TryCreateReplacement(
            replaced, NextId(5), tenant ?? importCase.TenantId, company ?? importCase.CompanyId, importCase, ProformaOf(importCase), number,
            ledger ?? new Ledger(), 1, [], null, null, Actor, Now.AddDays(3), out var registration, out var issue);
        Assert.Equal(issue == OrderRegistrationIssue.None, admitted);
        Assert.Equal(admitted, registration is not null);
        return issue;
    }

    [Fact]
    public void ACancelledRegistrationIsReplacedByANewIndependentRecordInTheReplacementCase()
    {
        var (cancelled, oldCase, newCase) = Chain();
        var amendmentsBefore = cancelled.Amendments.Count;

        Assert.True(OrderRegistration.TryCreateReplacement(
            cancelled, NextId(5), Tenant, Company, newCase, ProformaOf(newCase), "OR-200", new Ledger(), 1, [], null, null, Actor,
            Now.AddDays(3), out var replacement, out var issue));

        Assert.Equal(OrderRegistrationIssue.None, issue);
        Assert.Equal(cancelled.Id, replacement!.ReplacesOrderRegistrationId);
        Assert.NotEqual(cancelled.Id, replacement.Id);
        Assert.Equal(newCase.Id, replacement.ImportCaseId);
        Assert.Equal("OR-200", replacement.Number.Display);
        Assert.Equal(OrderRegistrationStatus.Registered, replacement.Status);
        Assert.True(newCase.AreItemsLocked);
        // The cancelled record and its case stay exactly as they were.
        Assert.Equal(OrderRegistrationStatus.Cancelled, cancelled.Status);
        Assert.Equal("OR-100", cancelled.Number.Display);
        Assert.Equal(oldCase.Id, cancelled.ImportCaseId);
        Assert.Equal(amendmentsBefore, cancelled.Amendments.Count);
        Assert.Equal(cancelled.Id, oldCase.ItemsLockedByOrderRegistrationId);
        Assert.Null(cancelled.ReplacesOrderRegistrationId);
    }

    [Fact]
    public void AnOrdinaryRegistrationReplacesNothing()
    {
        var registration = Registered(CaseOf(Tenant, Company, "1405-030"), cancel: false);
        Assert.Null(registration.ReplacesOrderRegistrationId);
    }

    [Fact]
    public void OnlyACancelledRegistrationCanBeReplaced()
    {
        var oldCase = CaseOf(Tenant, Company, "1405-021");
        var live = Registered(oldCase, cancel: false);
        var newCase = ReplacementCaseOf(oldCase, "1405-022");

        Assert.Equal(OrderRegistrationIssue.ReplacedRegistrationNotCancelled, Replace(live, newCase));
        Assert.False(newCase.AreItemsLocked);
    }

    [Fact]
    public void ANumberOfTheCancelledRegistrationIsNeverReusedEvenWhenTheLedgerOmitsIt()
    {
        var (cancelled, _, newCase) = Chain();

        Assert.Equal(OrderRegistrationIssue.NumberAlreadyUsed, Replace(cancelled, newCase, "or-100"));
        Assert.False(newCase.AreItemsLocked);
    }

    [Fact]
    public void ANumberUsedByAnotherRegistrationOfTheCompanyIsRefusedByTheLedger()
    {
        var (cancelled, _, newCase) = Chain();
        var ledger = new Ledger();
        ledger.Numbers.Add("OR-777");

        Assert.Equal(OrderRegistrationIssue.NumberAlreadyUsed, Replace(cancelled, newCase, "OR-777", ledger));
    }

    [Fact]
    public void TheReplacingCaseMustBeTheReplacementOfTheCancelledRegistrationsCase()
    {
        var (cancelled, oldCase, _) = Chain();
        var unrelated = CaseOf(Tenant, Company, "1405-050");

        Assert.Equal(OrderRegistrationIssue.ImportCaseDoesNotReplaceTheRegistrationsCase, Replace(cancelled, unrelated));
        // Re-registering inside the very same case is not a replacement (P-1: a new case is required).
        Assert.Equal(OrderRegistrationIssue.ImportCaseDoesNotReplaceTheRegistrationsCase, Replace(cancelled, oldCase));
    }

    [Fact]
    public void ACancelledRegistrationOfAnotherCompanyOrTenantCannotBeReplaced()
    {
        var (_, _, newCase) = Chain();
        var foreignCompany = Registered(CaseOf(Tenant, OtherCompany, "1405-021"));
        var foreignTenant = Registered(CaseOf(OtherTenant, Company, "1405-021"));

        Assert.Equal(OrderRegistrationIssue.ReplacedRegistrationFromAnotherCompany, Replace(foreignCompany, newCase));
        Assert.Equal(OrderRegistrationIssue.ReplacedRegistrationFromAnotherCompany, Replace(foreignTenant, newCase));
        Assert.False(newCase.AreItemsLocked);
    }

    [Fact]
    public void AReplacementInAnotherCompanyCaseIsRefusedBeforeAnythingIsLocked()
    {
        var (cancelled, _, newCase) = Chain();

        Assert.Equal(OrderRegistrationIssue.ImportCaseFromAnotherCompany, Replace(cancelled, newCase, company: OtherCompany));
        Assert.False(newCase.AreItemsLocked);
    }

    [Fact]
    public void AMissingReplacedRegistrationIsNotTreatedAsAnOrdinaryRegistration()
    {
        // TryCreateReplacement never degrades to TryCreate: with no registration to replace the new record would carry no link.
        var (_, _, newCase) = Chain();
        Assert.Equal(OrderRegistrationIssue.ReplacedRegistrationMissing, Replace(null, newCase));
        Assert.False(newCase.AreItemsLocked);
    }

    // D-080 P-1: a case that already holds its own cancelled registration is final too; the next re-registration needs a newer case.
    [Fact]
    public void ARegistrationCannotBeReplacedIntoACaseThatAlreadyHoldsACancelledRegistration()
    {
        var (cancelled, _, newCase) = Chain();
        var cancelledInNewCase = Registered(newCase, "OR-150");

        Assert.False(OrderRegistration.TryCreateReplacement(
            cancelled, NextId(5), Tenant, Company, newCase, ProformaOf(newCase), "OR-250", new Ledger(), 1, [cancelledInNewCase], null, null, Actor,
            Now.AddDays(3), out var registration, out var issue));

        Assert.Null(registration);
        Assert.Equal(OrderRegistrationIssue.CaseHasCancelledRegistration, issue);
    }

    [Fact]
    public void TheOrdinaryRulesStillApplyToAReplacement()
    {
        var (cancelled, _, newCase) = Chain();

        Assert.Equal(OrderRegistrationIssue.NumberMissing, Replace(cancelled, newCase, "  "));
        Assert.False(OrderRegistration.TryCreateReplacement(
            cancelled, NextId(5), Tenant, Company, newCase, ProformaOf(newCase), "OR-300", new Ledger(), null, [], null, null, Actor, Now.AddDays(3),
            out _, out var capIssue));
        Assert.Equal(OrderRegistrationIssue.CurrentRegistrationCapUnavailable, capIssue);
        Assert.False(OrderRegistration.TryCreateReplacement(
            cancelled, NextId(5), Tenant, Company, newCase, ProformaOf(newCase, new DateOnly(2026, 11, 20)), "OR-300", new Ledger(), 1, [], null, null, Actor,
            Now.AddDays(3), out _, out var expiredIssue));
        Assert.Equal(OrderRegistrationIssue.ExpiredProformaRequiresSecondApproval, expiredIssue);
        Assert.False(newCase.AreItemsLocked);
    }
}
