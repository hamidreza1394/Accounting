using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// HTTP security tests for the Party endpoints that complement <see cref="TradePartyHttpTests" /> in the same way
/// <see cref="TradeProductHttpSecurityTests" /> complements the Product tests: the company comes only from the
/// server-validated work context, is re-checked on every request, and nothing the client sends (query string, header
/// or body) can move a request into another company. Every test goes through the real pipeline (authentication,
/// work-context cookie, anti-forgery, <c>TradeAccessFilter</c>, handler, Trade database). Tests that touch Trade data
/// skip without SQL Server; the gate-only parts run on both providers.
/// </summary>
[Collection(TradeHttp.CollectionName)]
public sealed class TradePartyHttpSecurityTests : IClassFixture<GrantingTradeProbeFactory>
{
	private static (Guid TenantId, Guid CompanyId) Ownership(Faranou.Modules.Trade.Domain.Common.TradeEntity row) =>
		(row.TenantId, row.CompanyId);

	private const string Base = TradePartyTestSupport.Base;

	private static readonly string[] AllPartyPermissions =
		[TradePartyTestSupport.View, TradePartyTestSupport.Create, TradePartyTestSupport.Update];

	// Header names a client might try to use to pick a company; the API must ignore all of them.
	private static readonly string[] ForgeryHeaders = ["X-Company-Id", "X-Tenant-Id", "X-Tenant", "CompanyId", "TenantId"];

	// Markers of internal details that must never appear in an error response.
	private static readonly string[] InternalMarkers =
	[
		"Exception", "StackTrace", " at Server.", " at Faranou.", "Microsoft.EntityFrameworkCore", "SqlException",
		"Microsoft.Data.SqlClient", "TradeDbContext", "UX_Parties", "Faranou.Trade.", "AllowedAccessContext",
	];

	// The only fields a gate error response may contain (RFC 9457 problem document plus the ASP.NET trace id).
	private static readonly string[] AllowedProblemFields = ["type", "title", "status", "detail", "traceId"];

	private readonly GrantingTradeProbeFactory factory;

	public TradePartyHttpSecurityTests(GrantingTradeProbeFactory factory) => this.factory = factory;

	private static void RequireSql() =>
		Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

	private static object PutBody(string? rowVersion = null, Guid? forgedId = null) => new
	{
		code = "X-1",
		legalName = "x",
		roles = new[] { "Importer" },
		rowVersion = rowVersion ?? Convert.ToBase64String(new byte[8]),
		tenantId = forgedId,
		companyId = forgedId,
	};

