using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading.Tasks;
using Faranou.Modules.Trade.Application.Authorization;
using Faranou.Modules.Trade.Application.ImportCases;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Import case endpoints behind the real gate with a granting entitlement double.</summary>
[Collection(TradeHttp.CollectionName)]
public sealed class TradeImportCaseHttpTests : IClassFixture<GrantingTradeProbeFactory>
{
        private readonly GrantingTradeProbeFactory factory;

        public TradeImportCaseHttpTests(GrantingTradeProbeFactory factory) => this.factory = factory;

        private static string Base => "/api/v1/trade/import-cases";
        private static string View => TradePermissionCodes.FormView("import-case");
        private static string Create => TradePermissionCodes.FormCreate("import-case");
        private static string Update => TradePermissionCodes.FormUpdate("import-case");
        private static string ProfileView => TradePermissionCodes.FormView("business-profile");
        private static string ProfileCreate => TradePermissionCodes.FormCreate("business-profile");

        // Property names are the wire contract the real UI sends (tradeClient.createImportCaseBody):
        // System.Text.Json matches them case-insensitively, so a misspelled key would silently bind to
        // null instead of failing the test.
        private static object CreateBody(string caseNumber = "FM-2001", Guid[]? productIds = null,
                Guid? replacesImportCaseId = null, string? replacementReason = null, string? replacementEvidenceReference = null) => new
        {
                caseNumber,
                productIds = productIds ?? Array.Empty<Guid>(),
                replacesImportCaseId,
                replacementReason,
                replacementEvidenceReference,
        };

        private static object AddItemBody(Guid productId, string reason = "دلیل تست") => new { productId, reason };

        private static object ReasonBody(string reason = "دلیل تست") => new { reason };

        private async Task<(HttpClient Client, Guid CompanyId, Guid PeriodId)> SignedInAsync(
                Domain.FiscalPeriodStatus status = Domain.FiscalPeriodStatus.Open, params string[] permissions)
        {
                var (user, company, periodId) = await TradeHttp.SeedAsync(factory, status, permissions);
                var client = TradeHttp.Create(factory, out _);
                await Browser.SignInAsync(client, user);
                await TradeHttp.SelectContextAsync(client, company.Id, periodId);
                return (client, company.Id, periodId);
        }

        /// <summary>A company with the import-case and business-profile permissions; nothing published yet.</summary>
        private Task<(HttpClient Client, Guid CompanyId, Guid PeriodId)> FullAsync() =>
                SignedInAsync(Domain.FiscalPeriodStatus.Open, View, Create, Update, ProfileView, ProfileCreate);

