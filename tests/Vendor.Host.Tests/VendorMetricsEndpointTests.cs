using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Auditing;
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
/// Operational metrics overview endpoint: anonymous access is rejected and the aggregate
/// counters are computed from real persisted rows on SQL Server (CI-gated). Only aggregate
/// counts and timestamps are exposed; no per-customer identity, payload content or secret.
/// </summary>
public sealed class VendorMetricsEndpointTests
{
    [Fact]
    public async Task AnonymousCallerCannotReadVendorMetricsOverview()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var factory = new WebApplicationFactory<Program>();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost")
        });

        using var response = await client.GetAsync("/api/vendor/metrics/overview", cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task MetricsOverview_ComputesAggregateCountersFromRealRows_OnSqlServer()
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var baseConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(baseConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor metrics overview integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor metrics overview integration tests.");
            return;
        }

        var databaseName = "FaranouVendorMetrics_" + Guid.NewGuid().ToString("N");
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

            var now = DateTimeOffset.UtcNow;
            var operatorPassword = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) + "aA1!";
            await using (var setupScope = factory.Services.CreateAsyncScope())
            {
                var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Database.MigrateAsync(cancellationToken);

                var activeCustomer = new VendorCustomer
                {
                    Id = Guid.NewGuid(),
                    CustomerNumber = "MET-" + Guid.NewGuid().ToString("N")[..12],
                    LegalName = "Metrics Active Customer",
                    DisplayName = "Metrics Active",
                    Status = "Active",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                };
                db.Customers.Add(activeCustomer);
                db.Customers.Add(new VendorCustomer
                {
                    Id = Guid.NewGuid(),
                    CustomerNumber = "MET-" + Guid.NewGuid().ToString("N")[..12],
                    LegalName = "Metrics Suspended Customer",
                    DisplayName = "Metrics Suspended",
                    Status = "Suspended",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                var installation = new VendorInstallation
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    InstallationCode = "INS-" + Guid.NewGuid().ToString("N")[..12],
                    Name = "Metrics Installation",
                    Environment = "Production",
                    Status = "Active",
                    CreatedAtUtc = now
                };
                db.Installations.Add(installation);
                var issuedTermLicense = new VendorLicense
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    InstallationId = installation.Id,
                    LicenseNumber = "LIC-" + Guid.NewGuid().ToString("N")[..12],
                    ProductCode = "FARANOU",
                    Status = "Issued",
                    LicenseKind = "term",
                    MaxCompanies = 1,
                    ValidFromUtc = now.AddDays(-10),
                    ValidUntilUtc = now.AddDays(10),
                    CreatedAtUtc = now
                };
                db.Licenses.Add(issuedTermLicense);
                db.Licenses.Add(new VendorLicense
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    LicenseNumber = "LIC-" + Guid.NewGuid().ToString("N")[..12],
                    ProductCode = "FARANOU",
                    Status = "Issued",
                    LicenseKind = "term",
                    MaxCompanies = 1,
                    ValidFromUtc = now.AddDays(-40),
                    ValidUntilUtc = now.AddDays(-1),
                    CreatedAtUtc = now.AddDays(-40)
                });
                db.Licenses.Add(new VendorLicense
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    LicenseNumber = "LIC-" + Guid.NewGuid().ToString("N")[..12],
                    ProductCode = "FARANOU",
                    Status = "Draft",
                    LicenseKind = "perpetual",
                    MaxCompanies = 1,
                    ValidFromUtc = now,
                    CreatedAtUtc = now
                });

                var order = new VendorSalesOrder
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    OrderNumber = "ORD-" + Guid.NewGuid().ToString("N")[..12],
                    TotalAmount = 500m,
                    CurrencyCode = "EUR",
                    CreatedAtUtc = now
                };
                db.SalesOrders.Add(order);
                db.Set<VendorSalesOrderLine>().Add(new VendorSalesOrderLine
                {
                    Id = Guid.NewGuid(),
                    OrderId = order.Id,
                    ProductCode = "FARANOU",
                    Quantity = 1,
                    UnitAmount = 500m,
                    LineAmount = 500m,
                    LicenseId = issuedTermLicense.Id,
                    CreatedAtUtc = now
                });
                db.PaymentRecords.Add(new VendorPaymentRecord
                {
                    Id = Guid.NewGuid(),
                    OrderId = order.Id,
                    Amount = 100m,
                    CurrencyCode = "EUR",
                    Method = "bank-transfer",
                    Status = VendorPaymentRecord.StatusRecorded,
                    CreatedAtUtc = now
                });

                db.ProvisioningRequests.Add(new VendorProvisioningRequest
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    InstallationId = installation.Id,
                    RequestId = Guid.NewGuid().ToString("N"),
                    Nonce = Guid.NewGuid().ToString("N"),
                    PayloadJson = "{}",
                    PayloadSha256 = new string('0', 64),
                    Status = "AwaitingSigner",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                db.ProvisioningRequests.Add(new VendorProvisioningRequest
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    InstallationId = installation.Id,
                    RequestId = Guid.NewGuid().ToString("N"),
                    Nonce = Guid.NewGuid().ToString("N"),
                    PayloadJson = "{}",
                    PayloadSha256 = new string('1', 64),
                    Status = "Confirmed",
                    SignedAtUtc = now,
                    ConfirmedAtUtc = now,
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });

                var amendmentOrderLineId = Guid.NewGuid();
                db.LicenseAmendmentRequests.Add(new VendorLicenseAmendmentRequest
                {
                    Id = Guid.NewGuid(),
                    CustomerId = activeCustomer.Id,
                    LicenseId = issuedTermLicense.Id,
                    OrderId = order.Id,
                    OrderLineId = amendmentOrderLineId,
                    Kind = "maxCompanies",
                    Status = VendorLicenseAmendmentRequest.StatusDelivered,
                    RequestedByUserId = Guid.NewGuid(),
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });
                // The amendment foreign keys require a matching order line row.
                db.Set<VendorSalesOrderLine>().Add(new VendorSalesOrderLine
                {
                    Id = amendmentOrderLineId,
                    OrderId = order.Id,
                    ProductCode = "FARANOU-ADDON",
                    Quantity = 1,
                    UnitAmount = 0m,
                    LineAmount = 0m,
                    LicenseId = issuedTermLicense.Id,
                    CreatedAtUtc = now
                });

                db.ApprovalRequests.Add(new VendorApprovalRequest
                {
                    Id = Guid.NewGuid(),
                    ResourceType = "customer",
                    ResourceId = activeCustomer.Id,
                    TargetStatus = "Suspended",
                    ExpectedResourceRowVersion = [0, 0, 0, 0, 0, 0, 0, 1],
                    RequestedByUserId = Guid.NewGuid(),
                    RequestedAtUtc = now,
                    Status = "Pending"
                });
                var seededAuditEvent = new VendorAuditEvent
                {
                    Id = Guid.NewGuid(),
                    ActionCode = "vendor.metrics.test-seed",
                    SubjectType = "test",
                    SubjectId = activeCustomer.Id.ToString("D"),
                    CorrelationId = Guid.NewGuid().ToString("N"),
                    OccurredAtUtc = now.AddMinutes(-1),
                    PreviousHash = VendorAuditChainVerifier.GenesisHash,
                    HashVersion = 1
                };
                seededAuditEvent.EventHash = VendorAuditChainVerifier.ComputeEventHash(seededAuditEvent);
                db.AuditEvents.Add(seededAuditEvent);
                await db.SaveChangesAsync(cancellationToken);

                await CreateOperatorAsync(
                    setupScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>(),
                    setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>(),
                    operatorPassword);
            }

            using (var operatorSession = new MetricsTestAdmin(factory, operatorPassword))
            {
                using var response = await operatorSession.Client.GetAsync(
                    "/api/vendor/metrics/overview", cancellationToken);
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.True(response.Headers.CacheControl?.NoStore == true,
                    "The operational metrics response must not be stored by browsers or intermediaries.");

                var payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
                Assert.Equal(2, payload.GetProperty("customersTotal").GetInt32());
                Assert.Equal(1, payload.GetProperty("customersActive").GetInt32());
                Assert.Equal(1, payload.GetProperty("installationsActive").GetInt32());
                Assert.Equal(2, payload.GetProperty("licensesIssued").GetInt32());
                Assert.Equal(1, payload.GetProperty("licensesDraft").GetInt32());
                Assert.Equal(1, payload.GetProperty("licensesExpiringSoon").GetInt32());
                Assert.Equal(1, payload.GetProperty("licensesExpired").GetInt32());
                Assert.Equal(1, payload.GetProperty("provisioningAwaitingSigner").GetInt32());
                Assert.Equal(0, payload.GetProperty("provisioningPendingDelivery").GetInt32());
                Assert.Equal(1, payload.GetProperty("provisioningConfirmed").GetInt32());
                Assert.Equal(0, payload.GetProperty("provisioningFailed").GetInt32());
                Assert.Equal(0, payload.GetProperty("amendmentsIssued").GetInt32());
                Assert.Equal(1, payload.GetProperty("amendmentsDelivered").GetInt32());
                Assert.Equal(1, payload.GetProperty("paymentsAwaitingDecision").GetInt32());
                Assert.Equal(1, payload.GetProperty("approvalsPending").GetInt32());

                var lastAudit = payload.GetProperty("lastAuditEventAtUtc").GetDateTimeOffset();
                Assert.True(lastAudit > now.AddMinutes(-5), $"lastAuditEventAtUtc={lastAudit:O}");
            }
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, cancellationToken);
        }
    }

    private static async Task CreateOperatorAsync(
        UserManager<VendorAdminUser> users,
        RoleManager<IdentityRole<Guid>> roles,
        string password)
    {
        var role = new IdentityRole<Guid>("metrics-" + Guid.NewGuid().ToString("N")[..8]) { Id = Guid.NewGuid() };
        Assert.True((await roles.CreateAsync(role)).Succeeded);
        Assert.True((await roles.AddClaimAsync(role,
            new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.CustomersRead))).Succeeded);

        var user = new VendorAdminUser
        {
            UserName = "metrics-" + Guid.NewGuid().ToString("N"),
            Email = Guid.NewGuid().ToString("N") + "@example.invalid",
            EmailConfirmed = true,
            IsEnabled = true,
            MustChangePassword = false,
            CreatedAtUtc = DateTimeOffset.UtcNow
        };
        Assert.True((await users.CreateAsync(user, password)).Succeeded);
        Assert.True((await users.AddToRoleAsync(user, role.Name!)).Succeeded);
        Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
        Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);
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
        command.CommandText = $"IF DB_ID(@databaseName) IS NOT NULL BEGIN ALTER DATABASE [" + databaseName +
            "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + databaseName + "]; END;";
        command.Parameters.AddWithValue("@databaseName", databaseName);
        await command.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Signed-in administrator with cookie session and TOTP (same flow as sales cycle tests).</summary>
    private sealed class MetricsTestAdmin : IDisposable
    {
        public HttpClient Client { get; }

        private readonly WebApplicationFactory<Program> factory;
        private readonly string password;
        private readonly string userName;

        public MetricsTestAdmin(WebApplicationFactory<Program> factory, string password)
        {
            this.factory = factory;
            this.password = password;
            Client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri("https://localhost"),
                HandleCookies = true
            });
            userName = ResolveUserNameAsync().GetAwaiter().GetResult();
            SignInAsync().GetAwaiter().GetResult();
        }

        public void Dispose() => Client.Dispose();

        private async Task<string> ResolveUserNameAsync()
        {
            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await db.Users.AsNoTracking().Where(user => user.UserName!.StartsWith("metrics-"))
                .Select(user => user.UserName!).SingleAsync();
        }

        private async Task<string> AntiforgeryAsync()
        {
            using var response = await Client.GetAsync("/api/auth/antiforgery");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();
            return json.GetProperty("requestToken").GetString()!;
        }

        private async Task<HttpResponseMessage> SendPostAsync(string path, object body, string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.TryAddWithoutValidation("X-CSRF-TOKEN", token);
            return await Client.SendAsync(request);
        }

        private async Task SignInAsync()
        {
            var token = await AntiforgeryAsync();
            using var passwordResponse = await SendPostAsync(
                "/api/auth/password", new { userName, password }, token);
            Assert.Equal(HttpStatusCode.OK, passwordResponse.StatusCode);

            string authenticatorKey;
            await using var scope = factory.Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
            var user = await users.FindByNameAsync(userName);
            Assert.NotNull(user);
            authenticatorKey = (await users.GetAuthenticatorKeyAsync(user!))!;

            var verifyToken = await AntiforgeryAsync();
            using var verifyResponse = await SendPostAsync(
                "/api/auth/totp/verify", new { code = GenerateTotpCode(authenticatorKey) }, verifyToken);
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
    }
}
