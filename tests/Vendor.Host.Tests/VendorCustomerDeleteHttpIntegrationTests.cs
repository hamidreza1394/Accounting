using System.Net;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Deleting a customer whose setup was never finished, the refusals that keep a customer, and the customer
/// name on the approval queue. Shares the partial harness of <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    [Fact]
    public async Task CustomerDeleteRemovesMistakesKeepsPendingOnesAndApprovalsNameTheCustomer()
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

    [Fact]
    public async Task CustomerDeleteRemovesUnfinishedSetupAndKeepsAnythingIssuedPaidOrPending()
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
            string[] all = [.. SetupAdminPermissions, VendorPermissionCatalog.PaymentsManage];
            var adminName = await SeedSetupUserAsync(factory, "custdel-full-", all);
            var customersOnlyName = await SeedSetupUserAsync(factory, "custdel-narrow-",
                [VendorPermissionCatalog.CustomersRead, VendorPermissionCatalog.CustomersManage]);
            var readerName = await SeedSetupUserAsync(factory, "custdel-reader-", [VendorPermissionCatalog.CustomersRead]);
            var operatorName = await SeedSetupUserAsync(factory, "custdel-ops-",
                [.. all, VendorPermissionCatalog.OperationalCommandsIssue]);
            using var admin = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, admin, adminName, ct);
            using var narrow = CreateSetupClient(factory, "198.51.100.11");
            var narrowToken = await SignInForSetupAsync(factory, narrow, customersOnlyName, ct);
            using var reader = CreateSetupClient(factory, "198.51.100.12");
            var readerToken = await SignInForSetupAsync(factory, reader, readerName, ct);

            var sequence = 0;
            async Task<Unfinished> Seed(Action<VendorDbContext, Unfinished>? extra = null)
            {
                var number = $"DEL-{++sequence}";
                var now = DateTimeOffset.UtcNow;
                var customer = SeedCustomer(number);
                var installation = SeedInstallation(customer.Id, number + "-INS");
                var contract = new VendorContract
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, ContractNumber = number + "-C", Status = "Draft",
                    StartsAtUtc = now.AddDays(-1), CurrencyCode = "EUR", CreatedAtUtc = now
                };
                var license = SeedLicense(customer.Id, installation.Id, number + "-LIC", "perpetual", null);
                license.Status = "Draft";
                license.LastIssuedSequence = 0;
                license.ContractId = contract.Id;
                var order = new VendorSalesOrder
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, ContractId = contract.Id, OrderNumber = number + "-O",
                    TotalAmount = 10, CurrencyCode = "EUR", CreatedAtUtc = now
                };
                order.Lines.Add(new VendorSalesOrderLine
                {
                    Id = Guid.NewGuid(), OrderId = order.Id, ProductCode = "FARANOU-BASE", Description = "line",
                    UnitAmount = 10, LineAmount = 10, LicenseId = license.Id, CreatedAtUtc = now
                });
                var seeded = new Unfinished(customer, installation, license, order);
                using var scope = factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                db.AddRange(customer, installation, contract, license, order);
                db.LicenseSubjects.Add(new VendorLicenseSubject
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, SubjectReference = Guid.NewGuid().ToString("D"),
                    SubjectKind = "legal", Status = "Active", CreatedAtUtc = now
                });
                await db.SaveChangesAsync(ct);
                db.CustomerSetups.Add(new VendorCustomerSetup
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, ContractId = contract.Id, LicenseId = license.Id,
                    InstallationId = installation.Id, CreatedByUserId = Guid.NewGuid(), CreatedAtUtc = now, UpdatedAtUtc = now
                });
                extra?.Invoke(db, seeded);
                await db.SaveChangesAsync(ct);
                return seeded;
            }

            async Task<int[]> CountsAsync(Guid id)
            {
                using var scope = factory.Services.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                return
                [
                    await db.Customers.CountAsync(value => value.Id == id, ct),
                    await db.Installations.CountAsync(value => value.CustomerId == id, ct),
                    await db.Contracts.CountAsync(value => value.CustomerId == id, ct),
                    await db.Licenses.CountAsync(value => value.CustomerId == id, ct),
                    await db.LicenseSubjects.CountAsync(value => value.CustomerId == id, ct),
                    await db.CustomerSetups.CountAsync(value => value.CustomerId == id, ct),
                    await db.SalesOrders.CountAsync(value => value.CustomerId == id, ct),
                    await db.Set<VendorSalesOrderLine>().CountAsync(value => value.Order.CustomerId == id, ct)
                ];
            }
            int[] untouched = [1, 1, 1, 1, 1, 1, 1, 1];

            async Task<HttpResponseMessage> Delete(HttpClient client, string csrf, Guid id, string? rowVersion = null)
            {
                if (rowVersion is null)
                {
                    using var scope = factory.Services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                    rowVersion = Convert.ToBase64String((await db.Customers.AsNoTracking().SingleAsync(value => value.Id == id, ct)).RowVersion);
                }
                return await PostWithTokenAsync(client, $"/api/vendor/customers/{id}/delete", new { rowVersion }, csrf, ct);
            }

            async Task Refused(string error, Action<VendorDbContext, Unfinished> evidence)
            {
                var seeded = await Seed(evidence);
                using var response = await Delete(admin, token, seeded.Customer.Id);
                await AssertErrorAsync(response, HttpStatusCode.Conflict, error, ct);
                Assert.Equal(untouched, await CountsAsync(seeded.Customer.Id));
                // A refusal must not lose a pending approval either.
                using var check = factory.Services.CreateScope();
                var owned = new[] { seeded.Customer.Id, seeded.Installation.Id, seeded.License.Id };
                Assert.Equal(error == "customer_has_pending_approval" ? 1 : 0, await check.ServiceProvider
                    .GetRequiredService<VendorDbContext>().ApprovalRequests
                    .CountAsync(value => owned.Contains(value.ResourceId), ct));
            }

            // D-169: an issued lock, a signed envelope or an exchange with the customer software no longer keeps it.
            var locked = await Seed((db, seeded) =>
            {
                seeded.License.Status = "Issued";
                seeded.License.LastIssuedSequence = 1;
                seeded.Installation.LastSeenAtUtc = DateTimeOffset.UtcNow;
                db.SignedLicenseEnvelopes.Add(SignedEnvelope(seeded.License, seeded.Installation.Id, DateTimeOffset.UtcNow.AddDays(10)));
                db.ProvisioningRequests.Add(SeedAppliedProvisioning(seeded.Customer.Id, seeded.Installation.Id, seeded.License.Id));
            });
            using (var response = await Delete(admin, token, locked.Customer.Id))
                Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(ct));
            Assert.Equal(new int[8], await CountsAsync(locked.Customer.Id));
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.False(await db.SignedLicenseEnvelopes.AnyAsync(value => value.LicenseId == locked.License.Id, ct));
                Assert.False(await db.ProvisioningRequests.AnyAsync(value => value.CustomerId == locked.Customer.Id, ct));
            }

            await Refused("customer_has_payments", (db, seeded) => db.PaymentRecords.Add(new VendorPaymentRecord
            {
                Id = Guid.NewGuid(), OrderId = seeded.Order.Id, Amount = 1, CurrencyCode = "EUR", Method = "cash",
                Status = VendorPaymentRecord.StatusRejected, CreatedAtUtc = DateTimeOffset.UtcNow
            }));

            await Refused("customer_has_signed_contract", (db, seeded) =>
                db.ChangeTracker.Entries<VendorContract>().Single().Entity.SignedAtUtc = DateTimeOffset.UtcNow);

            static VendorApprovalRequest Pending(string type, Guid id) => new()
            {
                Id = Guid.NewGuid(), ResourceType = type, ResourceId = id, TargetStatus = "Issued",
                ExpectedResourceRowVersion = new byte[8], RequestedByUserId = Guid.NewGuid(),
                RequestedAtUtc = DateTimeOffset.UtcNow, Status = "Pending"
            };
            await Refused("customer_has_pending_approval",
                (db, seeded) => db.ApprovalRequests.Add(Pending("license", seeded.License.Id)));
            await Refused("customer_has_pending_approval",
                (db, seeded) => db.ApprovalRequests.Add(Pending("installation", seeded.Installation.Id)));

            var target = await Seed();
            using (var response = await Delete(admin, token, target.Customer.Id, Convert.ToBase64String(new byte[8])))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "stale_row_version", ct);
            using (var response = await Delete(reader, readerToken, target.Customer.Id))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            // customers.manage alone may not remove installations, licenses, contracts or orders.
            using (var response = await Delete(narrow, narrowToken, target.Customer.Id))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(untouched, await CountsAsync(target.Customer.Id));

            int auditBefore, dependentBefore;
            using (var scope = factory.Services.CreateScope())
            {
                var events = scope.ServiceProvider.GetRequiredService<VendorDbContext>().AuditEvents;
                auditBefore = await events.CountAsync(ct);
                dependentBefore = await events.CountAsync(value => value.ActionCode == "vendor.customer.dependent-deleted", ct);
            }
            using (var response = await Delete(admin, token, target.Customer.Id))
                Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(ct));
            Assert.Equal(new int[8], await CountsAsync(target.Customer.Id));
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                // The customer, plus one event for each removed installation, license, subject, contract, order and setup.
                Assert.Equal(auditBefore + 7, await db.AuditEvents.CountAsync(ct));
                Assert.Equal(dependentBefore + 6, await db.AuditEvents.CountAsync(value => value.ActionCode == "vendor.customer.dependent-deleted", ct));
                Assert.Equal(1, await db.AuditEvents.CountAsync(value =>
                    value.ActionCode == "vendor.customer.deleted" && value.SubjectId == target.Customer.Id.ToString("D"), ct));
            }

            // Operational commands are removed only by someone who may issue them.
            var commanded = await Seed((db, seeded) => db.OperationalCommands.Add(new VendorOperationalCommand
            {
                Id = Guid.NewGuid(), CommandId = Guid.NewGuid().ToString("D"), CustomerId = seeded.Customer.Id,
                InstallationId = seeded.Installation.Id, CustomerReference = seeded.Customer.CustomerNumber,
                InstallationCode = seeded.Installation.InstallationCode, Sequence = 1, Action = "lock",
                ReasonCode = "test", Nonce = "nonce", PayloadJson = "{}", PayloadSha256 = new string('0', 64),
                KeyId = "operational-1", Algorithm = "ES256", SignatureBase64 = "AA==", EnvelopeJson = "{}",
                IssuedByUserName = "seed", IssuedAtUtc = DateTimeOffset.UtcNow,
                ExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(1), CreatedAtUtc = DateTimeOffset.UtcNow,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            }));
            using (var response = await Delete(admin, token, commanded.Customer.Id))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(untouched, await CountsAsync(commanded.Customer.Id));
            using var operations = CreateSetupClient(factory, "198.51.100.13");
            var operationsToken = await SignInForSetupAsync(factory, operations, operatorName, ct);
            using (var response = await Delete(operations, operationsToken, commanded.Customer.Id))
                Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(ct));

            // Issuance in progress: the delete waits for the license lock and then removes the issued license too.
            var racing = await Seed();
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await VendorRowLocks.LicenseAsync(db, racing.License.Id, ct);
                string rowVersion = Convert.ToBase64String((await db.Customers.AsNoTracking()
                    .SingleAsync(value => value.Id == racing.Customer.Id, ct)).RowVersion);
                var license = await db.Licenses.SingleAsync(value => value.Id == racing.License.Id, ct);
                license.Status = "Issued";
                license.LastIssuedSequence = 1;
                db.SignedLicenseEnvelopes.Add(SignedEnvelope(license, racing.Installation.Id, DateTimeOffset.UtcNow.AddDays(10)));
                await db.SaveChangesAsync(ct);
                var deleting = Delete(admin, token, racing.Customer.Id, rowVersion);
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                Assert.False(deleting.IsCompleted);
                await tx.CommitAsync(ct);
                using var response = await deleting;
                Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(ct));
            }
            Assert.Equal(new int[8], await CountsAsync(racing.Customer.Id));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    private sealed record Unfinished(
        VendorCustomer Customer, VendorInstallation Installation, VendorLicense License, VendorSalesOrder Order);
}
