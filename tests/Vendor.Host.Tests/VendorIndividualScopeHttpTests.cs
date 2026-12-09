using System.Net;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real HTTP + SQL Server coverage of the Vendor license Create/Update endpoints with individual
/// scopes (D-141 PR-2): server-owned scopeReference, stability across edits, rejection matrix,
/// cross-customer isolation, authorization, and the closed v3 issuance gate. No mocks of the code
/// under test: real Vendor host, real migrations, real cookie + antiforgery sign-in.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    private const int ScopeTestUserCeiling = 50;

    [Theory]
    [InlineData("Dedicated")]
    [InlineData("Cloud")]
    public async Task IndividualScopeCreateOverHttpGeneratesStableServerScopeReferenceWithoutCompany(string deployment)
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        await using var h = await IndividualScopeHarness.CreateAsync(baseConnection, deployment, ct);
        var customerId = await h.CreateCustomerAsync("Scope Own", ct);
        var installationId = await h.CreateInstallationAsync(customerId, ct);
        var individual = await h.CreateSubjectAsync(customerId, "individual", "Ind A", ct);

        var created = await h.CreateLicenseAsync(customerId, installationId, [h.Subject(individual, 4)], null, ct);
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var scope = Assert.Single(created.Scopes());
        Assert.True(Guid.TryParseExact(scope.GetProperty("scopeReference").GetString(), "D", out _));
        Assert.Equal(individual, scope.GetProperty("subjectReference").GetString());
        Assert.Equal("individual", scope.GetProperty("scopeKind").GetString());
        Assert.Equal(4, scope.GetProperty("maxUsers").GetInt32());
        Assert.Equal(3, created.Root.GetProperty("formatVersion").GetInt32());
        Assert.Equal(0, created.Root.GetProperty("companies").GetArrayLength());
        var reference = scope.GetProperty("scopeReference").GetString()!;

        // Persisted draft round-trips through GET by id and through the list endpoint.
        using (var get = await h.Admin.GetAsync($"/api/vendor/licenses/{created.Id:D}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            using var json = await ReadJsonAsync(get, ct);
            var stored = Assert.Single(json.RootElement.GetProperty("scopes").EnumerateArray());
            Assert.Equal(reference, stored.GetProperty("scopeReference").GetString());
            Assert.Equal(0, json.RootElement.GetProperty("companies").GetArrayLength());
            Assert.Equal(deployment, json.RootElement.GetProperty("deploymentModel").GetString(), ignoreCase: true);
        }
        using (var list = await h.Admin.GetAsync($"/api/vendor/licenses/?customerId={customerId:D}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = await ReadJsonAsync(list, ct);
            var item = Assert.Single(json.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(reference, Assert.Single(item.GetProperty("scopes").EnumerateArray())
                .GetProperty("scopeReference").GetString());
        }
        // The DB column itself carries the server-generated reference; no Company row exists in the draft.
        await using (var scopeDb = h.Factory.Services.CreateAsyncScope())
        {
            var db = scopeDb.ServiceProvider.GetRequiredService<VendorDbContext>();
            var row = await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == created.Id, ct);
            Assert.Contains(reference, row.CompanyEntitlementsDraftJson!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task IndividualScopeUpdateKeepsReferenceStableAndRejectsUnsafeScopes()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        await using var h = await IndividualScopeHarness.CreateAsync(baseConnection, "Dedicated", ct);
        var customerId = await h.CreateCustomerAsync("Scope Update Own", ct);
        var otherCustomerId = await h.CreateCustomerAsync("Scope Update Foreign", ct);
        var installationId = await h.CreateInstallationAsync(customerId, ct);
        var ind1 = await h.CreateSubjectAsync(customerId, "individual", "Ind 1", ct);
        var ind2 = await h.CreateSubjectAsync(customerId, "individual", "Ind 2", ct);
        var legal = await h.CreateSubjectAsync(customerId, "legal", "Legal 1", ct);
        var foreignInd = await h.CreateSubjectAsync(otherCustomerId, "individual", "Foreign Ind", ct);

        var created = await h.CreateLicenseAsync(customerId, installationId, [h.Subject(ind1, 4)], null, ct);
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var reference = Assert.Single(created.Scopes()).GetProperty("scopeReference").GetString()!;

        // 1) Re-draft: reference is stable while modules / maxUsers change.
        var updated = await h.UpdateLicenseAsync(created, [h.Subject(ind1, 7, modules: ["finance", "sales"])], null, ct,
            limitChangeReason: "scope limit raise");
        Assert.Equal(HttpStatusCode.OK, updated.Status);
        var scope = Assert.Single(updated.Scopes());
        Assert.Equal(reference, scope.GetProperty("scopeReference").GetString());
        Assert.Equal(7, scope.GetProperty("maxUsers").GetInt32());
        Assert.Equal(new[] { "finance", "sales" },
            scope.GetProperty("modules").EnumerateArray().Select(item => item.GetString()!).OrderBy(x => x).ToArray());

        // Explicit echo of the stored reference (as a client round-trip would send it) is also accepted.
        var echoed = await h.UpdateLicenseAsync(updated, [h.Subject(ind1, null)],
            [h.Scope(ind1, reference, 9)], ct, limitChangeReason: "scope limit raise 2");
        Assert.Equal(HttpStatusCode.OK, echoed.Status);
        Assert.Equal(reference, Assert.Single(echoed.Scopes()).GetProperty("scopeReference").GetString());
        Assert.Equal(9, Assert.Single(echoed.Scopes()).GetProperty("maxUsers").GetInt32());
        var current = echoed;

        // 2) Operator-supplied unknown reference.
        await h.AssertUpdateRejectedAsync(current, [h.Subject(ind1, null)],
            [h.Scope(ind1, Guid.NewGuid().ToString("D"), 3)], "scope_reference_unknown", ct);

        // 3) Stored reference moved to another subject.
        await h.AssertUpdateRejectedAsync(current, [h.Subject(ind1, null), h.Subject(ind2, null)],
            [h.Scope(ind2, reference, 3)], "scope_reference_unknown", ct);

        // 4) Scope on a legal subject (legal subject owns a Company instead).
        await h.AssertUpdateRejectedAsync(current, [h.Subject(legal, null, kind: "legal")],
            [h.Scope(legal, null, 3)], "invalid_v3_scope_allocation", ct,
            companies: [h.Company(legal, "Co")]);

        // 5) scopeMaxUsers / scope maxUsers above the plan ceiling.
        await h.AssertUpdateRejectedAsync(current, [h.Subject(ind1, ScopeTestUserCeiling + 1)], null,
            "limit_above_plan_ceiling", ct, field: "maxUsers");
        await h.AssertUpdateRejectedAsync(current, [h.Subject(ind1, null)],
            [h.Scope(ind1, reference, ScopeTestUserCeiling + 1)], "limit_above_plan_ceiling", ct, field: "maxUsers");
        // The ceiling itself is accepted (boundary).
        var atCeiling = await h.UpdateLicenseAsync(current, [h.Subject(ind1, ScopeTestUserCeiling)], null, ct,
            limitChangeReason: "scope limit to ceiling");
        Assert.Equal(HttpStatusCode.OK, atCeiling.Status);
        current = atCeiling;

        // 6) IDOR: a subject (or scope on a subject) of ANOTHER customer is never accepted.
        var foreignSubjectBody = await h.AssertUpdateRejectedAsync(current,
            [h.Subject(ind1, 3), h.Subject(foreignInd, 3)], null, null, ct);
        var foreignScopeBody = await h.AssertUpdateRejectedAsync(current,
            [h.Subject(ind1, null)], [h.Scope(foreignInd, null, 3)], null, ct);
        Assert.DoesNotContain("Foreign Ind", foreignSubjectBody + foreignScopeBody, StringComparison.Ordinal);
        var foreignCreate = await h.CreateLicenseAsync(customerId, installationId, [h.Subject(foreignInd, 3)], null, ct);
        Assert.Equal(HttpStatusCode.BadRequest, foreignCreate.Status);
        var foreignCreateScope = await h.CreateLicenseAsync(customerId, installationId, [h.Subject(ind2, null)],
            [h.Scope(foreignInd, null, 3)], ct);
        Assert.Equal(HttpStatusCode.BadRequest, foreignCreateScope.Status);

        // Every rejected request left the persisted draft untouched and created no extra license.
        using (var get = await h.Admin.GetAsync($"/api/vendor/licenses/{created.Id:D}", ct))
        {
            using var json = await ReadJsonAsync(get, ct);
            Assert.Equal(current.RowVersion, json.RootElement.GetProperty("rowVersion").GetString());
            var stored = Assert.Single(json.RootElement.GetProperty("scopes").EnumerateArray());
            Assert.Equal(reference, stored.GetProperty("scopeReference").GetString());
            Assert.Equal(ScopeTestUserCeiling, stored.GetProperty("maxUsers").GetInt32());
        }
        using (var list = await h.Admin.GetAsync($"/api/vendor/licenses/?customerId={customerId:D}", ct))
        {
            using var json = await ReadJsonAsync(list, ct);
            Assert.Equal(1, json.RootElement.GetProperty("totalCount").GetInt32());
        }
        using (var list = await h.Admin.GetAsync($"/api/vendor/licenses/?customerId={otherCustomerId:D}", ct))
        {
            using var json = await ReadJsonAsync(list, ct);
            Assert.Equal(0, json.RootElement.GetProperty("totalCount").GetInt32());
        }
    }

    [Fact]
    public async Task IndividualScopeFeatureDoesNotBreakLegalV3V2AndV1LicenseCreateAndUpdate()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        await using var h = await IndividualScopeHarness.CreateAsync(baseConnection, "Dedicated", ct);
        var customerId = await h.CreateCustomerAsync("Scope Regression", ct);
        var installationId = await h.CreateInstallationAsync(customerId, ct);
        var legal = await h.CreateSubjectAsync(customerId, "legal", "Legal R", ct);

        // Legal/company v3 draft: create + update, stable company reference, no scopes.
        var created = await h.CreateLicenseAsync(customerId, installationId,
            [h.Subject(legal, null, kind: "legal")], null, ct, companies: [h.Company(legal, "Main Co")]);
        Assert.Equal(HttpStatusCode.Created, created.Status);
        Assert.True(created.ScopesAbsent());
        var companyReference = Assert.Single(created.Root.GetProperty("companies").EnumerateArray())
            .GetProperty("companyReference").GetString()!;
        var updated = await h.UpdateLicenseAsync(created, [h.Subject(legal, null, kind: "legal")], null, ct,
            companies: [h.Company(legal, "Main Co renamed", companyReference)], limitChangeReason: null);
        Assert.Equal(HttpStatusCode.OK, updated.Status);
        Assert.True(updated.ScopesAbsent());
        Assert.Equal(companyReference, Assert.Single(updated.Root.GetProperty("companies").EnumerateArray())
            .GetProperty("companyReference").GetString());
        Assert.Equal("Main Co renamed", Assert.Single(updated.Root.GetProperty("companies").EnumerateArray())
            .GetProperty("descriptor").GetString());

        // v2 (company-scoped, no formatVersion) create + update.
        var v2Body = new Dictionary<string, object?>
        {
            ["customerId"] = customerId, ["productCode"] = "FARANOU-BASE", ["licenseKind"] = "perpetual",
            ["maxCompanies"] = 2, ["graceDays"] = 30, ["validFromUtc"] = DateTimeOffset.UtcNow.AddDays(-1),
            ["companies"] = new object[]
            {
                new { descriptor = "V2 Main", modules = new[] { "finance" }, maxUsers = 5 }
            }
        };
        string v2Id, v2Number, v2Row;
        using (var response = await PostWithTokenAsync(h.Admin, "/api/vendor/licenses/", v2Body, h.AdminToken, ct))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var json = await ReadJsonAsync(response, ct);
            v2Id = json.RootElement.GetProperty("id").GetGuid().ToString("D");
            v2Number = json.RootElement.GetProperty("licenseNumber").GetString()!;
            v2Row = json.RootElement.GetProperty("rowVersion").GetString()!;
            Assert.Equal(2, json.RootElement.GetProperty("formatVersion").GetInt32());
            Assert.True(!json.RootElement.TryGetProperty("scopes", out var s) || s.ValueKind == JsonValueKind.Null);
        }
        v2Body["licenseNumber"] = v2Number;
        v2Body["rowVersion"] = v2Row;
        using (var response = await SendPutAsync(h.Admin, $"/api/vendor/licenses/{v2Id}", v2Body, h.AdminToken, ct))
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"v2 update: {(int)response.StatusCode} {body}");
            Assert.DoesNotContain("\"scopes\":[", body, StringComparison.Ordinal);
        }

        // v1 (installation-level subsystems) create + update.
        var v1Body = new Dictionary<string, object?>
        {
            ["customerId"] = customerId, ["productCode"] = "FARANOU-BASE", ["licenseKind"] = "perpetual",
            ["maxCompanies"] = 1, ["subsystems"] = new[] { "finance" }, ["graceDays"] = 30,
            ["validFromUtc"] = DateTimeOffset.UtcNow.AddDays(-1)
        };
        string v1Id, v1Row;
        using (var response = await PostWithTokenAsync(h.Admin, "/api/vendor/licenses/", v1Body, h.AdminToken, ct))
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"v1 create: {(int)response.StatusCode} {body}");
            using var json = JsonDocument.Parse(body);
            v1Id = json.RootElement.GetProperty("id").GetGuid().ToString("D");
            v1Row = json.RootElement.GetProperty("rowVersion").GetString()!;
            v1Body["licenseNumber"] = json.RootElement.GetProperty("licenseNumber").GetString();
            Assert.Equal(1, json.RootElement.GetProperty("formatVersion").GetInt32());
        }
        v1Body["rowVersion"] = v1Row;
        v1Body["subsystems"] = new[] { "finance", "sales" };
        using (var response = await SendPutAsync(h.Admin, $"/api/vendor/licenses/{v1Id}", v1Body, h.AdminToken, ct))
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"v1 update: {(int)response.StatusCode} {body}");
            using var json = JsonDocument.Parse(body);
            Assert.Equal(2, json.RootElement.GetProperty("subsystems").GetArrayLength());
        }
    }

    [Fact]
    public async Task IndividualScopeV3IssuanceStaysBehindClosedEnforcementGateOverHttp()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        await using var h = await IndividualScopeHarness.CreateAsync(baseConnection, "Dedicated", ct);
        var customerId = await h.CreateCustomerAsync("Scope Gate", ct);
        var installationId = await h.CreateInstallationAsync(customerId, ct);
        var individual = await h.CreateSubjectAsync(customerId, "individual", "Ind Gate", ct);
        var created = await h.CreateLicenseAsync(customerId, installationId, [h.Subject(individual, 3)], null, ct);
        Assert.Equal(HttpStatusCode.Created, created.Status);

        var issuerName = await SeedSetupUserAsync(h.Factory, "scope-issuer-",
            [VendorPermissionCatalog.LicensesIssue, VendorPermissionCatalog.LicensesRead, VendorPermissionCatalog.ApprovalsRead]);
        var reviewerName = await SeedSetupUserAsync(h.Factory, "scope-reviewer-",
            [VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.ApprovalsReview,
             VendorPermissionCatalog.LicensesIssue, VendorPermissionCatalog.LicensesRead]);
        using var issuer = CreateSetupClient(h.Factory, "198.51.100.72");
        using var reviewer = CreateSetupClient(h.Factory, "198.51.100.73");
        var issuerToken = await SignInForSetupAsync(h.Factory, issuer, issuerName, ct);
        var reviewerToken = await SignInForSetupAsync(h.Factory, reviewer, reviewerName, ct);

        string approvalId, approvalRow;
        using (var response = await PostWithTokenAsync(issuer, $"/api/vendor/licenses/{created.Id:D}/approval-request",
                   new { action = "issue", rowVersion = created.RowVersion }, issuerToken, ct))
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            using var json = await ReadJsonAsync(response, ct);
            approvalId = json.RootElement.GetProperty("id").GetGuid().ToString("D");
            approvalRow = json.RootElement.GetProperty("rowVersion").GetString()!;
        }
        using (var response = await PostWithTokenAsync(reviewer, $"/api/vendor/approvals/{approvalId}/decision",
                   new { decision = "Approved", rowVersion = approvalRow, comment = "individual v3 must stay gated" },
                   reviewerToken, ct))
        {
            await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_enforcement_not_ready", ct);
        }

        // The failed issuance rolled back: the license is still an editable Draft, the approval still Pending.
        await using var scope = h.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var license = await db.Licenses.AsNoTracking().SingleAsync(item => item.Id == created.Id, ct);
        Assert.Equal("Draft", license.Status);
        Assert.Equal(0, license.LastIssuedSequence);
        var approval = await db.ApprovalRequests.AsNoTracking().SingleAsync(item => item.Id == Guid.Parse(approvalId), ct);
        Assert.Equal("Pending", approval.Status);
    }

    [Fact]
    public async Task IndividualScopeEndpointsRejectUnauthenticatedUnauthorizedAndForgedCallers()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        await using var h = await IndividualScopeHarness.CreateAsync(baseConnection, "Dedicated", ct);
        var customerId = await h.CreateCustomerAsync("Scope Authz", ct);
        var installationId = await h.CreateInstallationAsync(customerId, ct);
        var individual = await h.CreateSubjectAsync(customerId, "individual", "Ind Authz", ct);
        var created = await h.CreateLicenseAsync(customerId, installationId, [h.Subject(individual, 3)], null, ct);
        Assert.Equal(HttpStatusCode.Created, created.Status);

        var readerName = await SeedSetupUserAsync(h.Factory, "scope-reader-", [VendorPermissionCatalog.LicensesRead]);
        var otherName = await SeedSetupUserAsync(h.Factory, "scope-customers-only-",
            [VendorPermissionCatalog.CustomersManage, VendorPermissionCatalog.CustomersRead]);
        using var reader = CreateSetupClient(h.Factory, "198.51.100.74");
        using var other = CreateSetupClient(h.Factory, "198.51.100.75");
        using var anonymous = CreateSetupClient(h.Factory, "198.51.100.76");
        var readerToken = await SignInForSetupAsync(h.Factory, reader, readerName, ct);
        var otherToken = await SignInForSetupAsync(h.Factory, other, otherName, ct);

        var createBody = h.LicenseBody(customerId, installationId, [h.Subject(individual, 3)], null, null, null, null);
        var updateBody = h.LicenseBody(customerId, installationId, [h.Subject(individual, 9)], null, null,
            created.LicenseNumber, created.RowVersion);
        var updatePath = $"/api/vendor/licenses/{created.Id:D}";

        // Anonymous: 401 on both (no cookie).
        using (var r = await PostWithTokenAsync(anonymous, "/api/vendor/licenses/", createBody, "none", ct))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
        using (var r = await SendPutAsync(anonymous, updatePath, updateBody, "none", ct))
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);

        // Authenticated without licenses.manage: 403 (read permission or a different permission is not enough).
        foreach (var (client, token) in new[] { (reader, readerToken), (other, otherToken) })
        {
            using var rc = await PostWithTokenAsync(client, "/api/vendor/licenses/", createBody, token, ct);
            Assert.Equal(HttpStatusCode.Forbidden, rc.StatusCode);
            using var ru = await SendPutAsync(client, updatePath, updateBody, token, ct);
            Assert.Equal(HttpStatusCode.Forbidden, ru.StatusCode);
        }

        // Authorized operator but forged request (no antiforgery token): rejected, nothing mutated.
        using (var r = await PostWithTokenAsync(h.Admin, "/api/vendor/licenses/", createBody, "forged", ct))
            await AssertErrorAsync(r, HttpStatusCode.BadRequest, "invalid_antiforgery_token", ct);
        using (var r = await SendPutAsync(h.Admin, updatePath, updateBody, "forged", ct))
            await AssertErrorAsync(r, HttpStatusCode.BadRequest, "invalid_antiforgery_token", ct);

        await using var scope = h.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        Assert.Equal(1, await db.Licenses.CountAsync(item => item.CustomerId == customerId, ct));
        using var get = await h.Admin.GetAsync(updatePath, ct);
        using var json = await ReadJsonAsync(get, ct);
        Assert.Equal(3, Assert.Single(json.RootElement.GetProperty("scopes").EnumerateArray())
            .GetProperty("maxUsers").GetInt32());
    }

    [Fact]
    public async Task ScopeMaxUsersChangeRequiresReasonAndRecordsReferenceKeyedAuditCard()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        await using var h = await IndividualScopeHarness.CreateAsync(baseConnection, "Dedicated", ct);
        var customerId = await h.CreateCustomerAsync("Scope Limits", ct);
        var installationId = await h.CreateInstallationAsync(customerId, ct);
        var individual = await h.CreateSubjectAsync(customerId, "individual", "Ind L", ct);
        var created = await h.CreateLicenseAsync(customerId, installationId, [h.Subject(individual, 4)], null, ct);
        Assert.Equal(HttpStatusCode.Created, created.Status);
        var reference = Assert.Single(created.Scopes()).GetProperty("scopeReference").GetString()!;

        // Without a reason the limit change is rejected and nothing is persisted.
        var noReason = await h.AssertUpdateRejectedAsync(created, [h.Subject(individual, 6)], null,
            "limit_change_reason_required", ct, field: "limitChangeReason");
        Assert.DoesNotContain(reference, noReason, StringComparison.Ordinal);
        using (var get = await h.Admin.GetAsync($"/api/vendor/licenses/{created.Id:D}", ct))
        {
            using var json = await ReadJsonAsync(get, ct);
            Assert.Equal(4, Assert.Single(json.RootElement.GetProperty("scopes").EnumerateArray())
                .GetProperty("maxUsers").GetInt32());
        }

        // Explicit scope limit change (via scopes[]) with reason: 200 + one card with old/new values.
        var changed = await h.UpdateLicenseAsync(created, [h.Subject(individual, null)],
            [h.Scope(individual, reference, 6)], ct, limitChangeReason: "raise scope users");
        Assert.Equal(HttpStatusCode.OK, changed.Status);
        // Unchanged limit: metadata event only, no limits card.
        var same = await h.UpdateLicenseAsync(changed, [h.Subject(individual, null)],
            [h.Scope(individual, reference, 6)], ct);
        Assert.Equal(HttpStatusCode.OK, same.Status);

        await using var scope = h.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var cards = await db.AuditEvents.AsNoTracking().Where(item =>
            item.ActionCode == "vendor.license.limits-updated" && item.SubjectId == created.Id.ToString("D")).ToListAsync(ct);
        var card = Assert.Single(cards);
        Assert.Contains("\"field\":\"scopeMaxUsers\"", card.MetadataJson, StringComparison.Ordinal);
        Assert.Contains($"\"from\":\"{reference}:4\"", card.MetadataJson, StringComparison.Ordinal);
        Assert.Contains($"\"to\":\"{reference}:6\"", card.MetadataJson, StringComparison.Ordinal);
        Assert.Contains("raise scope users", card.MetadataJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScopesOnAV1OrV2DraftAreRejectedWithoutPersistingAnything()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        await using var h = await IndividualScopeHarness.CreateAsync(baseConnection, "Dedicated", ct);
        var customerId = await h.CreateCustomerAsync("Scope Legacy", ct);
        var individual = await h.CreateSubjectAsync(customerId, "individual", "Ind V", ct);
        var scopes = new[] { h.Scope(individual, null, 3) };

        // v2 create (companies, no formatVersion/subjects) with scopes.
        var v2 = new Dictionary<string, object?>
        {
            ["customerId"] = customerId, ["productCode"] = "FARANOU-BASE", ["licenseKind"] = "perpetual",
            ["maxCompanies"] = 2, ["graceDays"] = 30, ["validFromUtc"] = DateTimeOffset.UtcNow.AddDays(-1),
            ["companies"] = new object[] { new { descriptor = "V2 Main", modules = new[] { "finance" }, maxUsers = 5 } },
            ["scopes"] = scopes
        };
        using (var response = await PostWithTokenAsync(h.Admin, "/api/vendor/licenses/", v2, h.AdminToken, ct))
            await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_v3_scope_allocation", ct);

        // v1 create (subsystems) with scopes.
        var v1 = new Dictionary<string, object?>
        {
            ["customerId"] = customerId, ["productCode"] = "FARANOU-BASE", ["licenseKind"] = "perpetual",
            ["maxCompanies"] = 1, ["subsystems"] = new[] { "finance" }, ["graceDays"] = 30,
            ["validFromUtc"] = DateTimeOffset.UtcNow.AddDays(-1), ["scopes"] = scopes
        };
        using (var response = await PostWithTokenAsync(h.Admin, "/api/vendor/licenses/", v1, h.AdminToken, ct))
            await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_v3_scope_allocation", ct);
        using (var list = await h.Admin.GetAsync($"/api/vendor/licenses/?customerId={customerId:D}", ct))
        {
            using var json = await ReadJsonAsync(list, ct);
            Assert.Equal(0, json.RootElement.GetProperty("totalCount").GetInt32());
        }

        // PUT of an existing v2 license with scopes is rejected and the row stays untouched.
        v2.Remove("scopes");
        string id, number, row;
        using (var response = await PostWithTokenAsync(h.Admin, "/api/vendor/licenses/", v2, h.AdminToken, ct))
        {
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var json = await ReadJsonAsync(response, ct);
            id = json.RootElement.GetProperty("id").GetGuid().ToString("D");
            number = json.RootElement.GetProperty("licenseNumber").GetString()!;
            row = json.RootElement.GetProperty("rowVersion").GetString()!;
        }
        v2["licenseNumber"] = number; v2["rowVersion"] = row; v2["scopes"] = scopes;
        using (var response = await SendPutAsync(h.Admin, $"/api/vendor/licenses/{id}", v2, h.AdminToken, ct))
            await AssertErrorAsync(response, HttpStatusCode.BadRequest, "invalid_v3_scope_allocation", ct);
        using (var get = await h.Admin.GetAsync($"/api/vendor/licenses/{id}", ct))
        {
            using var json = await ReadJsonAsync(get, ct);
            Assert.Equal(row, json.RootElement.GetProperty("rowVersion").GetString());
            Assert.True(!json.RootElement.TryGetProperty("scopes", out var stored) || stored.ValueKind == JsonValueKind.Null);
        }
    }

    private sealed class IndividualScopeHarness : IAsyncDisposable
    {
        private static readonly DateTimeOffset ValidFrom = DateTimeOffset.UtcNow.AddDays(-1);
        private readonly string _baseConnection;
        private readonly string _databaseName;
        private readonly string _deployment;
        private int _installations;

        private IndividualScopeHarness(string baseConnection, string databaseName, string deployment,
            WebApplicationFactory<Program> factory, HttpClient admin, string adminToken)
        {
            _baseConnection = baseConnection; _databaseName = databaseName; _deployment = deployment;
            Factory = factory; Admin = admin; AdminToken = adminToken;
        }

        public WebApplicationFactory<Program> Factory { get; }
        public HttpClient Admin { get; }
        public string AdminToken { get; }
        private bool Cloud => _deployment == "Cloud";

        public static async Task<IndividualScopeHarness> CreateAsync(
            string baseConnection, string deployment, CancellationToken ct)
        {
            var databaseName = "FaranouVendorTests_IndScope_" + Guid.NewGuid().ToString("N");
            var connection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
            await CreateDatabaseAsync(baseConnection, databaseName, ct);
            WebApplicationFactory<Program>? factory = null;
            try
            {
                factory = CreateSetupFactory(connection, services =>
                    services.Configure<VendorLicensingOptions>(options => options.Plans =
                    [
                        new VendorLicensePlan
                        {
                            Code = VendorLicensePlanCodes.Standard, Label = "Standard", DefaultMaxCompanies = 1,
                            MaxCompaniesCeiling = 100, DefaultMaxUsers = 10, MaxUsersCeiling = ScopeTestUserCeiling
                        }
                    ]));
                await MigrateSetupDatabaseAsync(factory, ct);
                var name = await SeedSetupUserAsync(factory, "scope-admin-", SetupAdminPermissions);
                var admin = CreateSetupClient(factory, "198.51.100.71");
                var token = await SignInForSetupAsync(factory, admin, name, ct);
                return new IndividualScopeHarness(baseConnection, databaseName, deployment, factory, admin, token);
            }
            catch
            {
                if (factory is not null) await factory.DisposeAsync();
                await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Admin.Dispose();
            await Factory.DisposeAsync();
            await DropDatabaseAsync(_baseConnection, _databaseName, CancellationToken.None);
        }

        public async Task<Guid> CreateCustomerAsync(string name, CancellationToken ct) =>
            await CreateSubjectTestCustomerAsync(Admin, AdminToken, name, ct);

        public async Task<Guid> CreateInstallationAsync(Guid customerId, CancellationToken ct)
        {
            using var response = await PostWithTokenAsync(Admin, "/api/vendor/installations/", new
            {
                customerId, installationCode = "SCOPE-" + (++_installations) + "-" + Guid.NewGuid().ToString("N")[..8],
                name = "Scope installation", environment = "Production", deploymentType = _deployment
            }, AdminToken, ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var json = await ReadJsonAsync(response, ct);
            return json.RootElement.GetProperty("id").GetGuid();
        }

        public async Task<string> CreateSubjectAsync(Guid customerId, string kind, string descriptor, CancellationToken ct)
        {
            using var response = await PostWithTokenAsync(Admin, "/api/vendor/license-subjects/",
                new { customerId, subjectKind = kind, descriptor }, AdminToken, ct);
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            using var json = await ReadJsonAsync(response, ct);
            return json.RootElement.GetProperty("subjectReference").GetString()!;
        }

        public object Subject(string reference, int? scopeMaxUsers, string kind = "individual", string[]? modules = null)
        {
            modules ??= ["finance"];
            var accessUntil = ValidFrom.AddDays(300);
            var terms = modules.Select(code => Cloud
                ? (object)new { code, accessUntilUtc = accessUntil, accessUntilSpecified = true }
                : new { code, supportUntilUtc = ValidFrom.AddDays(365), supportUntilSpecified = true, updatesUntilSpecified = true })
                .ToArray();
            return new
            {
                subjectReference = reference, subjectKind = kind, descriptor = reference, modules,
                moduleTerms = terms, features = Array.Empty<object>(), scopeMaxUsers
            };
        }

        public object Scope(string subjectReference, string? scopeReference, int maxUsers) => new
        {
            subjectReference, scopeReference, descriptor = "scope", modules = new[] { "finance" },
            maxUsers, features = Array.Empty<object>()
        };

        public object Company(string subjectReference, string descriptor, string? companyReference = null) => new
        {
            companyReference, descriptor, modules = new[] { "finance" }, maxUsers = 5,
            features = Array.Empty<object>(), subjectReference
        };

        public Dictionary<string, object?> LicenseBody(
            Guid customerId, Guid installationId, object[] subjects, object[]? scopes, object[]? companies,
            string? licenseNumber, string? rowVersion, string? limitChangeReason = null) => new()
        {
            ["customerId"] = customerId, ["installationId"] = installationId, ["productCode"] = "FARANOU-BASE",
            ["licenseKind"] = Cloud ? "term" : "perpetual", ["maxCompanies"] = 1,
            ["validFromUtc"] = ValidFrom, ["validUntilUtc"] = Cloud ? ValidFrom.AddDays(365) : null,
            ["formatVersion"] = 3, ["companies"] = companies ?? [], ["subjects"] = subjects, ["scopes"] = scopes,
            ["licenseNumber"] = licenseNumber, ["rowVersion"] = rowVersion, ["limitChangeReason"] = limitChangeReason
        };

        public async Task<LicenseCall> CreateLicenseAsync(
            Guid customerId, Guid installationId, object[] subjects, object[]? scopes, CancellationToken ct,
            object[]? companies = null)
        {
            using var response = await PostWithTokenAsync(Admin, "/api/vendor/licenses/",
                LicenseBody(customerId, installationId, subjects, scopes, companies, null, null), AdminToken, ct);
            return await LicenseCall.ReadAsync(response, customerId, installationId, ct);
        }

        public async Task<LicenseCall> UpdateLicenseAsync(
            LicenseCall current, object[] subjects, object[]? scopes, CancellationToken ct,
            object[]? companies = null, string? limitChangeReason = null)
        {
            using var response = await SendPutAsync(Admin, $"/api/vendor/licenses/{current.Id:D}",
                LicenseBody(current.CustomerId, current.InstallationId, subjects, scopes, companies,
                    current.LicenseNumber, current.RowVersion, limitChangeReason), AdminToken, ct);
            return await LicenseCall.ReadAsync(response, current.CustomerId, current.InstallationId, ct);
        }

        /// <summary>Asserts a 400 (optionally with an exact error code/field) and returns the raw body.</summary>
        public async Task<string> AssertUpdateRejectedAsync(
            LicenseCall current, object[] subjects, object[]? scopes, string? expectedError, CancellationToken ct,
            object[]? companies = null, string? field = null)
        {
            using var response = await SendPutAsync(Admin, $"/api/vendor/licenses/{current.Id:D}",
                LicenseBody(current.CustomerId, current.InstallationId, subjects, scopes, companies,
                    current.LicenseNumber, current.RowVersion), AdminToken, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            Assert.True(response.StatusCode == HttpStatusCode.BadRequest,
                $"Expected 400 {expectedError} but got {(int)response.StatusCode}: {body}");
            using var json = JsonDocument.Parse(body);
            var error = json.RootElement.GetProperty("error").GetString();
            if (expectedError is not null) Assert.Equal(expectedError, error);
            else Assert.False(string.IsNullOrEmpty(error), body);
            if (field is not null) Assert.Equal(field, json.RootElement.GetProperty("field").GetString());
            return body;
        }
    }

    private sealed class LicenseCall : IDisposable
    {
        private readonly JsonDocument _json;
        private LicenseCall(HttpStatusCode status, JsonDocument json, Guid customerId, Guid installationId)
        {
            Status = status; _json = json; CustomerId = customerId; InstallationId = installationId;
        }

        public HttpStatusCode Status { get; }
        public Guid CustomerId { get; }
        public Guid InstallationId { get; }
        public JsonElement Root => _json.RootElement;
        public Guid Id => Root.GetProperty("id").GetGuid();
        public string LicenseNumber => Root.GetProperty("licenseNumber").GetString()!;
        public string RowVersion => Root.GetProperty("rowVersion").GetString()!;

        public static async Task<LicenseCall> ReadAsync(
            HttpResponseMessage response, Guid customerId, Guid installationId, CancellationToken ct)
        {
            var body = await response.Content.ReadAsStringAsync(ct);
            return new LicenseCall(response.StatusCode, JsonDocument.Parse(body), customerId, installationId);
        }

        public JsonElement[] Scopes() => Root.TryGetProperty("scopes", out var scopes) && scopes.ValueKind == JsonValueKind.Array
            ? scopes.EnumerateArray().ToArray()
            : [];

        public bool ScopesAbsent() => !Root.TryGetProperty("scopes", out var scopes) ||
            scopes.ValueKind == JsonValueKind.Null || scopes.GetArrayLength() == 0;

        public void Dispose() => _json.Dispose();
    }
}