	/// <summary>Every Party route (and the countries reference the Party form uses) with a body where needed.</summary>
	private static async Task<List<HttpResponseMessage>> HitEveryRouteAsync(HttpClient client, Guid id) =>
	[
		await client.GetAsync(Base, TestContext.Current.CancellationToken),
		await client.GetAsync($"{Base}/{id}", TestContext.Current.CancellationToken),
		await client.GetAsync("/api/v1/trade/reference/countries", TestContext.Current.CancellationToken),
		await TradeHttp.SendAsync(client, HttpMethod.Post, Base, TradePartyTestSupport.Body("SEC-1")),
		await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Base}/{id}", PutBody()),
	];

	private static async Task<string[]> ListCodesAsync(HttpResponseMessage response)
	{
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		return (await TradePartyTestSupport.JsonAsync(response)).GetProperty("items").EnumerateArray()
			.Select(item => item.GetProperty("code").GetString()!).ToArray();
	}

	private static void AssertNoInternals(string body, params Guid[] identifiers)
	{
		foreach (var marker in InternalMarkers)
		{
			Assert.DoesNotContain(marker, body, StringComparison.OrdinalIgnoreCase);
		}

		foreach (var identifier in identifiers)
		{
			Assert.DoesNotContain(identifier.ToString(), body, StringComparison.OrdinalIgnoreCase);
			Assert.DoesNotContain(identifier.ToString("N"), body, StringComparison.OrdinalIgnoreCase);
		}
	}

	/// <summary>
	/// Positive control that needs no Trade database: the capabilities probe answers 200 and lists (or does not list)
	/// the Party view permission. It proves a later denial comes from the change under test, not from a gate that
	/// always refuses.
	/// </summary>
	private static async Task AssertPartyViewCapabilityAsync(HttpClient client, bool expected)
	{
		var response = await client.GetAsync("/api/v1/trade/capabilities", TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.OK, response.StatusCode);
		var permissions = (await TradePartyTestSupport.JsonAsync(response)).GetProperty("permissions").EnumerateArray()
			.Select(item => item.GetString()).ToArray();
		Assert.Equal(expected, permissions.Contains(TradePartyTestSupport.View));
	}

	private async Task<(HttpClient Client, CookieJar Jar, SeededUser User, SeededCompany Company, Guid PeriodId)> SignedInAsync(
		params string[] permissions)
	{
		var (user, company, periodId) = await TradeHttp.SeedAsync(factory, Domain.FiscalPeriodStatus.Open, permissions);
		var client = TradeHttp.Create(factory, out var jar);
		await Browser.SignInAsync(client, user);
		await TradeHttp.SelectContextAsync(client, company.Id, periodId);
		return (client, jar, user, company, periodId);
	}

	// ---- gate behaviour: runs with both InMemory and SQL Server (no Trade data is read or written) ----

	[Fact]
	public async Task RevokedMembershipAfterSelectionClosesEveryPartyRouteWith409AndNoCompanyData()
	{
		var (client, _, user, company, _) = await SignedInAsync(AllPartyPermissions);
		await AssertPartyViewCapabilityAsync(client, expected: true);

		await factory.WithDatabaseAsync(async database =>
		{
			var membership = await database.UserCompanyMemberships.SingleAsync(item => item.UserId == user.Id);
			membership.IsActive = false;
			await database.SaveChangesAsync();
		});

		foreach (var response in await HitEveryRouteAsync(client, Guid.NewGuid()))
		{
			Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
			var body = await TradePartyTestSupport.BodyAsync(response);
			Assert.Equal("trade_context_required", JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString());
			AssertNoInternals(body, company.Id, user.Id);
			TradePartyTestSupport.AssertNoStore(response);
		}
	}

	[Fact]
	public async Task TamperedWorkContextCookieClosesEveryPartyRouteWith409()
	{
		var (client, jar, user, company, _) = await SignedInAsync(AllPartyPermissions);
		await AssertPartyViewCapabilityAsync(client, expected: true);

		const string ContextCookie = Infrastructure.Tenancy.WorkContextCookie.CookieName;
		var original = jar.Cookies[ContextCookie];
		jar.Cookies[ContextCookie] = original[..^4] + (original.EndsWith("AAAA", StringComparison.Ordinal) ? "BBBB" : "AAAA");

		foreach (var response in await HitEveryRouteAsync(client, Guid.NewGuid()))
		{
			Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
			var body = await TradePartyTestSupport.BodyAsync(response);
			Assert.Equal("trade_context_required", JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString());
			AssertNoInternals(body, company.Id, user.Id);
		}
	}

	[Fact]
	public async Task PermissionsComeFromTheSelectedCompanyNotFromAnyOtherMembership()
	{
		// Full Party permissions in company A; an active membership in company B whose role has none.
		var (client, _, user, companyA, periodA) = await SignedInAsync(AllPartyPermissions);
		await AssertPartyViewCapabilityAsync(client, expected: true);
		var (companyB, periodB) = await TradeHttp.SeedCompanyForUserAsync(factory, user);
		await TradeHttp.SelectContextAsync(client, companyB.Id, periodB);
		await AssertPartyViewCapabilityAsync(client, expected: false);

		foreach (var response in await HitEveryRouteAsync(client, Guid.NewGuid()))
		{
			Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
			var body = await TradePartyTestSupport.BodyAsync(response);
			Assert.Equal("trade_forbidden", JsonDocument.Parse(body).RootElement.GetProperty("detail").GetString());
			AssertNoInternals(body, companyA.Id, companyB.Id, user.Id);
		}

		// Back in company A the same session is allowed again: the decision follows the selected company.
		await TradeHttp.SelectContextAsync(client, companyA.Id, periodA);
		await AssertPartyViewCapabilityAsync(client, expected: true);
		if (TradePartyTestSupport.SqlServerAvailable())
		{
			Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Base, TestContext.Current.CancellationToken)).StatusCode);
		}
	}

	[Fact]
	public async Task SelectingACompanyWithoutMembershipIsRefusedAndKeepsThePartyRoutesOnTheOwnCompany()
	{
		// The context endpoint itself is covered in WorkContextHttpTests; this test pins its effect on Party routes.
		var (client, _, _, company, _) = await SignedInAsync(AllPartyPermissions);
		var (_, foreignCompany, foreignPeriod) = await TradeHttp.SeedAsync(
			factory, Domain.FiscalPeriodStatus.Open, AllPartyPermissions);

		var select = await TradeHttp.SendAsync(client, HttpMethod.Post, "/api/v1/context",
			new { companyId = foreignCompany.Id, fiscalPeriodId = foreignPeriod });
		Assert.Equal(HttpStatusCode.NotFound, select.StatusCode);
		AssertNoInternals(await TradePartyTestSupport.BodyAsync(select), foreignCompany.Id, foreignPeriod);

		var context = await client.GetFromJsonAsync<JsonElement>("/api/v1/context", TestContext.Current.CancellationToken);
		Assert.Equal(company.Id.ToString(), context.GetProperty("current").GetProperty("company").GetProperty("id").GetString());
		await AssertPartyViewCapabilityAsync(client, expected: true);

		if (TradePartyTestSupport.SqlServerAvailable())
		{
			var foreignParty = await TradePartyTestSupport.SeedPartyAsync(factory, foreignCompany.Id, "FOREIGN-SEL");
			await TradePartyTestSupport.SeedPartyAsync(factory, company.Id, "OWN-SEL");
			Assert.Equal(["OWN-SEL"], await ListCodesAsync(await client.GetAsync(Base, TestContext.Current.CancellationToken)));
			Assert.Equal(HttpStatusCode.NotFound,
				(await client.GetAsync($"{Base}/{foreignParty}", TestContext.Current.CancellationToken)).StatusCode);
		}
	}

	[Fact]
	public async Task GateErrorResponsesExposeOnlyAMachineCodeAndNoInternalDetails()
	{
		// Each response with the machine code it must carry (null = no "detail" field) and identifiers it must not echo.
		var responses = new List<(HttpResponseMessage Response, string? Code, Guid[] Secrets)>();

		using (var anonymous = TradeHttp.Create(factory, out _))
		{
			var unauthorized = await anonymous.GetAsync($"{Base}/{Guid.NewGuid()}", TestContext.Current.CancellationToken);
			Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
			responses.Add((unauthorized, null, []));
		}

		var (viewOnly, _, viewUser, viewCompany, _) = await SignedInAsync(TradePartyTestSupport.View);
		var forbidden = await TradeHttp.SendAsync(viewOnly, HttpMethod.Post, Base, TradePartyTestSupport.Body("LEAK-1"));
		Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
		responses.Add((forbidden, "trade_forbidden", [viewCompany.Id, viewUser.Id]));

		var (full, _, fullUser, fullCompany, _) = await SignedInAsync(AllPartyPermissions);
		using var plain = new HttpRequestMessage(HttpMethod.Post, Base)
		{
			Content = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain"),
		};
		var unsupported = await full.SendAsync(plain, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.UnsupportedMediaType, unsupported.StatusCode);
		responses.Add((unsupported, "trade_unsupported_media_type", [fullCompany.Id, fullUser.Id]));

		var noToken = await full.PostAsJsonAsync(Base, TradePartyTestSupport.Body("LEAK-2"), TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
		responses.Add((noToken, null, [fullCompany.Id, fullUser.Id]));

		using var noContext = TradeHttp.Create(factory, out _);
		var (contextUser, contextCompany, _) = await TradeHttp.SeedAsync(factory, Domain.FiscalPeriodStatus.Open, AllPartyPermissions);
		await Browser.SignInAsync(noContext, contextUser);
		var contextRequired = await noContext.GetAsync(Base, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.Conflict, contextRequired.StatusCode);
		responses.Add((contextRequired, "trade_context_required", [contextCompany.Id, contextUser.Id]));

		foreach (var (response, code, secrets) in responses)
		{
			var body = await TradePartyTestSupport.BodyAsync(response);
			AssertNoInternals(body, secrets);
			if (body.Length == 0)
			{
				Assert.Null(code);
				continue;
			}

			// Allow-list, not only a blacklist: a gate error is a problem document with these fields and nothing else
			// (no "errors", "exception", "debug" or similar), and "detail" is exactly the fixed machine code.
			var json = JsonDocument.Parse(body).RootElement;
			Assert.All(json.EnumerateObject(), property => Assert.Contains(property.Name, AllowedProblemFields));
			Assert.Equal((int)response.StatusCode, json.GetProperty("status").GetInt32());
			if (code is null)
			{
				Assert.False(json.TryGetProperty("detail", out _));
			}
			else
			{
				Assert.Equal(code, json.GetProperty("detail").GetString());
			}
		}
	}

	[Fact]
	public async Task NonGuidIdentifiersMatchNoPartyRoute()
	{
		// Documents the {id:guid} route constraint: an injected or traversal segment matches no endpoint, so no
		// handler or lookup runs. Foreign and missing GUIDs are covered by TradePartyHttpTests.
		var (client, _, _, _, _) = await SignedInAsync(AllPartyPermissions);

		foreach (var bad in new[] { "not-a-guid", "1", "%27%20OR%201%3D1--", "..%2F..%2Fadmin" })
		{
			Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Base}/{bad}", TestContext.Current.CancellationToken)).StatusCode);
			Assert.Equal(HttpStatusCode.NotFound, (await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Base}/{bad}", PutBody())).StatusCode);
		}
	}

	// ---- SQL Server behaviour ----

	[Fact]
	public async Task OneUserInTwoCompaniesSeesAndChangesOnlyTheSelectedCompanysParties()
	{
		RequireSql();
		var (client, _, user, companyA, periodA) = await SignedInAsync(AllPartyPermissions);
		var (companyB, periodB) = await TradeHttp.SeedCompanyForUserAsync(
			factory, user, Domain.FiscalPeriodStatus.Open, AllPartyPermissions);

		var created = await TradeHttp.SendAsync(client, HttpMethod.Post, Base,
			TradePartyTestSupport.Body("SHARED-1", legalName: "Made in A"));
		Assert.Equal(HttpStatusCode.Created, created.StatusCode);
		var partyA = await TradePartyTestSupport.JsonAsync(created);
		var idA = partyA.GetProperty("id").GetGuid();

		await TradeHttp.SelectContextAsync(client, companyB.Id, periodB);

		Assert.Empty(await ListCodesAsync(await client.GetAsync(Base, TestContext.Current.CancellationToken)));
		Assert.Empty(await ListCodesAsync(await client.GetAsync($"{Base}?search=SHARED", TestContext.Current.CancellationToken)));
		var hijack = new
		{
			code = "SHARED-1",
			legalName = "Changed from B",
			roles = new[] { "Importer" },
			rowVersion = partyA.GetProperty("rowVersion").GetString(),
			tenantId = companyA.Id,
			companyId = companyA.Id,
		};
		foreach (var response in new[]
		{
			await client.GetAsync($"{Base}/{idA}", TestContext.Current.CancellationToken),
			await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Base}/{idA}", hijack),
		})
		{
			Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
			Assert.Equal(string.Empty, await TradePartyTestSupport.BodyAsync(response));
		}

		// The same code is free in B (codes are unique per company), and the new row belongs to B.
		var inB = await TradeHttp.SendAsync(client, HttpMethod.Post, Base,
			TradePartyTestSupport.Body("SHARED-1", legalName: "Made in B"));
		Assert.Equal(HttpStatusCode.Created, inB.StatusCode);
		var idB = (await TradePartyTestSupport.JsonAsync(inB)).GetProperty("id").GetGuid();

		await TradeHttp.SelectContextAsync(client, companyA.Id, periodA);
		Assert.Equal(["SHARED-1"], await ListCodesAsync(await client.GetAsync(Base, TestContext.Current.CancellationToken)));
		Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Base}/{idB}", TestContext.Current.CancellationToken)).StatusCode);
		var backInA = await TradePartyTestSupport.JsonAsync(await client.GetAsync($"{Base}/{idA}", TestContext.Current.CancellationToken));
		Assert.Equal("Made in A", backInA.GetProperty("legalName").GetString());

		await TradePartyTestSupport.WithTradeAsync(factory, async database =>
		{
			var rows = await database.Parties.AsNoTracking().Where(item => item.Id == idA || item.Id == idB).ToListAsync();
			Assert.Equal(await TradeHttp.OwnerOfAsync(factory, companyA.Id), Ownership(rows.Single(item => item.Id == idA)));
			Assert.Equal("Made in A", rows.Single(item => item.Id == idA).LegalName);
			Assert.Equal(await TradeHttp.OwnerOfAsync(factory, companyB.Id), Ownership(rows.Single(item => item.Id == idB)));
		});
	}

	[Fact]
	public async Task ForgedCompanyOrTenantIdentifiersInQueryHeadersOrBodyAreIgnored()
	{
		RequireSql();
		var (client, _, _, company, _) = await SignedInAsync(AllPartyPermissions);
		var foreignCompany = await TradeHttp.AddTenantCompanyAsync(factory, TestData.Unique("forged-"));
		var foreign = await TradePartyTestSupport.SeedPartyAsync(factory, foreignCompany.Id, "FORGED-F");
		var own = await TradePartyTestSupport.SeedPartyAsync(factory, company.Id, "FORGED-O");
		var foreignUpdatedBefore = await UpdatedAtAsync(foreign);
		var forged = foreignCompany.Id;
		var forgedTenant = await TradeHttp.TenantOfAsync(factory, foreignCompany.Id);
		var query = $"tenantId={forgedTenant}&companyId={forged}&TenantId={forgedTenant}&CompanyId={forged}";

		HttpRequestMessage WithForgedHeaders(HttpMethod method, string path)
		{
			var request = new HttpRequestMessage(method, path);
			foreach (var header in ForgeryHeaders)
			{
				request.Headers.TryAddWithoutValidation(header, forged.ToString());
			}

			return request;
		}

		// Reads: the query string and headers never widen or move the company scope.
		Assert.Equal(["FORGED-O"], await ListCodesAsync(await client.GetAsync($"{Base}?{query}", TestContext.Current.CancellationToken)));
		using (var listRequest = WithForgedHeaders(HttpMethod.Get, $"{Base}?{query}"))
		{
			Assert.Equal(["FORGED-O"], await ListCodesAsync(await client.SendAsync(listRequest, TestContext.Current.CancellationToken)));
		}

		using (var detailRequest = WithForgedHeaders(HttpMethod.Get, $"{Base}/{foreign}?{query}"))
		{
			var detail = await client.SendAsync(detailRequest, TestContext.Current.CancellationToken);
			Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
			Assert.Equal(string.Empty, await TradePartyTestSupport.BodyAsync(detail));
		}

		// Create: tenantId/companyId in the body, query and headers are ignored; the row belongs to the own company.
		var token = await client.GetFromJsonAsync<JsonElement>("/api/v1/antiforgery/token", TestContext.Current.CancellationToken);
		using var create = WithForgedHeaders(HttpMethod.Post, $"{Base}?{query}");
		create.Headers.Add(token.GetProperty("headerName").GetString()!, token.GetProperty("requestToken").GetString());
		create.Content = JsonContent.Create(new
		{
			code = "FORGED-N",
			legalName = "New",
			roles = new[] { "Importer" },
			tenantId = forgedTenant,
			companyId = forged,
			ownerCompanyId = forged,
		});
		var created = await client.SendAsync(create, TestContext.Current.CancellationToken);
		Assert.Equal(HttpStatusCode.Created, created.StatusCode);
		var createdBody = await TradePartyTestSupport.BodyAsync(created);
		Assert.DoesNotContain(forged.ToString(), createdBody, StringComparison.OrdinalIgnoreCase);
		Assert.DoesNotContain(company.Id.ToString(), createdBody, StringComparison.OrdinalIgnoreCase);
		var createdId = JsonDocument.Parse(createdBody).RootElement.GetProperty("id").GetGuid();

		// Update: the own row stays in the own company; the foreign row cannot be reached even with forged scope.
		var ownDetail = await TradePartyTestSupport.JsonAsync(await client.GetAsync($"{Base}/{own}", TestContext.Current.CancellationToken));
		var updated = await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Base}/{own}?{query}", new
		{
			code = "FORGED-O",
			legalName = "Renamed",
			roles = new[] { "Importer" },
			rowVersion = ownDetail.GetProperty("rowVersion").GetString(),
			tenantId = forgedTenant,
			companyId = forged,
		});
		Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
		// The foreign row's real RowVersion is sent, so a 404 can only come from the company scope, never from a
		// concurrency check that happened to run first.
		byte[] foreignRowVersion = [];
		await TradePartyTestSupport.WithTradeAsync(factory, async database =>
			foreignRowVersion = (await database.Parties.AsNoTracking().SingleAsync(item => item.Id == foreign)).RowVersion);
		var foreignPut = await TradeHttp.SendAsync(client, HttpMethod.Put, $"{Base}/{foreign}?{query}",
			PutBody(Convert.ToBase64String(foreignRowVersion), forged));
		Assert.Equal(HttpStatusCode.NotFound, foreignPut.StatusCode);

		await TradePartyTestSupport.WithTradeAsync(factory, async database =>
		{
			var rows = await database.Parties.AsNoTracking()
				.Where(item => item.Id == own || item.Id == foreign || item.Id == createdId).ToListAsync();
			Assert.Equal(await TradeHttp.OwnerOfAsync(factory, company.Id), Ownership(rows.Single(item => item.Id == createdId)));
			Assert.Equal(await TradeHttp.OwnerOfAsync(factory, company.Id), Ownership(rows.Single(item => item.Id == own)));
			Assert.Equal("Renamed", rows.Single(item => item.Id == own).LegalName);
			var foreignRow = rows.Single(item => item.Id == foreign);
			Assert.Equal((forgedTenant, forged), Ownership(foreignRow));
			Assert.Equal("FORGED-F", foreignRow.Code);
			Assert.Equal("Seeded", foreignRow.LegalName);
			Assert.Equal(foreignUpdatedBefore, foreignRow.UpdatedAtUtc);
		});
	}

	[Fact]
	public async Task PermissionRemovedFromTheRoleAfterSelectionIsEnforcedOnTheNextRequest()
	{
		RequireSql();
		var (client, _, _, company, _) = await SignedInAsync(AllPartyPermissions);
		var id = await TradePartyTestSupport.SeedPartyAsync(factory, company.Id, "REVOKE-1");
		var updatedBefore = await UpdatedAtAsync(id);
		Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"{Base}/{id}", TestContext.Current.CancellationToken)).StatusCode);

		await factory.WithDatabaseAsync(async database =>
		{
			var viewPermission = await database.PermissionDefinitions.SingleAsync(item => item.Code == TradePartyTestSupport.View);
			var grants = await database.CompanyRolePermissions
				.Where(item => item.RoleId == company.RoleId && item.PermissionId == viewPermission.Id)
				.ToListAsync();
			database.CompanyRolePermissions.RemoveRange(grants);
			await database.SaveChangesAsync();
		});

		// Without view, every route is refused, including create and update (they also need view).
		foreach (var response in await HitEveryRouteAsync(client, id))
		{
			Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
			Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(response));
		}

		await TradePartyTestSupport.WithTradeAsync(factory, async database =>
		{
			Assert.False(await database.Parties.AsNoTracking().AnyAsync(item => item.CompanyId == company.Id && item.Code == "SEC-1"));
			Assert.Equal(updatedBefore, (await database.Parties.AsNoTracking().SingleAsync(item => item.Id == id)).UpdatedAtUtc);
		});
	}

	private async Task<DateTime?> UpdatedAtAsync(Guid id)
	{
		DateTime? value = null;
		await TradePartyTestSupport.WithTradeAsync(factory, async database =>
			value = (await database.Parties.AsNoTracking().SingleAsync(item => item.Id == id)).UpdatedAtUtc);
		return value;
	}
}
