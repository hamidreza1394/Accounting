using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ReferenceData;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Server.Api.Trade;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Read-only catalogs for the future Proforma form (D-123 items 7, 8 and 9): currencies, ICC Incoterms 2020 and payment
/// methods, behind the real Trade gate with the Proforma view permission. Gate behaviour and content run on the InMemory
/// provider; no Trade table is read.
/// </summary>
[Collection(TradeHttp.CollectionName)]
public sealed class TradeProformaReferenceHttpTests : IClassFixture<GrantingTradeProbeFactory>
{
	private const string Currencies = "/api/v1/trade/reference/currencies";
	private const string Incoterms = "/api/v1/trade/reference/incoterms";
	private const string PaymentMethods = "/api/v1/trade/reference/payment-methods";
	private static readonly string[] Routes = [Currencies, Incoterms, PaymentMethods];
	private static readonly string ProformaView = TradePermissionCodes.FormView("proforma");

	private readonly GrantingTradeProbeFactory factory;

	public TradeProformaReferenceHttpTests(GrantingTradeProbeFactory factory) => this.factory = factory;

	private async Task<HttpClient> SignedInAsync(params string[] permissions)
	{
		var (user, company, periodId) = await TradeHttp.SeedAsync(factory, Domain.FiscalPeriodStatus.Open, permissions);
		var client = TradeHttp.Create(factory, out _);
		await Browser.SignInAsync(client, user);
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);
		return client;
	}

	private static async Task<JsonElement[]> ItemsAsync(HttpClient client, string route)
	{
		var response = await client.GetAsync(route, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		TradePartyTestSupport.AssertNoStore(response);
		return (await TradePartyTestSupport.JsonAsync(response)).EnumerateArray().ToArray();
	}

	private static string[] Codes(JsonElement[] items) => [.. items.Select(item => item.GetProperty("code").GetString()!)];

	private static void AssertPersianAndEnglishNames(JsonElement item)
	{
		Assert.Contains(item.GetProperty("nameFa").GetString()!, character => character >= '؀' && character <= 'ۿ');
		Assert.False(string.IsNullOrWhiteSpace(item.GetProperty("nameEn").GetString()));
	}

	[Fact]
	public void TheThreeRoutesAreGetReadWithProformaViewAndTradeMetadata()
	{
		var endpoints = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();

		foreach (var route in Routes)
		{
			var endpoint = Assert.Single(endpoints, item => item.RoutePattern.RawText == route);
			Assert.Equal(["GET"], endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.ToArray());
			var operation = Assert.Single(endpoint.Metadata.GetOrderedMetadata<TradeOperationMetadata>());
			Assert.Equal("trade.form.proforma.view", operation.PermissionCode);
			Assert.Equal(TradeAccessIntent.Read, operation.Intent);
			Assert.False(operation.PeriodIndependent);
			Assert.NotNull(endpoint.Metadata.GetMetadata<TradeGateMarker>());
		}

		// Read-only: no other verb exists on these paths.
		Assert.DoesNotContain(endpoints, item => Routes.Contains(item.RoutePattern.RawText)
			&& item.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods.Any(verb => verb != "GET"));
	}

	[Fact]
	public async Task AnonymousGets401OnEveryRoute()
	{
		using var client = TradeHttp.Create(factory, out _);

		foreach (var route in Routes)
		{
			Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(route, TestContext.Current.CancellationToken)).StatusCode);
		}
	}

	[Fact]
	public async Task WithoutProformaViewEveryRouteGets403TradeForbiddenEvenWithOtherTradePermissions()
	{
		var client = await SignedInAsync(
			TradePermissionCodes.FormView("party"), TradePermissionCodes.FormView("product"),
			TradePermissionCodes.FormCreate("proforma"), TradePermissionCodes.FormUpdate("proforma"));

		foreach (var route in Routes)
		{
			var response = await client.GetAsync(route, TestContext.Current.CancellationToken);
			Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
			Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(response));
			TradePartyTestSupport.AssertNoStore(response);
		}
	}

	[Fact]
	public async Task CurrenciesAreTheWholeCatalogOrderedByCodeWithMinorUnits()
	{
		var client = await SignedInAsync(ProformaView);

		var items = await ItemsAsync(client, Currencies);

		var codes = Codes(items);
		Assert.Equal(TradeReferenceData.Currencies.Select(currency => currency.Code).Order(StringComparer.Ordinal), codes);
		Assert.Equal(codes.Distinct(StringComparer.Ordinal).Count(), codes.Length);
		var usd = Assert.Single(items, item => item.GetProperty("code").GetString() == "USD");
		Assert.Equal(2, usd.GetProperty("minorUnits").GetInt32());
		Assert.All(items, AssertPersianAndEnglishNames);
	}

	[Fact]
	public async Task IncotermsAreExactlyTheElevenIcc2020RulesInCatalogOrder()
	{
		var client = await SignedInAsync(ProformaView);

		var items = await ItemsAsync(client, Incoterms);

		Assert.Equal(
			["EXW", "FCA", "CPT", "CIP", "DAP", "DPU", "DDP", "FAS", "FOB", "CFR", "CIF"],
			Codes(items));
		Assert.Equal(["FAS", "FOB", "CFR", "CIF"],
			items.Where(item => item.GetProperty("seaOnly").GetBoolean()).Select(item => item.GetProperty("code").GetString()!));
		Assert.All(items, AssertPersianAndEnglishNames);
	}

	[Fact]
	public async Task PaymentMethodsAreExactlyTheFiveAcceptedMethodsInCatalogOrder()
	{
		var client = await SignedInAsync(ProformaView);

		var items = await ItemsAsync(client, PaymentMethods);

		Assert.Equal(["TT", "LC", "DP", "DA", "OPEN_ACCOUNT"], Codes(items));
		Assert.All(items, AssertPersianAndEnglishNames);
	}

	[Fact]
	public async Task QueryStringsCannotFilterOrScopeTheCatalogs()
	{
		var client = await SignedInAsync(ProformaView);
		var foreign = Guid.NewGuid();

		foreach (var route in Routes)
		{
			var plain = await ItemsAsync(client, route);
			var forged = await ItemsAsync(client, $"{route}?companyId={foreign}&tenantId={foreign}&code=USD&take=1");
			Assert.Equal(Codes(plain), Codes(forged));
		}
	}
}