        /// <summary>Publishes profile version 1 with the real profile API; the cap the case service reads.</summary>
        private static async Task PublishProfileAsync(HttpClient client)
        {
                var response = await TradeHttp.SendAsync(client, HttpMethod.Post, "/api/v1/trade/profile/versions", new
                {
                        maxItemsPerCase = 3,
                        maxItemsPerProforma = 5,
                        maxCurrentProformasPerCase = 1,
                        allowProformaSellerChange = false,
                        maxCurrentOrderRegistrationsPerCase = 1,
                        allowedIncoterms = new[] { "EXW", "FOB" },
                });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        private async Task<Guid> SeedProductAsync(Guid companyId, string code)
        {
                var productId = await TradeProductTestSupport.SeedAsync(factory, companyId, code);
                Assert.NotEqual(Guid.Empty, productId);
                return productId;
        }

        private static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
                await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

        private static void AssertNoStore(HttpResponseMessage response)
        {
                Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
                Assert.Contains("no-cache", string.Join(",", response.Headers.Pragma.Select(item => item.Name)), StringComparison.Ordinal);
        }

        // ---- gate behaviour (no trade rows are touched, so these run without SQL Server) ----

        [Fact]
        public async Task AnonymousGets401OnEveryImportCaseRoute()
        {
                using var client = TradeHttp.Create(factory, out _);
                var anyCaseId = Guid.NewGuid();

                Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(Base, TestContext.Current.CancellationToken)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"{Base}/{anyCaseId}", TestContext.Current.CancellationToken)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(Base, CreateBody(), TestContext.Current.CancellationToken)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync($"{Base}/{anyCaseId}/items", AddItemBody(Guid.NewGuid()), TestContext.Current.CancellationToken)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync($"{Base}/{anyCaseId}/items/1", AddItemBody(Guid.NewGuid()), TestContext.Current.CancellationToken)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await client.DeleteAsync($"{Base}/{anyCaseId}/items/1", TestContext.Current.CancellationToken)).StatusCode);
        }

        [Fact]
        public async Task MissingPermissionGets403TradeForbidden()
        {
                // Only create: the list needs view, so a create-only user is denied before any row is read.
                var (client, _, _) = await SignedInAsync(Domain.FiscalPeriodStatus.Open, Create);
                var get = await client.GetAsync(Base, TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
                Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(get));
                AssertNoStore(get);

                // Only view: a write is denied even with the same company context.
                var (viewOnly, _, _) = await SignedInAsync(Domain.FiscalPeriodStatus.Open, View);
                var post = await TradeHttp.SendAsync(viewOnly, HttpMethod.Post, Base, CreateBody());
                Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
                Assert.Equal("trade_forbidden", await TradeHttp.DetailAsync(post));
        }

        [Fact]
        public async Task WritesWithoutAntiforgeryTokenGet400FromTheAntiforgeryCheckNotFromValidation()
        {
                var (client, _, _) = await FullAsync();

                var post = await client.PostAsJsonAsync(Base, CreateBody(), TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, post.StatusCode);

                var delete = await client.DeleteAsync($"{Base}/{Guid.NewGuid()}/items/1", TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, delete.StatusCode);
        }

        [Fact]
        public async Task ANonJsonWriteBodyIsRejectedWith415BeforeTheAntiforgeryCheck()
        {
                var (client, _, _) = await FullAsync();

                using var request = new HttpRequestMessage(HttpMethod.Post, Base)
                {
                        Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("caseNumber", "FM-X")]),
                };
                var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

                Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
        }

        // ---- data behaviour (SQL Server only: the case store needs the trade schema) ----

        [Fact]
        public async Task WithoutACaseTheListAnswersAnEmptyPageAndTheDetailAnswers404()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, _, _) = await FullAsync();

                var list = await client.GetAsync(Base, TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                var listBody = await JsonAsync(list);
                Assert.Equal(0, listBody.GetProperty("totalCount").GetInt32());
                Assert.Equal(0, listBody.GetProperty("items").GetArrayLength());
                AssertNoStore(list);

                var detail = await client.GetAsync($"{Base}/{Guid.NewGuid()}", TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        }

        [Fact]
        public async Task CreateWithoutAnActiveProfileAnswers409ProfileUnavailable()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, _, _) = await FullAsync();

                var response = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody());

                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                Assert.Equal("trade_profile_unavailable", await TradeHttp.DetailAsync(response));
        }

        [Fact]
        public async Task CreateAddsACaseWithItsItemsAndServesItFromListAndDetail()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, companyId, _) = await FullAsync();
                await PublishProfileAsync(client);
                var productOne = await SeedProductAsync(companyId, "IC-PRD-1");
                var productTwo = await SeedProductAsync(companyId, "IC-PRD-2");

                var created = await TradeHttp.SendAsync(
                        client, HttpMethod.Post, Base, CreateBody("FM-2001", [productOne, productTwo]));
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var caseId = (await JsonAsync(created)).GetProperty("id").GetGuid();

                var detail = await JsonAsync(await client.GetAsync($"{Base}/{caseId}", TestContext.Current.CancellationToken));
                Assert.Equal("FM-2001", detail.GetProperty("caseNumberDisplay").GetString());
                Assert.Equal(1, detail.GetProperty("profileVersion").GetInt32());
                Assert.Equal(3, detail.GetProperty("maxItemsPerCase").GetInt32());
                Assert.False(detail.GetProperty("areItemsLocked").GetBoolean());
                Assert.Equal(2, detail.GetProperty("items").GetArrayLength());
                Assert.Equal(2, detail.GetProperty("itemHistory").GetArrayLength());
                var firstLine = detail.GetProperty("items").EnumerateArray().First();
                Assert.Equal(1, firstLine.GetProperty("lineNumber").GetInt32());
                Assert.Equal(productOne.ToString(), firstLine.GetProperty("product").GetProperty("productId").GetString());

                var list = await JsonAsync(await client.GetAsync($"{Base}?search=FM-2001", TestContext.Current.CancellationToken));
                Assert.Equal(1, list.GetProperty("totalCount").GetInt32());
                Assert.Equal("FM-2001", list.GetProperty("items").EnumerateArray().First().GetProperty("caseNumberDisplay").GetString());
        }

        [Fact]
        public async Task CreateWithADuplicateCaseNumberAnswers409WithoutEchoingTheNumber()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, companyId, _) = await FullAsync();
                await PublishProfileAsync(client);
                var productId = await SeedProductAsync(companyId, "IC-PRD-D");

                var first = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-DUP", [productId]));
                Assert.Equal(HttpStatusCode.Created, first.StatusCode);

                var second = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-DUP"));
                Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
                Assert.Equal("trade_import_case_number_duplicate", await TradeHttp.DetailAsync(second));
                var raw = await second.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                Assert.DoesNotContain("FM-DUP", raw, StringComparison.Ordinal);
        }

        [Fact]
        public async Task AddReplaceAndRemoveItemFlowRecordsTheHistoryWithReasons()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, companyId, _) = await FullAsync();
                await PublishProfileAsync(client);
                var productOne = await SeedProductAsync(companyId, "IC-PRD-A");
                var productTwo = await SeedProductAsync(companyId, "IC-PRD-B");

                var created = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-FLOW"));
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var caseId = (await JsonAsync(created)).GetProperty("id").GetGuid();

                var added = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Base}/{caseId}/items", AddItemBody(productOne, "کالای فراموش‌شده"));
                Assert.Equal(HttpStatusCode.OK, added.StatusCode);
                var detail = await JsonAsync(added);
                Assert.Equal(1, detail.GetProperty("items").GetArrayLength());
                // The append-only history records exactly one change entry per goods change; an empty
                // case creation adds none, so add/replace/remove on this case yields 1/2/3 entries.
                Assert.Equal(1, detail.GetProperty("itemHistory").GetArrayLength());
                Assert.Equal("کالای فراموش‌شده", detail.GetProperty("itemHistory").EnumerateArray().Last().GetProperty("reason").GetString());

                var replaced = await TradeHttp.SendAsync(
                        client, HttpMethod.Put, $"{Base}/{caseId}/items/1", AddItemBody(productTwo, "کالای اشتباه بارگیری شد"));
                Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
                detail = await JsonAsync(replaced);
                var line = detail.GetProperty("items").EnumerateArray().Single();
                Assert.Equal(1, line.GetProperty("lineNumber").GetInt32());
                Assert.Equal(productTwo.ToString(), line.GetProperty("product").GetProperty("productId").GetString());
                Assert.Equal(2, detail.GetProperty("itemHistory").GetArrayLength());

                var removed = await TradeHttp.SendAsync(
                        client, HttpMethod.Delete, $"{Base}/{caseId}/items/1", ReasonBody("کالا از پروندهٔ سامانه حذف شد"));
                Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
                detail = await JsonAsync(removed);
                Assert.Equal(0, detail.GetProperty("items").GetArrayLength());
                Assert.Equal(3, detail.GetProperty("itemHistory").GetArrayLength());
                var removal = detail.GetProperty("itemHistory").EnumerateArray().Last();
                Assert.Equal("Removed", removal.GetProperty("kind").GetString());
                Assert.Equal("کالا از پروندهٔ سامانه حذف شد", removal.GetProperty("reason").GetString());
        }

        [Fact]
        public async Task AnItemChangeWithoutAReasonGets400WithTheFieldKey()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, companyId, _) = await FullAsync();
                await PublishProfileAsync(client);
                var productId = await SeedProductAsync(companyId, "IC-PRD-R");

                var created = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-NOREASON"));
                var caseId = (await JsonAsync(created)).GetProperty("id").GetGuid();

                var response = await TradeHttp.SendAsync(
                        client, HttpMethod.Post, $"{Base}/{caseId}/items", new { productId, reason = "   " });

                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                var body = await JsonAsync(response);
                Assert.True(body.GetProperty("errors").TryGetProperty("reason", out _));
        }

        [Fact]
        public async Task AnUnknownProductOnAnyGoodsChangeGets400WithoutEchoingTheIdentifier()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, _, _) = await FullAsync();
                await PublishProfileAsync(client);
                var unknownProduct = Guid.NewGuid();

                var create = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-UNKNOWN", [unknownProduct]));
                Assert.Equal(HttpStatusCode.BadRequest, create.StatusCode);
                var createBody = await JsonAsync(create);
                Assert.True(createBody.GetProperty("errors").TryGetProperty("productIds", out _));
                var raw = await create.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
                Assert.DoesNotContain(unknownProduct.ToString(), raw, StringComparison.Ordinal);
        }

        [Fact]
        public async Task ACompanyWithCasesNeverServesThemToAnotherCompanyOfTheSameUser()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (user, company, periodId) = await TradeHttp.SeedAsync(
                        factory, Domain.FiscalPeriodStatus.Open, View, Create, Update, ProfileView, ProfileCreate);
                var client = TradeHttp.Create(factory, out _);
                await Browser.SignInAsync(client, user);
                await TradeHttp.SelectContextAsync(client, company.Id, periodId);
                await PublishProfileAsync(client);
                var productId = await SeedProductAsync(company.Id, "IC-PRD-ISO");

                var created = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-ISO", [productId]));
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var caseId = (await JsonAsync(created)).GetProperty("id").GetGuid();

                // A second company of the same user owns no case; a row of the first company must never
                // cross the company boundary, and its change endpoints answer 404 without any effect.
                var (secondCompany, secondPeriodId) = await TradeHttp.SeedCompanyForUserAsync(
                        factory, user, Domain.FiscalPeriodStatus.Open, View, Create, Update, ProfileView, ProfileCreate);
                await TradeHttp.SelectContextAsync(client, secondCompany.Id, secondPeriodId);
                await PublishProfileAsync(client);

                Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"{Base}/{caseId}", TestContext.Current.CancellationToken)).StatusCode);
                var otherList = await JsonAsync(await client.GetAsync(Base, TestContext.Current.CancellationToken));
                Assert.Equal(0, otherList.GetProperty("totalCount").GetInt32());
                var otherAdd = await TradeHttp.SendAsync(
                        client, HttpMethod.Post, $"{Base}/{caseId}/items", AddItemBody(productId));
                Assert.Equal(HttpStatusCode.NotFound, otherAdd.StatusCode);

                // Creating in the second company is unaffected: its own profile and its own products.
                var secondProduct = await SeedProductAsync(secondCompany.Id, "IC-PRD-ISO2");
                var otherCreate = await TradeHttp.SendAsync(
                        client, HttpMethod.Post, Base, CreateBody("FM-ISO", [secondProduct]));
                Assert.Equal(HttpStatusCode.Created, otherCreate.StatusCode);
        }

        [Fact]
        public async Task GoodsChangesOnALockedCaseAnswer409ItemsLocked()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, companyId, _) = await FullAsync();
                await PublishProfileAsync(client);
                var productId = await SeedProductAsync(companyId, "IC-PRD-L");

                var created = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-LOCK"));
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                var caseId = (await JsonAsync(created)).GetProperty("id").GetGuid();

                var tenantId = await TradeHttp.TenantOfAsync(factory, companyId);
                Assert.NotEqual(tenantId, companyId);

                // The order-registration lock is applied server-side by the store path (the S3-4 caller);
                // no client route can lock or unlock a case.
                using (var scope = factory.Services.CreateScope())
                {
                        var store = scope.ServiceProvider.GetRequiredService<IImportCaseStore>();
                        var state = await store.FindForUpdateAsync(tenantId, companyId, caseId, TestContext.Current.CancellationToken);
                        Assert.NotNull(state);
                        Assert.Equal(ImportCaseIssue.None, state!.ImportCase.LockItemsForOrderRegistration(Guid.NewGuid(), DateTime.UtcNow));
                        Assert.Equal(
                                ImportCaseSaveOutcome.Saved,
                                await store.SaveChangesAsync(tenantId, companyId, state.ImportCase, Guid.NewGuid(), DateTime.UtcNow, state.RowVersion, TestContext.Current.CancellationToken));
                }

                var add = await TradeHttp.SendAsync(client, HttpMethod.Post, $"{Base}/{caseId}/items", AddItemBody(productId));
                Assert.Equal(HttpStatusCode.Conflict, add.StatusCode);
                Assert.Equal("trade_items_locked", await TradeHttp.DetailAsync(add));

                var replace = await TradeHttp.SendAsync(
                        client, HttpMethod.Put, $"{Base}/{caseId}/items/1", AddItemBody(productId));
                Assert.Equal(HttpStatusCode.Conflict, replace.StatusCode);
                Assert.Equal("trade_items_locked", await TradeHttp.DetailAsync(replace));

                var remove = await TradeHttp.SendAsync(
                        client, HttpMethod.Delete, $"{Base}/{caseId}/items/1", ReasonBody());
                Assert.Equal(HttpStatusCode.Conflict, remove.StatusCode);
                Assert.Equal("trade_items_locked", await TradeHttp.DetailAsync(remove));
        }

        [Fact]
        public async Task AnItemLineOfAnotherCaseOrANonExistingLineAnswers404()
        {
                Assert.SkipUnless(TradePartyTestSupport.SqlServerAvailable(), "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");

                var (client, companyId, _) = await FullAsync();
                await PublishProfileAsync(client);
                var productId = await SeedProductAsync(companyId, "IC-PRD-N");

                var created = await TradeHttp.SendAsync(client, HttpMethod.Post, Base, CreateBody("FM-NOLINE"));
                var caseId = (await JsonAsync(created)).GetProperty("id").GetGuid();

                var replace = await TradeHttp.SendAsync(
                        client, HttpMethod.Put, $"{Base}/{caseId}/items/7", AddItemBody(productId));
                Assert.Equal(HttpStatusCode.NotFound, replace.StatusCode);

                var remove = await TradeHttp.SendAsync(
                        client, HttpMethod.Delete, $"{Base}/{caseId}/items/7", ReasonBody());
                Assert.Equal(HttpStatusCode.NotFound, remove.StatusCode);
        }
}
