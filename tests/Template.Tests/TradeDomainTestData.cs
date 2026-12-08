using Faranou.Modules.Trade.Application.Proformas;
using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Domain.OrderRegistrations;
using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Domain.Units;
using Xunit;

namespace Template.Tests;

/// <summary>Shared builders for tests that need a valid ImportCase, Proforma and OrderRegistration chain. Test-only; no business rule lives here.</summary>
internal static class TradeDomainTestData
{
    public static readonly Guid Tenant = new("11111111-1111-4111-8111-111111111111");
    public static readonly Guid Company = new("22222222-2222-4222-8222-222222222222");
    public static readonly Guid OtherTenant = new("99999999-9999-4999-8999-999999999999");
    public static readonly Guid OtherCompany = new("88888888-8888-4888-8888-888888888888");
    public static readonly Guid Actor = new("44444444-4444-4444-8444-444444444444");
    public static readonly DateTime Now = new(2026, 11, 24, 8, 0, 0, DateTimeKind.Utc);
    public static readonly DateOnly ValidDate = new(2026, 12, 24);

    private static int sequence;

    public static Guid NextId(int block) => new($"{block:x8}-0000-4000-8000-{Interlocked.Increment(ref sequence):x12}");

    public sealed class Ledger : IOrderRegistrationLedger
    {
        public bool HasRegistrationForProforma(Guid proformaId) => false;

        public bool IsNumberUsed(TradeDocumentNumber number) => false;
    }

    public static ImportCase CaseOf(Guid tenant, Guid company, string number = "1405-021", Guid? id = null)
    {
        Assert.True(ImportCase.TryCreate(id ?? NextId(1), tenant, company, number, 1, 5, null, Actor, Now.AddDays(-5), out var importCase, out _));
        return importCase!;
    }

    public static Proforma ProformaOf(ImportCase importCase)
    {
        Assert.True(ProformaSeller.TryCreate(NextId(2), importCase.TenantId, importCase.CompanyId, out var seller, out _));
        Assert.True(TradeUnitConversion.TryCreate("TON", "KG", 1000m, new(3, TradeRoundingMode.HalfUp), out var conversion, out _));
        Assert.True(conversion.TryConvert(10m, out var quantity, out _));
        Assert.True(PaymentPlanCalculator.TryBuild(
            "USD", 5000m, [new PaymentPlanStageInput("TT", 30m, null), new PaymentPlanStageInput("LC", 70m, null)], null, out var plan, out _));
        var terms = new ProformaCommercialTerms("USD", "CFR", [new ProformaLineTerms("10059010", "ذرت دامی", quantity, 500m)], plan!);
        Assert.True(Proforma.TryCreate(
            NextId(3), importCase.TenantId, importCase.CompanyId, importCase, $"PI-{Interlocked.Increment(ref sequence)}", seller, NextId(9), ValidDate, terms,
            CompanyIncotermPolicy.CatalogDefault, 3, Actor, Now.AddDays(-4), out var proforma, out _));
        Assert.Equal(ProformaIssue.None, proforma!.FinalizeRevision(Actor, Now.AddDays(-3)));
        return proforma!;
    }

    /// <summary>Registers an order for <paramref name="proforma" /> with an unlimited cap and an empty ledger, so tests can build faulty store contents.</summary>
    public static OrderRegistration RegistrationOf(ImportCase importCase, Proforma proforma, string? number = null, DateTime? at = null, Guid? id = null)
    {
        Assert.True(OrderRegistration.TryCreate(
            id ?? NextId(4), importCase.TenantId, importCase.CompanyId, importCase, proforma, number ?? $"OR-{Interlocked.Increment(ref sequence)}",
            new Ledger(), 99, [], null, null, Actor, at ?? Now, out var registration, out var issue));
        Assert.Equal(OrderRegistrationIssue.None, issue);
        return registration!;
    }
}
