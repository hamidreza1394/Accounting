using System;
using System.Net;
using System.Net.Http;
using System.Linq;
using Faranou.Modules.Trade.Application.Authorization;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>D-120: Core still serves a pre-backfill company without a tenant, but Trade denies it.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class TradeTenantlessCompanyHttpTests : IClassFixture<TenantlessTradeProbeFactory>
{
	private readonly TenantlessTradeProbeFactory factory;

	public TradeTenantlessCompanyHttpTests(TenantlessTradeProbeFactory factory) => this.factory = factory;

	[Theory]
	[InlineData(TradePartyTestSupport.Base, "party")]
	[InlineData(TradeProductTestSupport.Base, "product")]
	public async Task ACompanyWithoutACoreTenantIsDeniedOnEveryRoute(string path, string form)
	{
		var isParty = form == "party";
		var (user, company, periodId) = await TradeHttp.SeedAsync(factory, Domain.FiscalPeriodStatus.Open,
			isParty
				? [TradePartyTestSupport.View, TradePartyTestSupport.Create, TradePartyTestSupport.Update]
				: [TradeProductTestSupport.View, TradeProductTestSupport.Create, TradeProductTestSupport.Update]);
		await TradeHttp.RemoveTenantAsync(factory, user.Id, company.Id);
		using var client = TradeHttp.Create(factory, out _);
		await Browser.SignInAsync(client, user);
		// Membership and period are valid in Core, so only the Trade rule denies below.
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);
		var body = isParty ? TradePartyTestSupport.Body("A") : TradeProductTestSupport.Body("A");
		var id = Guid.NewGuid();

		foreach (var response in new[]
		{
			await client.GetAsync(path, TestContext.Current.CancellationToken),
			await client.GetAsync($"{path}/{id}", TestContext.Current.CancellationToken),
			await TradeHttp.SendAsync(client, HttpMethod.Post, path, body),
			await TradeHttp.SendAsync(client, HttpMethod.Put, $"{path}/{id}", body),
		})
		{
			Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
			Assert.Equal("trade_context_required", await TradeHttp.DetailAsync(response));
		}

		if (TradePartyTestSupport.SqlServerAvailable())
		{
			await TradePartyTestSupport.WithTradeAsync(factory, async database =>
			{
				Assert.False(await database.Parties.AsNoTracking().AnyAsync(item => item.CompanyId == company.Id));
				Assert.False(await database.Products.AsNoTracking().AnyAsync(item => item.CompanyId == company.Id));
			});
		}
	}

	[Fact]
	public async Task ACompanyWithoutACoreTenantIsDeniedOnEveryCompanyScopedRoute()
	{
		string[] forms = ["import-case", "business-profile", "proforma"];
		var permissions = forms.SelectMany(form => new[]
		{
			TradePermissionCodes.FormView(form), TradePermissionCodes.FormCreate(form),
			TradePermissionCodes.FormUpdate(form), TradePermissionCodes.FormApprove(form),
		}).Where(code => TradePermissionCatalog.All.Any(entry => entry.Code == code)).ToArray();
		var (user, company, periodId) = await TradeHttp.SeedAsync(factory, Domain.FiscalPeriodStatus.Open, permissions);
		await TradeHttp.RemoveTenantAsync(factory, user.Id, company.Id);
		using var client = TradeHttp.Create(factory, out _);
		await Browser.SignInAsync(client, user);
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);

		const string Cases = "/api/v1/trade/import-cases";
		const string Profile = "/api/v1/trade/profile";
		const string Proformas = "/api/v1/trade/proformas";
		var id = Guid.NewGuid();
		string[] reads =
		[
			Cases, $"{Cases}/{id}",
			Profile, $"{Profile}/versions", $"{Profile}/versions/1",
			Proformas, $"{Proformas}/{id}", $"{Proformas}/{id}/revisions", $"{Proformas}/{id}/revisions/1",
			$"{Proformas}/{id}/revisions/1/compare/2",
		];
		(HttpMethod Method, string Path)[] writes =
		[
			(HttpMethod.Post, Cases),
			(HttpMethod.Post, $"{Cases}/{id}/items"),
			(HttpMethod.Put, $"{Cases}/{id}/items/1"),
			(HttpMethod.Delete, $"{Cases}/{id}/items/1"),
			(HttpMethod.Post, $"{Profile}/versions"),
			(HttpMethod.Post, Proformas),
			(HttpMethod.Put, $"{Proformas}/{id}"),
			(HttpMethod.Post, $"{Proformas}/{id}/finalize"),
			(HttpMethod.Post, $"{Proformas}/{id}/revisions"),
			(HttpMethod.Post, $"{Proformas}/{id}/validity-changes"),
		];
		// Bodies that would be accepted as far as their shape goes, so a missing gate could store something.
		var body = new
		{
			caseNumber = "TL-1",
			productIds = Array.Empty<Guid>(),
			maxItemsPerCase = 1,
			maxItemsPerProforma = 1,
			maxCurrentProformasPerCase = 1,
			allowProformaSellerChange = false,
			maxCurrentOrderRegistrationsPerCase = 1,
			allowedIncoterms = new[] { "FOB" },
		};

		var requests = reads.Select(path => (Method: HttpMethod.Get, Path: path)).Concat(writes);
		foreach (var (method, path) in requests)
		{
			using var response = method == HttpMethod.Get
				? await client.GetAsync(path, TestContext.Current.CancellationToken)
				: await TradeHttp.SendAsync(client, method, path, body);
			Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{method} {path}: {(int)response.StatusCode}");
			Assert.Equal("trade_context_required", await TradeHttp.DetailAsync(response));
		}

		if (TradePartyTestSupport.SqlServerAvailable())
		{
			await TradePartyTestSupport.WithTradeAsync(factory, async database =>
			{
				Assert.False(await database.ImportCases.AsNoTracking().AnyAsync(item => item.CompanyId == company.Id));
				Assert.False(await database.TradeBusinessProfileVersions.AsNoTracking().AnyAsync(item => item.CompanyId == company.Id));
				Assert.False(await database.Proformas.AsNoTracking().AnyAsync(item => item.CompanyId == company.Id));
			});
		}
	}
}
