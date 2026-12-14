using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Business profile endpoints behind the real gate with a granting entitlement double.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class TradeBusinessProfileHttpTests : IClassFixture<GrantingTradeProbeFactory>
{
	private readonly GrantingTradeProbeFactory factory;

	public TradeBusinessProfileHttpTests(GrantingTradeProbeFactory factory) => this.factory = factory;

	private static string Base => "/api/v1/trade/profile";
	private static string View => TradePermissionCodes.FormView("business-profile");
	private static string Create => TradePermissionCodes.FormCreate("business-profile");

	// Property names are the wire contract the real UI sends (tradeClient.publishProfileBody):
	// System.Text.Json matches them case-insensitively, so a misspelled key would silently bind to
	// null instead of failing the test.
	private static object PublishBody(
		int maxItemsPerCase = 10, int maxItemsPerProforma = 5, int maxCurrentProformasPerCase = 1,
		bool allowProformaSellerChange = false, int maxCurrentOrderRegistrationsPerCase = 1, string[]? incoterms = null) => new
	{
		maxItemsPerCase,
		maxItemsPerProforma,
		maxCurrentProformasPerCase,
		allowProformaSellerChange,
		maxCurrentOrderRegistrationsPerCase,
		allowedIncoterms = incoterms ?? new[] { "EXW", "FOB", "CIF" },
	};

	private async Task<(HttpClient Client, Guid CompanyId, Guid PeriodId)> SignedInAsync(
		Domain.FiscalPeriodStatus status = Domain.FiscalPeriodStatus.Open, params string[] permissions)
	{
		var (user, company, periodId) = await TradeHttp.SeedAsync(factory, status, permissions);
		var client = TradeHttp.Create(factory, out _);
		await Browser.SignInAsync(client, user);
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);
		return (client, company.Id, periodId);
	}

	private Task<(HttpClient Client, Guid CompanyId, Guid PeriodId)> FullAsync() =>
		SignedInAsync(Domain.FiscalPeriodStatus.Open, View, Create);

	private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
		await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

	private static void AssertNoStore(HttpResponseMessage response)
	{
		Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
		Assert.Contains("no-cache", string.Join(",", response.Headers.Pragma.Select(item => item.Name)), StringComparison.Ordinal);
	}

	// ---- gate behaviour (works with both InMemory and SQL Server: no profile rows are touched) ----

	[Fact]
	public async Task AnonymousGets401OnEveryProfileRoute()
	{
		using var client = TradeHttp.Create(factory, out _);

		Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Base, TestContext.Current.CancellationToken)).StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{Base}/versions", TestContext.Current.CancellationToken)).StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{Base}/versions/1", TestContext.Current.CancellationToken)).StatusCode);
		Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"{Base}/versions", PublishBody(), TestContext.Current.CancellationToken)).StatusCode);
	}

	[Fact]
	public async Task MissingPermissionGets403TradeForbidden()
	{
		var (client, _, _) = await SignedInAsync(Domain.FiscalPeriodStatus.Open, Create);

		var get = await client.GetAsync(Base, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
		Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(get));
		AssertNoStore(get);

		var (viewOnly, _, _) = await SignedInAsync(Domain.FiscalPeriodStatus.Open, View);
		var post = await TradeHttp.SendAsync(viewOnly, HttpMethod.Post, $"{Base}/versions", PublishBody());
		Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
		Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(post));
	}

	[Fact]
	public async Task WritesWithoutAntiforgeryTokenGet400FromTheAntiforgeryCheckNotFromValidation()
	{
		var (client, _, _) = await FullAsync();

		var post = await client.PostAsJsonAsync($"{Base}/versions", PublishBody(), TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);
	}

	[Fact]
	public async Task ANonJsonWriteBodyIsRejectedWith415BeforeTheAntiforgeryCheck()
	{
		var (client, _, _) = await FullAsync();

		using var request = new HttpRequestMessage(HttpMethod.Post, $"{Base}/versions")
		{
			Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("maxItemsPerCase", "10")]),
		};
		var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
	}

	// ---- data behaviour (SQL Server only: the profile store needs the trade schema) ----

	[Fact]
	public async Task WithoutAProfileActiveAndVersionsAndVersionDetailAnswer404()
	{
		Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

		var (client, _, _) = await FullAsync();

		var active = await client.GetAsync(Base, TestContext.Current.CancellationToken);
		var versions = await client.GetAsync($"{Base}/versions", TestContext.Current.CancellationToken);
		var version = await client.GetAsync($"{Base}/versions/1", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.NotFound, active.StatusCode);
		AssertNoStore(active);
		Assert.Equal(HttpStatusCode.NotFound, versions.StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, version.StatusCode);
	}

	[Fact]
	public async Task PublishCreatesVersionOneThenAppendsVersionTwo_AndServesBothFromTheHistory()
	{
		Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

		var (client, _, _) = await FullAsync();

		var first = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Base}/versions", PublishBody());
		Assert.Equal(HttpStatusCode.OK, first.StatusCode);
		var firstBody = await JsonAsync(first);
		Assert.Equal(1, firstBody.GetProperty("profileVersion").GetInt32());
		Assert.True(firstBody.GetProperty("isInitialVersion").GetBoolean());
		Assert.Equal(3, firstBody.GetProperty("allowedIncoterms").EnumerateArray().Count());

		var second = await TradeHttp.SendAsync(
			client, HttpMethod.Post, $"{Base}/versions",
			PublishBody(maxItemsPerCase: 20, maxCurrentProformasPerCase: 2, allowProformaSellerChange: true, incoterms: ["FCA"]));
		Assert.Equal(HttpStatusCode.OK, second.StatusCode);
		var secondBody = await JsonAsync(second);
		Assert.Equal(2, secondBody.GetProperty("profileVersion").GetInt32());
		Assert.False(secondBody.GetProperty("isInitialVersion").GetBoolean());

		var active = await JsonAsync(await client.GetAsync(Base, TestContext.Current.CancellationToken));
		Assert.Equal(2, active.GetProperty("profileVersion").GetInt32());
		Assert.Equal(20, active.GetProperty("maxItemsPerCase").GetInt32());
		Assert.True(active.GetProperty("allowProformaSellerChange").GetBoolean());
		Assert.Equal("FCA", active.GetProperty("allowedIncoterms").EnumerateArray().Single().GetString());

		var history = await JsonAsync(await client.GetAsync($"{Base}/versions", TestContext.Current.CancellationToken));
		Assert.Equal(2, history.GetProperty("versions").GetArrayLength());
		Assert.Equal(1, history.GetProperty("versions").EnumerateArray().First().GetProperty("profileVersion").GetInt32());

		var versionOne = await JsonAsync(await client.GetAsync($"{Base}/versions/1", TestContext.Current.CancellationToken));
		Assert.Equal(1, versionOne.GetProperty("profileVersion").GetInt32());
		Assert.Equal(10, versionOne.GetProperty("maxItemsPerCase").GetInt32());
		Assert.False(versionOne.GetProperty("allowProformaSellerChange").GetBoolean());
	}

	[Fact]
	public async Task PublishWithInvalidValuesGets400WithFieldKeysAndWithoutEchoingValues()
	{
		Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

		var (client, _, _) = await FullAsync();

		var invalid = new
		{
			maxItemsPerCase = 0,
			maxItemsPerProforma = 5,
			maxCurrentProformasPerCase = 1,
			maxCurrentOrderRegistrationsPerCase = 1,
			allowedIncoterms = new[] { "EXW", "NOT-A-RULE" },
		};
		var response = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Base}/versions", invalid);

		Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
		var body = await JsonAsync(response);
		var errors = body.GetProperty("errors");
		Assert.True(errors.TryGetProperty("maxItemsPerCase", out _));
		Assert.True(errors.TryGetProperty("allowedIncoterms", out _));
		var raw = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
		Assert.DoesNotContain("NOT-A-RULE", raw, StringComparison.Ordinal);
	}

	[Fact]
	public async Task ACompanyWithoutItsOwnProfileNeverSeesAnotherCompanysVersion()
	{
		Assert.SkipUnless(SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

		var (user, company, periodId) = await TradeHttp.SeedAsync(
			factory, Domain.FiscalPeriodStatus.Open, View, Create);
		var client = TradeHttp.Create(factory, out _);
		await Browser.SignInAsync(client, user);
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);

		var published = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Base}/versions", PublishBody());
		Assert.Equal(HttpStatusCode.OK, published.StatusCode);

		// A second company of the same user has no profile of its own; a row of the first company
		// must never cross the company boundary.
		var (secondCompany, secondPeriodId) = await TradeHttp.SeedCompanyForUserAsync(
			factory, user, Domain.FiscalPeriodStatus.Open, View, Create);
		await TradeHttp.SelectContextAsync(client, secondCompany.Id, secondPeriodId);

		var otherActive = await client.GetAsync(Base, TestContext.Current.CancellationToken);
		var otherVersions = await client.GetAsync($"{Base}/versions", TestContext.Current.CancellationToken);
		var otherVersion = await client.GetAsync($"{Base}/versions/1", TestContext.Current.CancellationToken);

		Assert.Equal(HttpStatusCode.NotFound, otherActive.StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, otherVersions.StatusCode);
		Assert.Equal(HttpStatusCode.NotFound, otherVersion.StatusCode);

		// Publishing in the second company starts at version 1 again: versions are per company.
		var otherPublish = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Base}/versions", PublishBody());
		Assert.Equal(HttpStatusCode.OK, otherPublish.StatusCode);
		var otherBody = await JsonAsync(otherPublish);
		Assert.Equal(1, otherBody.GetProperty("profileVersion").GetInt32());
	}

	private static bool SqlServerAvailable()
	{
		if (IntegrationDatabase.UsesSqlServer)
		{
			return true;
		}

		if (Environment.GetEnvironmentVariable("FARANOU_REQUIRE_SQLSERVER") == "1")
		{
			throw new InvalidOperationException("FARANOU_REQUIRE_SQLSERVER=1 but FARANOU_TEST_SQLSERVER is not set.");
		}

		return false;
	}
}
