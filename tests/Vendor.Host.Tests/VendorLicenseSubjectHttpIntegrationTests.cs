using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Real HTTP + SQL coverage for the Subject collection. Vendor administrators are global control-plane
/// operators (not tenant users): customerId is an explicit list filter/body owner, never a hidden
/// identity claim. The collection intentionally exposes only GET and POST; unsupported detail
/// update/delete routes must not mutate or disclose a foreign Subject.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    [Fact]
    public async Task LicenseSubjectHttpCollectionEnforcesPermissionsAntiforgeryPaginationAndCustomerFilters()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorSubjectHttp_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, configureServices: null);
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminName = await SeedSetupUserAsync(factory, "subject-admin-", SetupAdminPermissions);
            var readerName = await SeedSetupUserAsync(factory, "subject-reader-", [VendorPermissionCatalog.LicensesRead]);
            var managerName = await SeedSetupUserAsync(factory, "subject-manager-", [VendorPermissionCatalog.LicensesManage]);
            using var admin = CreateSetupClient(factory, "198.51.100.41");
            using var reader = CreateSetupClient(factory, "198.51.100.42");
            using var manager = CreateSetupClient(factory, "198.51.100.43");
            var adminToken = await SignInForSetupAsync(factory, admin, adminName, ct);
            var readerToken = await SignInForSetupAsync(factory, reader, readerName, ct);
            var managerToken = await SignInForSetupAsync(factory, manager, managerName, ct);

            var ownCustomerId = await CreateSubjectTestCustomerAsync(admin, adminToken, "Subject Own", ct);
            var foreignCustomerId = await CreateSubjectTestCustomerAsync(admin, adminToken, "Subject Foreign", ct);
            var createdAt = DateTimeOffset.UtcNow.AddMinutes(-10);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                for (var index = 0; index < 105; index++)
                    db.LicenseSubjects.Add(SeedHttpSubject(ownCustomerId, $"http-own-{index:D4}", createdAt.AddSeconds(index)));
                for (var index = 0; index < 3; index++)
                    db.LicenseSubjects.Add(SeedHttpSubject(foreignCustomerId, $"http-foreign-{index:D4}", createdAt.AddSeconds(index)));
                await db.SaveChangesAsync(ct);
            }

            // GET requires read, POST requires manage; possessing one never implies the other.
            using (var denied = await reader.PostAsJsonAsync("/api/vendor/license-subjects/",
                       new { customerId = ownCustomerId, subjectKind = "individual", descriptor = "denied" }, ct))
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using (var deniedRead = await manager.GetAsync($"/api/vendor/license-subjects/?customerId={ownCustomerId:D}", ct))
                Assert.Equal(HttpStatusCode.Forbidden, deniedRead.StatusCode);
            using (var anonymous = CreateSetupClient(factory, "198.51.100.44"))
            {
                using var deniedAnonymous = await anonymous.GetAsync("/api/vendor/license-subjects/", ct);
                Assert.Equal(HttpStatusCode.Unauthorized, deniedAnonymous.StatusCode);
            }

            // Cookie authentication is real here: a signed-in mutation without antiforgery fails.
            using (var noCsrf = await reader.PostAsJsonAsync("/api/vendor/license-subjects/",
                       new { customerId = ownCustomerId, subjectKind = "individual", descriptor = "no csrf" }, ct))
                Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
            using (var noCsrfManager = await manager.PostAsJsonAsync("/api/vendor/license-subjects/",
                       new { customerId = ownCustomerId, subjectKind = "individual", descriptor = "no csrf" }, ct))
                await AssertErrorAsync(noCsrfManager, HttpStatusCode.BadRequest, "invalid_antiforgery_token", ct);

            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}&page=1&pageSize=100",
                ownCustomerId, 105, 100, 2, ct);
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}&page=2&pageSize=100",
                ownCustomerId, 105, 5, 2, ct);
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}&page=3&pageSize=100",
                ownCustomerId, 105, 0, 2, ct);
            // Bounds are normalized before SQL Skip/Take, not after an unbounded query.
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}&page=0&pageSize=1000",
                ownCustomerId, 105, 100, 2, ct);
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}&page=2147483647&pageSize=100",
                ownCustomerId, 105, 0, 2, ct);
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}&page=1&pageSize=0",
                ownCustomerId, 105, 25, 5, ct);
            // The next page/customer filter never leaks the other customer's rows.
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={foreignCustomerId:D}&page=1&pageSize=100",
                foreignCustomerId, 3, 3, 1, ct);

            using (var invalid = await reader.GetAsync("/api/vendor/license-subjects/?customerId=not-a-guid", ct))
            {
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
                Assert.DoesNotContain("http-own", await invalid.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
            }
            using (var unknown = await reader.GetAsync($"/api/vendor/license-subjects/?customerId={Guid.NewGuid():D}", ct))
            {
                Assert.Equal(HttpStatusCode.OK, unknown.StatusCode);
                using var json = await ReadJsonAsync(unknown, ct);
                Assert.Equal(0, json.RootElement.GetProperty("totalCount").GetInt32());
                Assert.Empty(json.RootElement.GetProperty("items").EnumerateArray());
            }

            // A URL filter cannot override the body owner. The global Vendor operator is allowed
            // to create for either customer, but the persisted/returned owner must be unambiguous.
            Guid createdId;
            using (var created = await PostWithTokenAsync(manager,
                       $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}",
                       new { customerId = foreignCustomerId, subjectKind = LicenseSubjectKinds.Legal, descriptor = "Body owned" },
                       managerToken, ct))
            {
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                using var json = await ReadJsonAsync(created, ct);
                createdId = json.RootElement.GetProperty("id").GetGuid();
                Assert.Equal(foreignCustomerId, json.RootElement.GetProperty("customerId").GetGuid());
                Assert.Equal("Body owned", json.RootElement.GetProperty("descriptor").GetString());
            }
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={ownCustomerId:D}&page=2&pageSize=100",
                ownCustomerId, 105, 5, 2, ct);
            await AssertSubjectPageAsync(reader, $"/api/vendor/license-subjects/?customerId={foreignCustomerId:D}&page=1&pageSize=100",
                foreignCustomerId, 4, 4, 1, ct);

            // No detail mutation route exists. Foreign update/delete attempts fail without
            // disclosing the row or changing it; collection method tampering is also rejected.
            using (var foreignDetail = await reader.GetAsync($"/api/vendor/license-subjects/{createdId:D}", ct))
            {
                Assert.Equal(HttpStatusCode.NotFound, foreignDetail.StatusCode);
                Assert.DoesNotContain("Body owned", await foreignDetail.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
            }
            foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete })
            {
                using var request = new HttpRequestMessage(method, $"/api/vendor/license-subjects/{createdId:D}")
                {
                    Content = JsonContent.Create(new { customerId = ownCustomerId, descriptor = "tampered" })
                };
                request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", managerToken);
                using var denied = await manager.SendAsync(request, ct);
                Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
                Assert.DoesNotContain("Body owned", await denied.Content.ReadAsStringAsync(ct), StringComparison.Ordinal);
            }
            foreach (var method in new[] { HttpMethod.Put, HttpMethod.Delete })
            {
                using var request = new HttpRequestMessage(method, "/api/vendor/license-subjects/")
                {
                    Content = JsonContent.Create(new { customerId = foreignCustomerId })
                };
                request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", managerToken);
                using var denied = await manager.SendAsync(request, ct);
                Assert.Equal(HttpStatusCode.MethodNotAllowed, denied.StatusCode);
            }
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var stored = await db.LicenseSubjects.AsNoTracking().SingleAsync(item => item.Id == createdId, ct);
                Assert.Equal(foreignCustomerId, stored.CustomerId);
                Assert.Equal("Body owned", stored.Descriptor);
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    [Fact]
    public async Task ApprovalListSuppliesAmendmentSnapshotOnlyToResourceAuthorizedReviewersWithoutRequiringLicenseRead()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorApprovalPreviewHttp_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, configureServices: null);
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminName = await SeedSetupUserAsync(factory, "preview-admin-", SetupAdminPermissions);
            var readOnlyName = await SeedSetupUserAsync(factory, "preview-read-only-", [VendorPermissionCatalog.ApprovalsRead]);
            var reviewerWithoutIssueName = await SeedSetupUserAsync(factory, "preview-reviewer-no-issue-",
                [VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.ApprovalsReview]);
            var issueWithoutReviewName = await SeedSetupUserAsync(factory, "preview-issue-no-review-",
                [VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.LicensesIssue]);
            var reviewerName = await SeedSetupUserAsync(factory, "preview-reviewer-",
                [VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.ApprovalsReview, VendorPermissionCatalog.LicensesIssue]);
            using var admin = CreateSetupClient(factory, "198.51.100.51");
            using var readOnly = CreateSetupClient(factory, "198.51.100.52");
            using var reviewerWithoutIssue = CreateSetupClient(factory, "198.51.100.53");
            using var issueWithoutReview = CreateSetupClient(factory, "198.51.100.54");
            using var reviewer = CreateSetupClient(factory, "198.51.100.55");
            var adminToken = await SignInForSetupAsync(factory, admin, adminName, ct);
            var readOnlyToken = await SignInForSetupAsync(factory, readOnly, readOnlyName, ct);
            var reviewerWithoutIssueToken = await SignInForSetupAsync(factory, reviewerWithoutIssue, reviewerWithoutIssueName, ct);
            var issueWithoutReviewToken = await SignInForSetupAsync(factory, issueWithoutReview, issueWithoutReviewName, ct);
            var reviewerToken = await SignInForSetupAsync(factory, reviewer, reviewerName, ct);
            var customerId = await CreateSubjectTestCustomerAsync(admin, adminToken, "Preview Customer", ct);
            var otherCustomerId = await CreateSubjectTestCustomerAsync(admin, adminToken, "Other Customer", ct);
            const string snapshot = """
                {"deploymentModel":"dedicated","maxCompanies":2,"validUntilUtc":null,
                 "draft":{"formatVersion":3,"subjects":[{"subjectReference":"subject-1","subjectKind":"individual",
                 "descriptor":"Individual","modules":[],"moduleTerms":[],"features":[]}],"companies":[]}}
                """;
            var now = DateTimeOffset.UtcNow;
            var validApprovalId = Guid.NewGuid();
            var missingScopeApprovalId = Guid.NewGuid();
            var crossCustomerApprovalId = Guid.NewGuid();
            var crossInstallationApprovalId = Guid.NewGuid();
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var installation = new VendorInstallation
                {
                    Id = Guid.NewGuid(), CustomerId = customerId, InstallationCode = "PREVIEW-INS",
                    Name = "Preview", Environment = "Production", Status = "Active", DeploymentType = "Dedicated", CreatedAtUtc = now
                };
                var otherInstallation = new VendorInstallation
                {
                    Id = Guid.NewGuid(), CustomerId = otherCustomerId, InstallationCode = "OTHER-INS",
                    Name = "Other", Environment = "Production", Status = "Active", DeploymentType = "Dedicated", CreatedAtUtc = now
                };
                var order = new VendorSalesOrder
                {
                    Id = Guid.NewGuid(), CustomerId = customerId, OrderNumber = "PREVIEW-SO",
                    TotalAmount = 400m, CurrencyCode = "EUR", CreatedAtUtc = now
                };
                var validLicense = SeedLicense(customerId, installation.Id, "PREVIEW-VALID", LicensePayload.KindPerpetual, null);
                var missingScopeLicense = new VendorLicense
                {
                    Id = Guid.NewGuid(), CustomerId = customerId, LicenseNumber = "PREVIEW-NO-SCOPE",
                    ProductCode = "FARANOU-BASE", Status = "Issued", LicenseKind = LicensePayload.KindPerpetual,
                    MaxCompanies = 1, LastIssuedSequence = 1, ValidFromUtc = now.AddDays(-1), CreatedAtUtc = now
                };
                var crossCustomerLicense = SeedLicense(otherCustomerId, otherInstallation.Id, "PREVIEW-CROSS-CUSTOMER", LicensePayload.KindPerpetual, null);
                var crossInstallationLicense = SeedLicense(customerId, otherInstallation.Id, "PREVIEW-CROSS-INSTALLATION", LicensePayload.KindPerpetual, null);
                db.AddRange(installation, otherInstallation, order, validLicense, missingScopeLicense, crossCustomerLicense, crossInstallationLicense);

                var cases = new[]
                {
                    (License: validLicense, ApprovalId: validApprovalId),
                    (License: missingScopeLicense, ApprovalId: missingScopeApprovalId),
                    (License: crossCustomerLicense, ApprovalId: crossCustomerApprovalId),
                    (License: crossInstallationLicense, ApprovalId: crossInstallationApprovalId)
                };
                var amendments = new List<(VendorLicenseAmendmentRequest Amendment, Guid ApprovalId)>();
                foreach (var (license, approvalId) in cases)
                {
                    var line = new VendorSalesOrderLine
                    {
                        Id = Guid.NewGuid(), OrderId = order.Id, Order = order, ProductCode = "addon.company.seat",
                        Description = "Preview line", Quantity = 1, UnitAmount = 100m, LineAmount = 100m,
                        LicenseId = license.Id, CreatedAtUtc = now
                    };
                    var amendment = new VendorLicenseAmendmentRequest
                    {
                        Id = Guid.NewGuid(), OrderId = order.Id, OrderLineId = line.Id, CustomerId = customerId,
                        LicenseId = license.Id, Kind = VendorLicenseAmendmentRequest.KindV3Entitlements,
                        BaseSequence = 1, BasePayloadSha256 = new string('a', 64), RequestedEntitlementsJson = snapshot,
                        Reason = "Preview reason", Status = VendorLicenseAmendmentRequest.StatusPendingApproval,
                        ApprovalRequestId = approvalId, RequestedByUserId = Guid.NewGuid(), CreatedAtUtc = now, UpdatedAtUtc = now
                    };
                    db.AddRange(line, amendment);
                    amendments.Add((amendment, approvalId));
                }
                await db.SaveChangesAsync(ct);
                foreach (var (amendment, approvalId) in amendments)
                {
                    db.ApprovalRequests.Add(new VendorApprovalRequest
                    {
                        Id = approvalId, ResourceType = "licenseAmendment", ResourceId = amendment.Id,
                        TargetStatus = "Issued", ExpectedResourceRowVersion = amendment.RowVersion.ToArray(),
                        RequestedByUserId = Guid.NewGuid(), RequestedAtUtc = now, Status = "Pending"
                    });
                }
                await db.SaveChangesAsync(ct);
            }

            foreach (var client in new[] { readOnly, reviewerWithoutIssue, issueWithoutReview })
            {
                var approvals = await ReadPendingApprovalsAsync(client, ct);
                Assert.Equal(4, approvals.Count);
                Assert.All(approvals.Values, approval =>
            {
                AssertAmendmentDetailsRedacted(approval);
                Assert.NotEmpty(approval.GetProperty("rowVersion").GetString());
            });
            }

            var reviewerApprovals = await ReadPendingApprovalsAsync(reviewer, ct);
            Assert.Equal(4, reviewerApprovals.Count);
            var validApproval = reviewerApprovals[validApprovalId];
            Assert.Equal("licenseAmendment", validApproval.GetProperty("resourceType").GetString());
            Assert.Equal(1, validApproval.GetProperty("baseSequence").GetInt32());
            Assert.Equal("Preview reason", validApproval.GetProperty("reason").GetString());
            Assert.Equal(snapshot, validApproval.GetProperty("requestedEntitlementsJson").GetString());
            Assert.False(string.IsNullOrWhiteSpace(validApproval.GetProperty("rowVersion").GetString()));
            foreach (var deniedId in new[] { missingScopeApprovalId, crossCustomerApprovalId, crossInstallationApprovalId })
            {
                AssertAmendmentDetailsRedacted(reviewerApprovals[deniedId]);
                Assert.NotEmpty(reviewerApprovals[deniedId].GetProperty("rowVersion").GetString());
            }

            // The review path never requires vendor.licenses.read, while the detail route still does.
            using var detail = await reviewer.GetAsync($"/api/vendor/license-amendment-requests/{validApproval.GetProperty("resourceId").GetGuid():D}", ct);
            Assert.Equal(HttpStatusCode.Forbidden, detail.StatusCode);

            using var readOnlyDecision = await DecideApprovalAsync(readOnly, validApprovalId,
                validApproval.GetProperty("rowVersion").GetString()!, "Approved", readOnlyToken, ct);
            Assert.Equal(HttpStatusCode.Forbidden, readOnlyDecision.StatusCode);
            using var noIssueDecision = await DecideApprovalAsync(reviewerWithoutIssue, validApprovalId,
                validApproval.GetProperty("rowVersion").GetString()!, "Approved", reviewerWithoutIssueToken, ct);
            Assert.Equal(HttpStatusCode.NotFound, noIssueDecision.StatusCode);
            using var noReviewDecision = await DecideApprovalAsync(issueWithoutReview, validApprovalId,
                validApproval.GetProperty("rowVersion").GetString()!, "Approved", issueWithoutReviewToken, ct);
            Assert.Equal(HttpStatusCode.Forbidden, noReviewDecision.StatusCode);
            foreach (var deniedId in new[] { missingScopeApprovalId, crossCustomerApprovalId, crossInstallationApprovalId })
            {
                using var decision = await DecideApprovalAsync(reviewer, deniedId,
                    reviewerApprovals[deniedId].GetProperty("rowVersion").GetString()!, "Rejected", reviewerToken, ct);
                Assert.Equal(HttpStatusCode.NotFound, decision.StatusCode);
            }

            // Approval reaches domain validation (not an authorization failure) without licenses.read.
            // The fixture intentionally has no signed base envelope, so issuance must fail closed.
            using var approve = await DecideApprovalAsync(reviewer, validApprovalId,
                validApproval.GetProperty("rowVersion").GetString()!, "Approved", reviewerToken, ct);
            Assert.Equal(HttpStatusCode.Conflict, approve.StatusCode);
            await AssertErrorAsync(approve, HttpStatusCode.Conflict, "amendment_envelope_missing", ct);

            // Rejection is a real decision and must succeed for the same reviewer without licenses.read.
            using var reject = await DecideApprovalAsync(reviewer, validApprovalId,
                validApproval.GetProperty("rowVersion").GetString()!, "Rejected", reviewerToken, ct);
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
            using var rejectJson = await ReadJsonAsync(reject, ct);
            Assert.Equal("Rejected", rejectJson.RootElement.GetProperty("status").GetString());
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    private static async Task<Dictionary<Guid, JsonElement>> ReadPendingApprovalsAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync("/api/vendor/approvals/?status=Pending&page=1&pageSize=100", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response, ct);
        return json.RootElement.GetProperty("items").EnumerateArray()
            .ToDictionary(item => item.GetProperty("id").GetGuid(), item => item.Clone());
    }

    private static void AssertAmendmentDetailsRedacted(JsonElement approval)
    {
        Assert.Equal(JsonValueKind.Null, approval.GetProperty("requestedMaxCompanies").ValueKind);
        Assert.Equal(JsonValueKind.Null, approval.GetProperty("requestedSupportUntilUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, approval.GetProperty("requestedUpdatesUntilUtc").ValueKind);
        Assert.Equal(JsonValueKind.Null, approval.GetProperty("baseSequence").ValueKind);
        Assert.Equal(JsonValueKind.Null, approval.GetProperty("reason").ValueKind);
        Assert.Equal(JsonValueKind.Null, approval.GetProperty("requestedEntitlementsJson").ValueKind);
    }

    private static Task<HttpResponseMessage> DecideApprovalAsync(
        HttpClient client, Guid approvalId, string rowVersion, string decision, string token, CancellationToken ct) =>
        PostWithTokenAsync(client, $"/api/vendor/approvals/{approvalId:D}/decision",
            new { decision, rowVersion, comment = "snapshot authorization test" }, token, ct);

    private static async Task<Guid> CreateSubjectTestCustomerAsync(
        HttpClient client, string token, string name, CancellationToken ct)
    {
        using var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
            new { customerType = "Legal", legalName = name }, token, ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = await ReadJsonAsync(response, ct);
        return json.RootElement.GetProperty("id").GetGuid();
    }

    private static VendorLicenseSubject SeedHttpSubject(Guid customerId, string reference, DateTimeOffset createdAt) => new()
    {
        Id = Guid.NewGuid(), CustomerId = customerId, SubjectReference = reference,
        SubjectKind = LicenseSubjectKinds.Individual, Descriptor = reference, Status = "Active", CreatedAtUtc = createdAt
    };

    private static async Task AssertSubjectPageAsync(
        HttpClient client, string path, Guid customerId, int totalCount, int itemCount, int totalPages, CancellationToken ct)
    {
        using var response = await client.GetAsync(path, ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = await ReadJsonAsync(response, ct);
        var root = json.RootElement;
        Assert.Equal(totalCount, root.GetProperty("totalCount").GetInt32());
        Assert.Equal(totalPages, root.GetProperty("totalPages").GetInt32());
        var items = root.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(itemCount, items.Length);
        Assert.All(items, item => Assert.Equal(customerId, item.GetProperty("customerId").GetGuid()));
    }
}
