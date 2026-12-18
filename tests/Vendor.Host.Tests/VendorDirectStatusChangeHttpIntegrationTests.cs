using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// One Vendor operator exists (the owner) and a customer/installation status change is a normal
/// authorized operation, not a two-step approval: <c>POST /customers/{id}/status</c> and
/// <c>POST /installations/{id}/status</c> perform the transition inside one audited transaction with
/// the same permission, transition allow-list and RowVersion control the approval decision used.
/// No <c>VendorApprovalRequest</c> row may be produced any more (D-109 follow-up, Mission 3 Phase 1a).
/// </summary>
public sealed class VendorDirectStatusChangeHttpIntegrationTests
{
    [Fact]
    public async Task StatusChangeIsDirectAuditedAndCreatesNoApprovalRequest()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor status-change integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor status-change integration tests.");
            return;
        }

        var databaseName = "FaranouVendorStatusChange_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, cancellationToken);

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    }));
            });

            Guid customerId;
            Guid installationId;
            string managerUserName;
            string customerRowVersion;
            string installationRowVersion;
            await using (var setupScope = factory.Services.CreateAsyncScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(cancellationToken);

                var users = setupScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var roles = setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                var role = new IdentityRole<Guid>("status-change-manager") { Id = Guid.NewGuid() };
                Assert.True((await roles.CreateAsync(role)).Succeeded);
                Assert.True((await roles.AddClaimAsync(role,
                    new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.CustomersManage))).Succeeded);
                Assert.True((await roles.AddClaimAsync(role,
                    new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.InstallationsManage))).Succeeded);

                var manager = new VendorAdminUser
                {
                    UserName = "status-manager-" + Guid.NewGuid().ToString("N"),
                    Email = Guid.NewGuid().ToString("N") + "@example.invalid",
                    EmailConfirmed = true,
                    IsEnabled = true,
                    MustChangePassword = false,
                    CreatedAtUtc = DateTimeOffset.UtcNow
                };
                Assert.True((await users.CreateAsync(manager, "Strong-Vendor#2026-Manager")).Succeeded);
                Assert.True((await users.AddToRoleAsync(manager, role.Name!)).Succeeded);
                Assert.True((await users.ResetAuthenticatorKeyAsync(manager)).Succeeded);
                Assert.True((await users.SetTwoFactorEnabledAsync(manager, true)).Succeeded);
                managerUserName = manager.UserName!;

                var now = DateTimeOffset.UtcNow;
                var customer = new VendorCustomer
                {
                    Id = Guid.NewGuid(),
                    CustomerNumber = "DSC-" + Guid.NewGuid().ToString("N")[..12],
                    LegalName = "Direct Status Customer",
                    DisplayName = "Direct Status",
                    Status = "Active",
                    NationalId = "0012345678",
                    NationalCode = "1234567890",
                    Email = "direct@example.invalid",
                    Phone = "+31123456789",
                    Address = "Direct status address",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                db.Customers.Add(customer);
                var installation = new VendorInstallation
                {
                    Id = Guid.NewGuid(),
                    CustomerId = customer.Id,
                    InstallationCode = "INS-DIRECT-" + Guid.NewGuid().ToString("N")[..8],
                    Name = "Direct Status Installation",
                    Environment = "Production",
                    DeploymentType = "Dedicated",
                    Status = "Active",
                    CreatedAtUtc = now
                };
                db.Installations.Add(installation);
                await db.SaveChangesAsync(cancellationToken);
                customerId = customer.Id;
                installationId = installation.Id;

                await using var verify = factory.Services.CreateAsyncScope();
                var verifyDb = verify.ServiceProvider.GetRequiredService<VendorDbContext>();
                customerRowVersion = Convert.ToBase64String((await verifyDb.Customers.AsNoTracking()
                    .SingleAsync(item => item.Id == customerId, cancellationToken)).RowVersion);
                installationRowVersion = Convert.ToBase64String((await verifyDb.Installations.AsNoTracking()
                    .SingleAsync(item => item.Id == installationId, cancellationToken)).RowVersion);
            }

            // 1. Anonymous callers are refused before anything else is evaluated.
            using (var anonymous = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true
            }))
            {
                using var deny = await SendPostAsync(anonymous, $"/api/vendor/customers/{customerId:D}/status",
                    new { targetStatus = "Suspended", rowVersion = customerRowVersion }, "not-a-token", cancellationToken);
                Assert.Equal(HttpStatusCode.Unauthorized, deny.StatusCode);
                Assert.True(deny.Headers.CacheControl.NoStore,
                    "Even the pre-handler 401 of the status route must carry Cache-Control: no-store.");

                // The trailing-slash variant is the same endpoint for routing; its pre-handler 401
                // must carry the header as well.
                using var denyTrailing = await SendPostAsync(anonymous,
                    $"/api/vendor/customers/{customerId:D}/status/",
                    new { targetStatus = "Suspended", rowVersion = customerRowVersion }, "not-a-token", cancellationToken);
                Assert.Equal(HttpStatusCode.Unauthorized, denyTrailing.StatusCode);
                Assert.True(denyTrailing.Headers.CacheControl.NoStore,
                    "The trailing-slash pre-handler 401 must carry Cache-Control: no-store too.");
            }

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true
            });
            await SignInAsync(client, managerUserName, "Strong-Vendor#2026-Manager", factory, cancellationToken);

            // 2. Antiforgery is still mandatory for the direct mutation; every response path is no-store.
            using (var noToken = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Suspended", rowVersion = customerRowVersion }, null, cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, noToken.StatusCode);
                using var json = JsonDocument.Parse(await noToken.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_antiforgery_token", json.RootElement.GetProperty("error").GetString());
                Assert.True(noToken.Headers.CacheControl.NoStore,
                    "A rejected status-change response must carry Cache-Control: no-store.");
            }

            // 2b. Forged caller-supplied token material is refused with the same contract: the
            // client can never steer the antiforgery outcome into bypassing the endpoint.
            using (var forged = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Suspended", rowVersion = customerRowVersion }, "forged-antiforgery-material", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
                using var json = JsonDocument.Parse(await forged.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_antiforgery_token", json.RootElement.GetProperty("error").GetString());
            }

            // 2c. And the refused attempts wrote nothing: the row is untouched.
            Assert.Equal("Active", (await ReadCustomerStatusAsync(factory, customerId, cancellationToken)).Status);

            // 3. A stale token is rejected even before the transition is considered.
            using (var stale = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Suspended", rowVersion = Convert.ToBase64String(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }) },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
                using var json = JsonDocument.Parse(await stale.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("stale_row_version", json.RootElement.GetProperty("error").GetString());
            }

            // 3b. A malformed, wrong-length or missing RowVersion is refused before the row is read.
            foreach (var malformedRowVersion in new[]
            {
                "not-base64!!",
                Convert.ToBase64String(new byte[] { 1, 2, 3, 4 }),
                ""
            })
            {
                using var malformed = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                    new { targetStatus = "Suspended", rowVersion = malformedRowVersion },
                    await AntiforgeryAsync(client, cancellationToken), cancellationToken);
                Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
                using var json = JsonDocument.Parse(await malformed.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_row_version", json.RootElement.GetProperty("error").GetString());
            }

            // 4. The direct transition succeeds in one request and answers the fresh version.
            string suspendedRowVersion;
            using (var suspend = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Suspended", rowVersion = customerRowVersion },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, suspend.StatusCode);
                using var json = JsonDocument.Parse(await suspend.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal(customerId, json.RootElement.GetProperty("id").GetGuid());
                Assert.Equal("Suspended", json.RootElement.GetProperty("status").GetString());
                suspendedRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.False(string.IsNullOrWhiteSpace(suspendedRowVersion));
                Assert.NotEqual(customerRowVersion, suspendedRowVersion);
                Assert.True(suspend.Headers.CacheControl.NoStore,
                    "A successful status-change response must carry Cache-Control: no-store.");
            }

            // 5. Replaying the previous version is a conflict, not a second mutation.
            using (var replay = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Suspended", rowVersion = customerRowVersion },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Conflict, replay.StatusCode);
                using var json = JsonDocument.Parse(await replay.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("stale_row_version", json.RootElement.GetProperty("error").GetString());
            }

            // 6. Only the operational allow-list may be applied.
            foreach (var invalidTarget in new[] { "Suspended", "", "Deleted" })
            {
                using var invalid = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                    new { targetStatus = invalidTarget, rowVersion = suspendedRowVersion },
                    await AntiforgeryAsync(client, cancellationToken), cancellationToken);
                Assert.Equal(HttpStatusCode.Conflict, invalid.StatusCode);
                using var json = JsonDocument.Parse(await invalid.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("invalid_status_transition", json.RootElement.GetProperty("error").GetString());
            }

            // 7. Reactivation uses the version the previous answer returned.
            using (var reactivate = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Active", rowVersion = suspendedRowVersion },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, reactivate.StatusCode);
                using var json = JsonDocument.Parse(await reactivate.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Active", json.RootElement.GetProperty("status").GetString());
            }

            // 8. The installation follows the same contract with its own permission.
            string installationSuspendedVersion;
            using (var suspendInstallation = await SendPostAsync(client, $"/api/vendor/installations/{installationId:D}/status",
                new { targetStatus = "Suspended", rowVersion = installationRowVersion },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, suspendInstallation.StatusCode);
                using var json = JsonDocument.Parse(await suspendInstallation.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Suspended", json.RootElement.GetProperty("status").GetString());
                installationSuspendedVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.True(suspendInstallation.Headers.CacheControl.NoStore,
                    "The installation status route must carry Cache-Control: no-store on success too.");
            }

            using (var activateInstallation = await SendPostAsync(client, $"/api/vendor/installations/{installationId:D}/status",
                new { targetStatus = "Active", rowVersion = installationSuspendedVersion },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, activateInstallation.StatusCode);
                using var json = JsonDocument.Parse(await activateInstallation.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Active", json.RootElement.GetProperty("status").GetString());
            }

            // 9. An unknown id is not distinguishable from an unauthorized one: the resource policy refuses
            // it before the row is even read, so nothing about existence is disclosed (same convention as
            // the other mutation endpoints in this group).
            using (var missing = await SendPostAsync(client, $"/api/vendor/customers/{Guid.NewGuid():D}/status",
                new { targetStatus = "Suspended", rowVersion = customerRowVersion },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
                Assert.True(missing.Headers.CacheControl.NoStore,
                    "The 403 answer of the status route must carry Cache-Control: no-store.");
            }

            await using var assertionScope = factory.Services.CreateAsyncScope();
            var assertionDb = assertionScope.ServiceProvider.GetRequiredService<VendorDbContext>();

            // 10. The state really moved and no approval request was created anywhere.
            Assert.Equal("Active", (await assertionDb.Customers.AsNoTracking()
                .SingleAsync(item => item.Id == customerId, cancellationToken)).Status);
            Assert.Equal("Active", (await assertionDb.Installations.AsNoTracking()
                .SingleAsync(item => item.Id == installationId, cancellationToken)).Status);
            Assert.Equal(0, await assertionDb.ApprovalRequests.AsNoTracking()
                .CountAsync(item => item.ResourceId == customerId || item.ResourceId == installationId, cancellationToken));

            // 11. The business audit events are written exactly as the approved decision wrote them, and the
            // approval wrapper events are gone.
            var actions = await assertionDb.AuditEvents.AsNoTracking()
                .Where(item => item.SubjectId == customerId.ToString("D") || item.SubjectId == installationId.ToString("D"))
                .Select(item => item.ActionCode)
                .ToListAsync(cancellationToken);
            Assert.Contains("vendor.customer.status-changed", actions);
            Assert.Contains("vendor.installation.status-changed", actions);
            Assert.DoesNotContain("vendor.approval.requested", actions);
            Assert.DoesNotContain("vendor.approval.approved", actions);

            // 12. And the recovery lookup reports nothing pending: there is nothing left to recover.
            using (var lookup = await client.GetAsync($"/api/vendor/approvals/pending/customer/{customerId:D}", cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
                using var json = JsonDocument.Parse(await lookup.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("None", json.RootElement.GetProperty("status").GetString());
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, cancellationToken);
        }
    }

    /// <summary>
    /// The two status permissions are independent: an operator who holds only the customer manage
    /// permission can never move an installation, an operator who holds only the installation manage
    /// permission can never move a customer, and a read-only operator can move neither. Denied
    /// attempts mutate nothing, produce no audit event and create no approval request.
    /// </summary>
    [Fact]
    public async Task DirectStatusChangeRequiresTheResourceSpecificManagePermission()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor status-change integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor status-change integration tests.");
            return;
        }

        var databaseName = "FaranouVendorStatusChangePerm_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, cancellationToken);

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    }));
            });

            Guid customerId;
            Guid installationId;
            string customerRowVersion;
            string installationRowVersion;
            string customerOperatorName;
            string installationOperatorName;
            string readOnlyOperatorName;
            await using (var setupScope = factory.Services.CreateAsyncScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(cancellationToken);

                var users = setupScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var roles = setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                customerOperatorName = await CreateOperatorAsync(users, roles,
                    [VendorPermissionCatalog.CustomersManage], cancellationToken);
                installationOperatorName = await CreateOperatorAsync(users, roles,
                    [VendorPermissionCatalog.InstallationsManage], cancellationToken);
                readOnlyOperatorName = await CreateOperatorAsync(users, roles,
                    [VendorPermissionCatalog.CustomersRead, VendorPermissionCatalog.InstallationsRead], cancellationToken);

                (customerId, installationId, customerRowVersion, installationRowVersion) =
                    await SeedStatusChangeRowsAsync(db, cancellationToken);
            }

            using var customerClient = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true
            });
            await SignInAsync(customerClient, customerOperatorName, OperatorPassword, factory, cancellationToken);

            // The auth attempt limiter is a per-host deployment control (five attempts per minute per
            // address, `Program.cs`). Each operator therefore signs in through its own host instance —
            // exactly like three separate workstations would — sharing the same test database. This
            // keeps the production rate limit untouched while the test exercises three sessions.
            await using var installationFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    }));
            });
            using var installationClient = installationFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true
            });
            await SignInAsync(installationClient, installationOperatorName, OperatorPassword, installationFactory, cancellationToken);

            await using var readOnlyFactory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    }));
            });
            using var readOnlyClient = readOnlyFactory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true
            });
            await SignInAsync(readOnlyClient, readOnlyOperatorName, OperatorPassword, readOnlyFactory, cancellationToken);

            // 1. The customer-only operator can move the customer.
            string suspendedCustomerVersion;
            using (var suspend = await SendPostAsync(customerClient, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Suspended", rowVersion = customerRowVersion },
                await AntiforgeryAsync(customerClient, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, suspend.StatusCode);
                using var json = JsonDocument.Parse(await suspend.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Suspended", json.RootElement.GetProperty("status").GetString());
                suspendedCustomerVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // 2. The customer-only operator cannot move the installation with the same credentials.
            // The answer comes from the route-group authorization before the handler runs; the
            // no-store promise covers that pre-handler rejection as well, including the
            // trailing-slash variant routing treats as the same endpoint.
            using (var denied = await SendPostAsync(customerClient, $"/api/vendor/installations/{installationId:D}/status",
                new { targetStatus = "Suspended", rowVersion = installationRowVersion },
                await AntiforgeryAsync(customerClient, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
                Assert.True(denied.Headers.CacheControl.NoStore,
                    "The pre-handler 403 of the installation status route must carry Cache-Control: no-store.");
            }

            using (var deniedTrailing = await SendPostAsync(customerClient,
                $"/api/vendor/installations/{installationId:D}/status/",
                new { targetStatus = "Suspended", rowVersion = installationRowVersion },
                await AntiforgeryAsync(customerClient, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Forbidden, deniedTrailing.StatusCode);
                Assert.True(deniedTrailing.Headers.CacheControl.NoStore,
                    "The trailing-slash pre-handler 403 must carry Cache-Control: no-store too.");
            }

            // 3. The installation-only operator cannot move the customer either.
            using (var denied = await SendPostAsync(installationClient, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Active", rowVersion = suspendedCustomerVersion },
                await AntiforgeryAsync(installationClient, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }

            // 4. The installation-only operator can move the installation.
            string suspendedInstallationVersion;
            using (var suspendInstallation = await SendPostAsync(installationClient,
                $"/api/vendor/installations/{installationId:D}/status",
                new { targetStatus = "Suspended", rowVersion = installationRowVersion },
                await AntiforgeryAsync(installationClient, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, suspendInstallation.StatusCode);
                using var json = JsonDocument.Parse(await suspendInstallation.Content.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Suspended", json.RootElement.GetProperty("status").GetString());
                suspendedInstallationVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // 5. A read-only operator (no manage permission at all) can move neither resource, even
            // though it authenticates and holds the read permissions. The bodies carry the current
            // versions, so only the missing manage permission can deny them. A malformed rowVersion
            // must not change the outcome either: authorization precedes payload decoding, so the
            // unauthorized caller always answers 403, never 400.
            foreach (var attempt in new (string Path, object Body)[]
            {
                ($"/api/vendor/customers/{customerId:D}/status", new { targetStatus = "Active", rowVersion = suspendedCustomerVersion }),
                ($"/api/vendor/installations/{installationId:D}/status", new { targetStatus = "Active", rowVersion = suspendedInstallationVersion }),
                ($"/api/vendor/customers/{customerId:D}/status", new { targetStatus = "Active", rowVersion = "not-base64!!" })
            })
            {
                using var denied = await SendPostAsync(readOnlyClient, attempt.Path, attempt.Body,
                    await AntiforgeryAsync(readOnlyClient, cancellationToken), cancellationToken);
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }

            await using var assertionScope = factory.Services.CreateAsyncScope();
            var assertionDb = assertionScope.ServiceProvider.GetRequiredService<VendorDbContext>();

            // 6. Exactly the two permitted transitions happened; every denied attempt left its row
            // untouched, wrote no status-changed audit event and created no approval request.
            Assert.Equal("Suspended", (await assertionDb.Customers.AsNoTracking()
                .SingleAsync(item => item.Id == customerId, cancellationToken)).Status);
            Assert.Equal("Suspended", (await assertionDb.Installations.AsNoTracking()
                .SingleAsync(item => item.Id == installationId, cancellationToken)).Status);

            var customerStatusEvents = await assertionDb.AuditEvents.AsNoTracking()
                .CountAsync(item => item.ActionCode == "vendor.customer.status-changed" &&
                    item.SubjectId == customerId.ToString("D"), cancellationToken);
            Assert.Equal(1, customerStatusEvents);
            var installationStatusEvents = await assertionDb.AuditEvents.AsNoTracking()
                .CountAsync(item => item.ActionCode == "vendor.installation.status-changed" &&
                    item.SubjectId == installationId.ToString("D"), cancellationToken);
            Assert.Equal(1, installationStatusEvents);
            Assert.Equal(0, await assertionDb.ApprovalRequests.AsNoTracking()
                .CountAsync(item => item.ResourceId == customerId || item.ResourceId == installationId, cancellationToken));
            var approvalWrapperEvents = await assertionDb.AuditEvents.AsNoTracking()
                .CountAsync(item => item.ActionCode == "vendor.approval.requested" ||
                    item.ActionCode == "vendor.approval.approved" ||
                    item.ActionCode == "vendor.approval.rejected", cancellationToken);
            Assert.Equal(0, approvalWrapperEvents);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, cancellationToken);
        }
    }

    /// <summary>
    /// The persisted evaluator is the only ownership authority: a parent customer id supplied by a
    /// caller is accepted only when it matches the installation's real database relation and the
    /// parent row itself exists. Forged or stale parent ids fail closed, and the direct status
    /// endpoints never accept a parent id from the caller at all — the descriptor is built
    /// server-side from the route id alone.
    /// </summary>
    [Fact]
    public async Task ResourceEvaluatorNeverTrustsCallerSuppliedParentRelations()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor status-change integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor status-change integration tests.");
            return;
        }

        var databaseName = "FaranouVendorStatusChangeEval_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, cancellationToken);

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    }));
            });

            Guid customerId;
            Guid installationId;
            Guid otherCustomerId;
            await using (var setupScope = factory.Services.CreateAsyncScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(cancellationToken);
                var now = DateTimeOffset.UtcNow;
                var customer = new VendorCustomer
                {
                    Id = Guid.NewGuid(),
                    CustomerNumber = "DSC-EVAL-" + Guid.NewGuid().ToString("N")[..10],
                    LegalName = "Evaluator Parent Customer",
                    DisplayName = "Evaluator Parent",
                    Status = "Active",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                var otherCustomer = new VendorCustomer
                {
                    Id = Guid.NewGuid(),
                    CustomerNumber = "DSC-EVAL-OTHER-" + Guid.NewGuid().ToString("N")[..6],
                    LegalName = "Unrelated Customer",
                    DisplayName = "Unrelated",
                    Status = "Active",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                db.Customers.Add(customer);
                db.Customers.Add(otherCustomer);
                db.Installations.Add(new VendorInstallation
                {
                    Id = Guid.NewGuid(),
                    CustomerId = customer.Id,
                    InstallationCode = "INS-EVAL-" + Guid.NewGuid().ToString("N")[..8],
                    Name = "Evaluator Installation",
                    Environment = "Production",
                    DeploymentType = "Dedicated",
                    Status = "Active",
                    CreatedAtUtc = now
                });
                await db.SaveChangesAsync(cancellationToken);
                customerId = customer.Id;
                otherCustomerId = otherCustomer.Id;
                installationId = (await db.Installations.AsNoTracking()
                    .SingleAsync(item => item.CustomerId == customerId, cancellationToken)).Id;
            }

            // The evaluator is a scoped service: it must be resolved through a request-like scope,
            // never from the root provider.
            await using var evaluatorScope = factory.Services.CreateAsyncScope();
            var evaluator = evaluatorScope.ServiceProvider.GetRequiredService<IVendorResourceAccessEvaluator>();
            var authenticated = new ClaimsPrincipal(new ClaimsIdentity("evaluation"));

            // The true persisted relation authorizes the installation under its own permission.
            Assert.True(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("installation", installationId, customerId),
                VendorPermissionCatalog.InstallationsManage, cancellationToken));

            // Forging the parent (an existing but unrelated customer row) is rejected.
            Assert.False(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("installation", installationId, otherCustomerId),
                VendorPermissionCatalog.InstallationsManage, cancellationToken));

            // Forging a parent id that does not exist at all is rejected: the parent row must exist.
            Assert.False(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("installation", installationId, Guid.NewGuid()),
                VendorPermissionCatalog.InstallationsManage, cancellationToken));

            // The customer resource itself authorizes only while the row is really persisted.
            Assert.True(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("customer", customerId),
                VendorPermissionCatalog.CustomersManage, cancellationToken));
            Assert.False(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("customer", Guid.NewGuid()),
                VendorPermissionCatalog.CustomersManage, cancellationToken));

            // Cross-permission descriptors are unsupported pairings and fail closed.
            Assert.False(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("installation", installationId),
                VendorPermissionCatalog.CustomersManage, cancellationToken));
            Assert.False(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("customer", customerId),
                VendorPermissionCatalog.InstallationsManage, cancellationToken));

            // Unauthenticated principals and empty resource ids never authorize anything.
            Assert.False(await evaluator.HasAccessAsync(new ClaimsPrincipal(),
                new VendorResourceDescriptor("installation", installationId, customerId),
                VendorPermissionCatalog.InstallationsManage, cancellationToken));
            Assert.False(await evaluator.HasAccessAsync(authenticated,
                new VendorResourceDescriptor("customer", Guid.Empty),
                VendorPermissionCatalog.CustomersManage, cancellationToken));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, cancellationToken);
        }
    }

    /// <summary>
    /// The status write and the audit append share one transaction: when the audit chain refuses the
    /// append (here the leaf hash is tampered with), the mutation is rolled back — the row keeps its
    /// status and its exact RowVersion, and no new audit row can appear.
    /// </summary>
    [Fact]
    public async Task FailedAuditAppendRollsBackTheDirectStatusChange()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor status-change integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor status-change integration tests.");
            return;
        }

        var databaseName = "FaranouVendorStatusChangeAudit_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, cancellationToken);

        try
        {
            await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["ConnectionStrings:VendorDb"] = testConnection
                    }));
            });

            Guid customerId;
            string operatorName;
            await using (var setupScope = factory.Services.CreateAsyncScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(cancellationToken);
                var users = setupScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
                var roles = setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
                operatorName = await CreateOperatorAsync(users, roles,
                    [VendorPermissionCatalog.CustomersManage], cancellationToken);
                (customerId, _, _, _) = await SeedStatusChangeRowsAsync(db, cancellationToken);
            }

            using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"), HandleCookies = true
            });
            await SignInAsync(client, operatorName, OperatorPassword, factory, cancellationToken);

            // 1. One successful direct transition: it writes exactly one status-changed audit row.
            using (var suspend = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Suspended", rowVersion = await ReadCustomerRowVersionAsync(factory, customerId, cancellationToken) },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.Equal(HttpStatusCode.OK, suspend.StatusCode);
            }

            // 2. The audit chain is tampered with out-of-band: the leaf no longer matches its hash.
            await using (var tamperScope = factory.Services.CreateAsyncScope())
            {
                var tamperDb = tamperScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await tamperDb.AuditEvents
                    .Where(item => item.ActionCode == "vendor.customer.status-changed" &&
                        item.SubjectId == customerId.ToString("D"))
                    .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.EventHash, new string('F', 64)),
                        cancellationToken);
            }

            var tamperedRowVersion = await ReadCustomerRowVersionAsync(factory, customerId, cancellationToken);

            // 3. The next fully authorized transition cannot commit: the audit append fails inside
            // the shared transaction, the middleware answers with the internal-error problem, and
            // the mutation is rolled back.
            using (var blocked = await SendPostAsync(client, $"/api/vendor/customers/{customerId:D}/status",
                new { targetStatus = "Active", rowVersion = tamperedRowVersion },
                await AntiforgeryAsync(client, cancellationToken), cancellationToken))
            {
                Assert.True((int)blocked.StatusCode >= 500,
                $"The tampered audit chain must abort the mutation, but the endpoint answered {blocked.StatusCode}.");
            }

            await using var assertionScope = factory.Services.CreateAsyncScope();
            var assertionDb = assertionScope.ServiceProvider.GetRequiredService<VendorDbContext>();

            // 4. The customer kept its suspended status and its exact RowVersion: nothing was written.
            var customer = await assertionDb.Customers.AsNoTracking()
                .SingleAsync(item => item.Id == customerId, cancellationToken);
            Assert.Equal("Suspended", customer.Status);
            Assert.Equal(tamperedRowVersion, Convert.ToBase64String(customer.RowVersion));

            // 5. And no extra audit row exists: the failed append left only the tampered leaf behind.
            Assert.Equal(1, await assertionDb.AuditEvents.AsNoTracking()
                .CountAsync(item => item.ActionCode == "vendor.customer.status-changed" &&
                    item.SubjectId == customerId.ToString("D"), cancellationToken));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, cancellationToken);
        }
    }

    private const string OperatorPassword = "Strong-Vendor#2026-Manager";

    private static async Task<string> CreateOperatorAsync(
        UserManager<VendorAdminUser> users, RoleManager<IdentityRole<Guid>> roles,
        string[] permissions, CancellationToken ct)
    {
        var roleName = "status-change-operator-" + Guid.NewGuid().ToString("N")[..8];
        var role = new IdentityRole<Guid>(roleName) { Id = Guid.NewGuid() };
        Assert.True((await roles.CreateAsync(role)).Succeeded);
        foreach (var permission in permissions)
        {
            Assert.True((await roles.AddClaimAsync(role,
                new Claim(VendorPermissionCatalog.ClaimType, permission))).Succeeded);
        }

        var user = new VendorAdminUser
        {
            UserName = roleName + "-user",
            Email = Guid.NewGuid().ToString("N") + "@example.invalid",
            EmailConfirmed = true,
            IsEnabled = true,
            MustChangePassword = false,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        Assert.True((await users.CreateAsync(user, OperatorPassword)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role.Name!)).Succeeded);
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
        return user.UserName!;
    }

    private static async Task<(Guid CustomerId, Guid InstallationId, string CustomerRowVersion, string InstallationRowVersion)>
        SeedStatusChangeRowsAsync(VendorDbContext db, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var customer = new VendorCustomer
        {
            Id = Guid.NewGuid(),
            CustomerNumber = "DSC-" + Guid.NewGuid().ToString("N")[..12],
            LegalName = "Direct Status Customer",
            DisplayName = "Direct Status",
            Status = "Active",
            NationalId = "0012345678",
            NationalCode = "1234567890",
            Email = "direct@example.invalid",
            Phone = "+31123456789",
            Address = "Direct status address",
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };
        var installation = new VendorInstallation
        {
            Id = Guid.NewGuid(),
            CustomerId = customer.Id,
            InstallationCode = "INS-DIRECT-" + Guid.NewGuid().ToString("N")[..8],
            Name = "Direct Status Installation",
            Environment = "Production",
            DeploymentType = "Dedicated",
            Status = "Active",
            CreatedAtUtc = now
        };
        db.Customers.Add(customer);
        db.Installations.Add(installation);
        await db.SaveChangesAsync(ct);

        var customerRowVersion = Convert.ToBase64String((await db.Customers.AsNoTracking()
            .SingleAsync(item => item.Id == customer.Id, ct)).RowVersion);
        var installationRowVersion = Convert.ToBase64String((await db.Installations.AsNoTracking()
            .SingleAsync(item => item.Id == installation.Id, ct)).RowVersion);
        return (customer.Id, installation.Id, customerRowVersion, installationRowVersion);
    }

    private static async Task<VendorCustomer> ReadCustomerStatusAsync(
        WebApplicationFactory<Program> factory, Guid customerId, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        return await db.Customers.AsNoTracking().SingleAsync(item => item.Id == customerId, ct);
    }

    private static async Task<string> ReadCustomerRowVersionAsync(
        WebApplicationFactory<Program> factory, Guid customerId, CancellationToken ct)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
        return Convert.ToBase64String((await db.Customers.AsNoTracking()
            .SingleAsync(item => item.Id == customerId, ct)).RowVersion);
    }

    private static async Task<string> AntiforgeryAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct)).RootElement.Clone();
        var token = json.GetProperty("requestToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        return token!;
    }

    private static async Task<HttpResponseMessage> SendPostAsync(
        HttpClient client, string path, object body, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (token is not null)
            request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", token);
        return await client.SendAsync(request, ct);
    }

    private static async Task SignInAsync(
        HttpClient client, string userName, string password, WebApplicationFactory<Program> factory, CancellationToken ct)
    {
        var token = await AntiforgeryAsync(client, ct);
        using var passwordResponse = await SendPostAsync(client, "/api/auth/password",
            new { userName, password }, token, ct);
        Assert.Equal(HttpStatusCode.OK, passwordResponse.StatusCode);

        string authenticatorKey;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
            var user = await users.FindByNameAsync(userName);
            Assert.NotNull(user);
            authenticatorKey = (await users.GetAuthenticatorKeyAsync(user!))!;
        }

        var verifyToken = await AntiforgeryAsync(client, ct);
        using var verifyResponse = await SendPostAsync(client, "/api/auth/totp/verify",
            new { code = GenerateTotpCode(authenticatorKey) }, verifyToken, ct);
        Assert.Equal(HttpStatusCode.OK, verifyResponse.StatusCode);
    }

    private static string GenerateTotpCode(string base32Secret)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var normalized = base32Secret.Trim().TrimEnd('=').ToUpperInvariant();
        var secret = new List<byte>(normalized.Length * 5 / 8);
        var buffer = 0;
        var bitsInBuffer = 0;
        foreach (var character in normalized)
        {
            var value = alphabet.IndexOf(character);
            if (value < 0) throw new InvalidOperationException("The persisted authenticator key is not valid Base32.");
            buffer = (buffer << 5) | value;
            bitsInBuffer += 5;
            if (bitsInBuffer >= 8)
            {
                bitsInBuffer -= 8;
                secret.Add((byte)((buffer >> bitsInBuffer) & 0xff));
            }
        }

        Span<byte> counter = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(counter, DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30);
        using var hmac = new HMACSHA1(secret.ToArray());
        var hash = hmac.ComputeHash(counter.ToArray());
        var offset = hash[^1] & 0x0f;
        var binaryCode = ((hash[offset] & 0x7f) << 24) | ((hash[offset + 1] & 0xff) << 16) |
            ((hash[offset + 2] & 0xff) << 8) | (hash[offset + 3] & 0xff);
        return (binaryCode % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static async Task CreateDatabaseAsync(string configuredConnection, string databaseName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(configuredConnection) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"CREATE DATABASE [{databaseName}]";
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task DropDatabaseAsync(string configuredConnection, string databaseName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(configuredConnection) { InitialCatalog = "master" }.ConnectionString;
        await using var connection = new SqlConnection(master);
        await connection.OpenAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "IF DB_ID(@databaseName) IS NOT NULL BEGIN ALTER DATABASE [" + databaseName +
            "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + databaseName + "]; END;";
        command.Parameters.AddWithValue("@databaseName", databaseName);
        await command.ExecuteNonQueryAsync(ct);
    }
}
