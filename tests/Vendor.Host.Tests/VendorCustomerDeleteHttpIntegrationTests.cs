using System.Net;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Deleting a customer entered by mistake, the refusal for a customer with records, and the customer
/// name on the approval queue. Shares the partial harness of <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    [Fact]
    public async Task CustomerDeleteKeepsRecordedCustomersAndApprovalsNameTheCustomer()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorCustomerDelete_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, configureServices: null);
            await MigrateSetupDatabaseAsync(factory, ct);
            var permissions = SetupAdminPermissions
                .Concat([VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.ApprovalsRequest])
                .Distinct().ToArray();
            var adminUserName = await SeedSetupUserAsync(factory, "custdel-admin-", permissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminUserName, ct);

            async Task<(Guid Id, string RowVersion)> CreateCustomer(string name)
            {
                using var response = await PostWithTokenAsync(client, "/api/vendor/customers/",
                    new { customerType = "Individual", legalName = name }, token, ct);
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                return (json.RootElement.GetProperty("id").GetGuid(), json.RootElement.GetProperty("rowVersion").GetString()!);
            }

            var mistake = await CreateCustomer("Entered By Mistake");
            var recorded = await CreateCustomer("Customer With Records");
            using (var response = await PostWithTokenAsync(client, "/api/vendor/installations/",
                new { customerId = recorded.Id, name = "install", environment = "Production", deploymentType = "Dedicated" }, token, ct))
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);

            using (var response = await PostWithTokenAsync(client, $"/api/vendor/customers/{recorded.Id}/delete",
                new { rowVersion = recorded.RowVersion }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_has_records", ct);

            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                new { resourceType = "customer", resourceId = recorded.Id, targetStatus = "Suspended", rowVersion = recorded.RowVersion },
                token, ct))
                Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            using (var response = await client.GetAsync("/api/vendor/approvals/", ct))
            {
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("Customer With Records",
                    Assert.Single(json.RootElement.GetProperty("items").EnumerateArray()).GetProperty("customerName").GetString());
            }

            // A second approval of the same customer in history must not break the queue.
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                db.ApprovalRequests.Add(new VendorApprovalRequest
                {
                    Id = Guid.NewGuid(), ResourceType = "customer", ResourceId = recorded.Id, TargetStatus = "Active",
                    ExpectedResourceRowVersion = new byte[8], RequestedByUserId = Guid.NewGuid(),
                    RequestedAtUtc = DateTimeOffset.UtcNow.AddDays(-1), Status = "Rejected"
                });
                await db.SaveChangesAsync(ct);
            }
            using (var response = await client.GetAsync("/api/vendor/approvals/", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(2, json.RootElement.GetProperty("items").GetArrayLength());
            }

            // A pending approval keeps the customer: the queue could never decide it afterwards.
            var waiting = await CreateCustomer("Waiting For Approval");
            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                new { resourceType = "customer", resourceId = waiting.Id, targetStatus = "Suspended", rowVersion = waiting.RowVersion },
                token, ct))
                Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            using (var response = await PostWithTokenAsync(client, $"/api/vendor/customers/{waiting.Id}/delete",
                new { rowVersion = waiting.RowVersion }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_has_pending_approval", ct);

            using (var response = await PostWithTokenAsync(client, $"/api/vendor/customers/{mistake.Id}/delete",
                new { rowVersion = mistake.RowVersion }, token, ct))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            using (var response = await client.GetAsync("/api/vendor/customers/", ct))
            {
                using var json = await ReadJsonAsync(response, ct);
                Assert.DoesNotContain(json.RootElement.GetProperty("items").EnumerateArray(),
                    item => item.GetProperty("id").GetGuid() == mistake.Id);
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }
}
