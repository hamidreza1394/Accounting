using System;
using System.Net;
using System.Net.Http;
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
}
