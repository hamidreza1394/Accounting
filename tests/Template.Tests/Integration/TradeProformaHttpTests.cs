using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Domain.Parties;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The Proforma endpoints behind the real gate: authentication, permission, anti-forgery, company scope and conflicts.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class TradeProformaHttpTests : IClassFixture<GrantingTradeProbeFactory>
{
	private const string Base = "/api/v1/trade/proformas";

	private static readonly string[] AllPermissions =
	[
		TradePermissionCodes.FormView("proforma"), TradePermissionCodes.FormCreate("proforma"),
		TradePermissionCodes.FormUpdate("proforma"), TradePermissionCodes.FormApprove("proforma"),
		TradePermissionCodes.FormView("import-case"), TradePermissionCodes.FormCreate("import-case"),
		TradePermissionCodes.FormView("business-profile"), TradePermissionCodes.FormCreate("business-profile"),
	];

	private readonly GrantingTradeProbeFactory factory;

	public TradeProformaHttpTests(GrantingTradeProbeFactory factory) => this.factory = factory;

	private async Task<(HttpClient Client, Guid CompanyId)> SignedInAsync(params string[] permissions)
	{
		var (user, company, periodId) = await TradeHttp.SeedAsync(factory, Domain.FiscalPeriodStatus.Open, permissions);
		var client = TradeHttp.Create(factory, out _);
		await Browser.SignInAsync(client, user);
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);
		return (client, company.Id);
	}

	private static (HttpMethod Method, string Path)[] Writes(Guid id) =>
	[
		(HttpMethod.Post, Base),
		(HttpMethod.Put, $"{Base}/{id}"),
		(HttpMethod.Post, $"{Base}/{id}/finalize"),
		(HttpMethod.Post, $"{Base}/{id}/revisions"),
		(HttpMethod.Post, $"{Base}/{id}/validity-changes"),
	];

	[Fact]
	public async Task AnonymousGets401()
	{
		using var client = TradeHttp.Create(factory, out _);
		var ct = TestContext.Current.CancellationToken;

		Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Base, ct)).StatusCode);
		foreach (var (method, path) in Writes(Guid.NewGuid()))
		{
			using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(new { }) };
			Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(request, ct)).StatusCode);
		}
	}

	[Fact]
	public async Task ViewPermissionAloneOpensNoWrite()
	{
		var (client, _) = await SignedInAsync(TradePermissionCodes.FormView("proforma"));

		foreach (var (method, path) in Writes(Guid.NewGuid()))
		{
			var response = await TradeHttp.SendAsync(client, method, path, new { });
			Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
			Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(response));
		}
	}

	[Fact]
	public async Task AWriteWithoutTheAntiforgeryTokenIsRefused()
	{
		var (client, _) = await SignedInAsync(AllPermissions);

		foreach (var (method, path) in Writes(Guid.NewGuid()))
		{
			using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(new { }) };
			var refused = await client.SendAsync(request, TestContext.Current.CancellationToken);
			Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
			// Only the anti-forgery refusal has this title and no field errors; a validation 400 has both different.
			var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
			Assert.Equal("درخواست نامعتبر است. صفحه را دوباره بارگذاری کنید.", problem.GetProperty("title").GetString());
			Assert.False(problem.TryGetProperty("errors", out _));
		}
	}

	[Fact]
	public async Task AnotherCompanyCannotReadOrWriteAndAStaleRowVersionIs409()
	{
		Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
		var ct = TestContext.Current.CancellationToken;
		var (owner, companyId) = await SignedInAsync(AllPermissions);
		var profile = await TradeHttp.SendAsync(owner, HttpMethod.Post, "/api/v1/trade/profile/versions", new
		{
			maxItemsPerCase = 3,
			maxItemsPerProforma = 5,
			maxCurrentProformasPerCase = 1,
			allowProformaSellerChange = false,
			maxCurrentOrderRegistrationsPerCase = 1,
			allowedIncoterms = new[] { "FOB" },
		});
		Assert.Equal(HttpStatusCode.OK, profile.StatusCode);
		var productId = await TradeProductTestSupport.SeedAsync(factory, companyId, "PF-PRD-1");
		var sellerId = await TradePartyTestSupport.SeedPartyAsync(factory, companyId, "PF-S-1", roles: [PartyRole.Seller]);
		var importCase = await TradeHttp.SendAsync(owner, HttpMethod.Post, "/api/v1/trade/import-cases",
			new { caseNumber = "PF-CASE-1", productIds = new[] { productId } });
		Assert.Equal(HttpStatusCode.Created, importCase.StatusCode);
		var caseId = (await importCase.Content.ReadFromJsonAsync<JsonElement>(ct)).GetProperty("id").GetGuid();
		var validUntil = DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		object Terms(string? rowVersion = null) => new
		{
			importCaseId = caseId,
			proformaNumber = "PF-HTTP-1",
			sellerPartyId = sellerId,
			validUntil,
			currencyCode = "USD",
			incotermCode = "FOB",
			lines = new[] { new { productId, quantity = "1", unitCode = "TON", unitPrice = "100" } },
			finalAmount = "100",
			stages = new[] { new { methodCode = "TT", percent = "100" } },
			rowVersion,
		};

		var created = await TradeHttp.SendAsync(owner, HttpMethod.Post, Base, Terms());
		Assert.Equal(HttpStatusCode.Created, created.StatusCode);
		var body = await created.Content.ReadFromJsonAsync<JsonElement>(ct);
		var id = body.GetProperty("id").GetGuid();
		var first = body.GetProperty("rowVersion").GetString()!;

		var (stranger, _) = await SignedInAsync(AllPermissions);
		Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"{Base}/{id}", ct)).StatusCode);
		Assert.Equal(HttpStatusCode.NotFound,
			(await TradeHttp.SendAsync(stranger, HttpMethod.Post, $"{Base}/{id}/finalize", new { rowVersion = first })).StatusCode);

		Assert.Equal(HttpStatusCode.OK, (await TradeHttp.SendAsync(owner, HttpMethod.Put, $"{Base}/{id}", Terms(first))).StatusCode);
		var stale = await TradeHttp.SendAsync(owner, HttpMethod.Post, $"{Base}/{id}/finalize", new { rowVersion = first });
		Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

		var invalid = await TradeHttp.SendAsync(owner, HttpMethod.Put, $"{Base}/{id}", Terms("not-base64"));
		Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
	}
}

public sealed class TradeProformaDenyAllHttpTests : IClassFixture<TradeProbeFactory>
{
	private readonly TradeProbeFactory factory;

	public TradeProformaDenyAllHttpTests(TradeProbeFactory factory) => this.factory = factory;

	[Fact]
	public async Task ProformaRoutesAre403ModuleUnavailableWithProductionDenyAll()
	{
		var (user, company, periodId) = await TradeHttp.SeedAsync(factory,
			permissionCodes: [TradePermissionCodes.FormView("proforma"), TradePermissionCodes.FormCreate("proforma")]);
		using var client = TradeHttp.Create(factory, out _);
		await Browser.SignInAsync(client, user);
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);

		var responses = new[]
		{
			await client.GetAsync("/api/v1/trade/proformas", TestContext.Current.CancellationToken),
			await TradeHttp.SendAsync(client, HttpMethod.Post, "/api/v1/trade/proformas", new { }),
		};

		foreach (var response in responses)
		{
			Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
			Assert.Equal("trade_module_unavailable", await TradeHttp.DetailAsync(response));
		}
	}
}
