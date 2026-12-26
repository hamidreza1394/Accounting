using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Faranou.Vendor.Persistence;
using Faranou.Vendor.Persistence.Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Archiving a customer (removal from the active customer list, D-171): every record survives, the
/// only refusal is the persisted installation confirmation, and the explicit confirmation operation
/// works exactly once from validated evidence. Shares the partial harness of
/// <see cref="VendorCustomerMutationHttpIntegrationTests"/>.
/// </summary>
public sealed partial class VendorCustomerMutationHttpIntegrationTests
{
    [Fact]
    public async Task CustomerArchiveLeavesTheActiveListKeepsRecordsAndStillNamesTheCustomerInTheQueue()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorCustomerArchive_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            await using var factory = CreateSetupFactory(testConnection, configureServices: null);
            await MigrateSetupDatabaseAsync(factory, ct);
            var permissions = SetupAdminPermissions
                .Concat([VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.ApprovalsRequest])
                .Distinct().ToArray();
            var adminUserName = await SeedSetupUserAsync(factory, "custarc-admin-", permissions);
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
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal(2, json.RootElement.GetProperty("items").GetArrayLength());
            }

            // D-171: a pending approval no longer blocks removal from the active list; the records
            // it points at survive the archive, so the queue can still decide it afterwards.
            var waiting = await CreateCustomer("Waiting For Approval");
            using (var response = await PostWithTokenAsync(client, "/api/vendor/approvals/status-change",
                new { resourceType = "customer", resourceId = waiting.Id, targetStatus = "Suspended", rowVersion = waiting.RowVersion },
                token, ct))
                Assert.True(response.IsSuccessStatusCode, response.StatusCode.ToString());
            using (var response = await PostWithTokenAsync(client, $"/api/vendor/customers/{waiting.Id}/delete",
                new { rowVersion = waiting.RowVersion }, token, ct))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.True(await db.ApprovalRequests.AnyAsync(
                    value => value.ResourceType == "customer" && value.ResourceId == waiting.Id && value.Status == "Pending", ct));
            }

            using (var response = await PostWithTokenAsync(client, $"/api/vendor/customers/{mistake.Id}/delete",
                new { rowVersion = mistake.RowVersion }, token, ct))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            using (var response = await client.GetAsync("/api/vendor/customers/", ct))
            {
                using var json = await ReadJsonAsync(response, ct);
                Assert.DoesNotContain(json.RootElement.GetProperty("items").EnumerateArray(),
                    item => item.GetProperty("id").GetGuid() == mistake.Id);
            }
            // History stays reachable by id, flagged as archived, and archiving twice is refused.
            using (var response = await client.GetAsync($"/api/vendor/customers/{mistake.Id}", ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                using var json = await ReadJsonAsync(response, ct);
                Assert.Equal("Archived", json.RootElement.GetProperty("status").GetString());
            }
            // The first archive changed the row version, so the repeated request must send the
            // CURRENT one: otherwise it is refused as stale and never reaches the already-archived
            // answer this assertion is about.
            string archivedVersion;
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                archivedVersion = Convert.ToBase64String((await db.Customers.AsNoTracking()
                    .SingleAsync(value => value.Id == mistake.Id, ct)).RowVersion);
            }
            Assert.NotEqual(mistake.RowVersion, archivedVersion);
            using (var response = await PostWithTokenAsync(client, $"/api/vendor/customers/{mistake.Id}/delete",
                new { rowVersion = archivedVersion }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_already_archived", ct);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    [Fact]
    public async Task CustomerArchiveKeepsEveryRecordAndOnlyAConfirmedInstallationRefusesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorCustomerArchive2_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            // Revocation of an archived customer's license must keep working, so the archive host
            // gets a real offline-revocation signer plus its trust entry (otherwise the decision
            // fails closed for the wrong reason).
            using var revocationKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await using var factory = CreateSetupFactory(testConnection, services =>
            {
                services.RemoveAll<IOfflineRevocationSigningProvider>();
                services.AddSingleton<IOfflineRevocationSigningProvider>(new ArchiveRevocationSigner(revocationKey));
            }).WithWebHostBuilder(webHost =>
            {
                webHost.UseSetting("OfflineRevocationSigningTrust:Keys:0:KeyId", ArchiveRevocationSigner.KeyId);
                webHost.UseSetting("OfflineRevocationSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64",
                    Convert.ToBase64String(revocationKey.ExportSubjectPublicKeyInfo()));
            });
            await MigrateSetupDatabaseAsync(factory, ct);
            var adminName = await SeedSetupUserAsync(factory, "custarc-full-", SetupAdminPermissions);
            var readerName = await SeedSetupUserAsync(factory, "custarc-reader-", [VendorPermissionCatalog.CustomersRead]);
            var installerName = await SeedSetupUserAsync(factory, "custarc-inst-",
                [VendorPermissionCatalog.CustomersRead, VendorPermissionCatalog.InstallationsManage,
                 VendorPermissionCatalog.InstallationsRead, VendorPermissionCatalog.LicensesIssue,
                 VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.ApprovalsReview]);
            using var admin = CreateSetupClient(factory);
            var adminToken = await SignInForSetupAsync(factory, admin, adminName, ct);
            using var reader = CreateSetupClient(factory, "198.51.100.12");
            var readerToken = await SignInForSetupAsync(factory, reader, readerName, ct);
            using var installer = CreateSetupClient(factory, "198.51.100.13");
            var installerToken = await SignInForSetupAsync(factory, installer, installerName, ct);

            var sequence = 0;
            async Task<Unfinished> Seed(Action<VendorDbContext, Unfinished>? extra = null)
            {
                var number = $"ARC-{++sequence}";
                var now = DateTimeOffset.UtcNow;
                var customer = SeedCustomer(number);
                var installation = SeedInstallation(customer.Id, number + "-INS");
                var contract = new VendorContract
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, ContractNumber = number + "-C", Status = "Draft",
                    StartsAtUtc = now.AddDays(-1), CurrencyCode = "EUR", CreatedAtUtc = now
                };
                var license = SeedLicense(customer.Id, installation.Id, number + "-LIC", "perpetual", null);
                license.Status = "Issued";
                license.LastIssuedSequence = 1;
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
                // Archival keeps license subjects too (the counts below expect one per customer);
                // without this seed the first count assertion compares against zero.
                db.LicenseSubjects.Add(new VendorLicenseSubject
                {
                    Id = Guid.NewGuid(), CustomerId = customer.Id, SubjectReference = number + "-SUB",
                    SubjectKind = LicenseSubjectKinds.Individual, Descriptor = "Individual",
                    Status = "Active", CreatedAtUtc = now
                });
                db.SignedLicenseEnvelopes.Add(SignedEnvelope(license, installation.Id, now.AddDays(10)));
                db.ProvisioningRequests.Add(SeedAppliedProvisioning(customer.Id, installation.Id, license.Id));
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

            async Task<HttpResponseMessage> Archive(HttpClient client, string csrf, Guid id, string? rowVersion = null)
            {
                if (rowVersion is null)
                {
                    using var scope = factory.Services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                    rowVersion = Convert.ToBase64String((await db.Customers.AsNoTracking().SingleAsync(value => value.Id == id, ct)).RowVersion);
                }
                return await PostWithTokenAsync(client, $"/api/vendor/customers/{id}/delete", new { rowVersion }, csrf, ct);
            }

            async Task<HttpResponseMessage> Confirm(HttpClient client, string csrf, Guid id, string? rowVersion = null)
            {
                if (rowVersion is null)
                {
                    using var scope = factory.Services.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                    rowVersion = Convert.ToBase64String((await db.Customers.AsNoTracking().SingleAsync(value => value.Id == id, ct)).RowVersion);
                }
                return await PostWithTokenAsync(client, $"/api/vendor/customers/{id}/confirm-lock-installation",
                    new { rowVersion }, csrf, ct);
            }

            // Issued lock, signed envelope, delivered provisioning and an operational command no
            // longer keep the customer: the archive removes it from the active list and KEEPS every
            // record (D-171 §3.1).
            var issued = await Seed((db, seeded) => db.OperationalCommands.Add(new VendorOperationalCommand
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
            using (var response = await Archive(admin, adminToken, issued.Customer.Id))
                Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(ct));
            Assert.Equal(untouched, await CountsAsync(issued.Customer.Id));
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.True(await db.SignedLicenseEnvelopes.AnyAsync(value => value.LicenseId == issued.License.Id, ct));
                Assert.True(await db.ProvisioningRequests.AnyAsync(value => value.CustomerId == issued.Customer.Id, ct));
                Assert.True(await db.OperationalCommands.AnyAsync(value => value.CustomerId == issued.Customer.Id, ct));
                var archived = await db.Customers.AsNoTracking().SingleAsync(value => value.Id == issued.Customer.Id, ct);
                Assert.Equal("Archived", archived.Status);
                // The archive event, and never a dependent-deleted one.
                Assert.Equal(1, await db.AuditEvents.CountAsync(value =>
                    value.ActionCode == "vendor.customer.archived" && value.SubjectId == issued.Customer.Id.ToString("D"), ct));
                Assert.Equal(0, await db.AuditEvents.CountAsync(
                    value => value.ActionCode == "vendor.customer.dependent-deleted", ct));
            }

            // A registration history survives: a pending review, a rejected identity and a consumed
            // request ledger row all stay (D-171 §3.3 A–H).
            var reviewed = await Seed((db, seeded) =>
            {
                db.InstallationRegistrations.Add(SeedRegistration(seeded.Customer.CustomerNumber,
                    seeded.Installation.InstallationCode, 1, VendorInstallationRegistrationStatuses.PendingReview, "PendingReview"));
                db.InstallationRegistrations.Add(SeedRegistration(seeded.Customer.CustomerNumber,
                    seeded.Installation.InstallationCode, 2, VendorInstallationRegistrationStatuses.Rejected, "Rejected"));
                db.InstallationRegistrationConsumedRequests.Add(new VendorInstallationRegistrationConsumedRequest
                {
                    RequestId = Guid.NewGuid().ToString("D"), Nonce = Guid.NewGuid().ToString("N"),
                    RequestJsonSha256 = new string('0', 64), InstallationId = seeded.Installation.InstallationCode,
                    CustomerReference = seeded.Customer.CustomerNumber, Decision = "Accepted",
                    ResponseJson = "{}", SignatureBase64 = "AA==", ResponseKeyId = "key-1",
                    ConsumedAtUtc = DateTimeOffset.UtcNow
                });
            });
            using (var response = await Archive(admin, adminToken, reviewed.Customer.Id))
                Assert.True(response.StatusCode == HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync(ct));
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var number = reviewed.Customer.CustomerNumber;
                Assert.Equal(2, await db.InstallationRegistrations.CountAsync(
                    value => value.CustomerReference == number &&
                        (value.Status == VendorInstallationRegistrationStatuses.PendingReview ||
                         value.Status == VendorInstallationRegistrationStatuses.Rejected), ct));
                Assert.Equal(1, await db.InstallationRegistrationConsumedRequests.CountAsync(
                    value => value.CustomerReference == number, ct));
            }

            // Confirmation without validated evidence is refused and writes nothing.
            var noEvidence = await Seed();
            using (var response = await Confirm(admin, adminToken, noEvidence.Customer.Id))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "installation_evidence_missing", ct);
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var unconfirmed = await db.Customers.AsNoTracking().SingleAsync(value => value.Id == noEvidence.Customer.Id, ct);
                Assert.Null(unconfirmed.LockInstallationConfirmedAtUtc);
            }

            // Valid evidence (an accepted registration baseline) lets the operator confirm; the
            // confirmation is idempotent and the evidence row is never modified.
            var confirmed = await Seed((db, seeded) => db.InstallationRegistrations.Add(
                SeedRegistration(seeded.Customer.CustomerNumber, seeded.Installation.InstallationCode, 1,
                    VendorInstallationRegistrationStatuses.Current, "Accepted")));
            string originalVersion;
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                originalVersion = Convert.ToBase64String((await db.Customers.AsNoTracking()
                    .SingleAsync(value => value.Id == confirmed.Customer.Id, ct)).RowVersion);
            }
            using (var response = await Confirm(installer, installerToken, confirmed.Customer.Id))
            {
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
                using var json = await ReadJsonAsync(response, ct);
                Assert.True(json.RootElement.GetProperty("confirmed").GetBoolean());
                Assert.False(json.RootElement.GetProperty("alreadyConfirmed").GetBoolean());
            }
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var row = await db.Customers.AsNoTracking().SingleAsync(value => value.Id == confirmed.Customer.Id, ct);
                Assert.NotNull(row.LockInstallationConfirmedAtUtc);
                Assert.Equal(confirmed.Installation.InstallationCode, row.LockInstallationConfirmedInstallationId);
                Assert.Equal(1, await db.AuditEvents.CountAsync(value =>
                    value.ActionCode == "vendor.customer.installation-confirmed" &&
                    value.SubjectId == confirmed.Customer.Id.ToString("D"), ct));
            }
            Guid registrationId;
            using (var scope = factory.Services.CreateScope())
            {
                registrationId = (await scope.ServiceProvider.GetRequiredService<VendorDbContext>()
                    .InstallationRegistrations.AsNoTracking()
                    .SingleAsync(value => value.CustomerReference == confirmed.Customer.CustomerNumber, ct)).Id;
            }
            using (var response = await Confirm(installer, installerToken, confirmed.Customer.Id))
            {
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
                using var json = await ReadJsonAsync(response, ct);
                Assert.True(json.RootElement.GetProperty("alreadyConfirmed").GetBoolean());
                Assert.Equal(registrationId, json.RootElement.GetProperty("registrationId").GetGuid());
            }
            // An exact retry whose answer was lost still sends the ORIGINAL row version. The
            // confirmation itself changed that version, so a version check ahead of the stored
            // answer would turn the retry into 409 stale_row_version and hide the recorded fact.
            using (var response = await Confirm(installer, installerToken, confirmed.Customer.Id, originalVersion))
            {
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
                using var json = await ReadJsonAsync(response, ct);
                Assert.True(json.RootElement.GetProperty("alreadyConfirmed").GetBoolean());
                Assert.Equal(registrationId, json.RootElement.GetProperty("registrationId").GetGuid());
            }
            // A confirmation request that would create a new fact is still refused as stale.
            using (var response = await Confirm(installer, installerToken, noEvidence.Customer.Id,
                Convert.ToBase64String(new byte[8])))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "stale_row_version", ct);
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal(1, await db.AuditEvents.CountAsync(value =>
                    value.ActionCode == "vendor.customer.installation-confirmed" &&
                    value.SubjectId == confirmed.Customer.Id.ToString("D"), ct));
            }

            // The confirmed installation makes the archive impossible — even after the license is
            // revoked and the subscription/support window has expired (D-171 §3.2).
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                await db.Licenses.Where(value => value.Id == confirmed.License.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(value => value.Status, "Revoked"));
                // Only a term license may carry an expiry (CK_VendorLicenses_KindExpiry); the seeded
                // license is perpetual, so its "expired window" is the ended contract below.
                await db.Licenses.Where(value => value.Id == confirmed.License.Id &&
                        value.LicenseKind == "term")
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(value => value.ValidUntilUtc, DateTimeOffset.UtcNow.AddDays(-1)));
                await db.Contracts.Where(value => value.CustomerId == confirmed.Customer.Id)
                    .ExecuteUpdateAsync(set => set.SetProperty(value => value.EndsAtUtc, DateTimeOffset.UtcNow.AddDays(-1)));
            }
            using (var response = await Archive(admin, adminToken, confirmed.Customer.Id))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_has_confirmed_installation", ct);
            Assert.Equal(untouched, await CountsAsync(confirmed.Customer.Id));

            // Mismatched evidence is not evidence: a registration naming another customer's number
            // and installation never confirms this one.
            var mismatched = await Seed((db, seeded) => db.InstallationRegistrations.Add(
                SeedRegistration("OTHER-" + seeded.Customer.CustomerNumber, "FOREIGN-INSTALLATION", 1,
                    VendorInstallationRegistrationStatuses.Current, "Accepted")));
            using (var response = await Confirm(admin, adminToken, mismatched.Customer.Id))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "installation_evidence_missing", ct);

            // The action without the installation permission is refused; a reader cannot archive.
            var guarded = await Seed();
            using (var response = await Confirm(reader, readerToken, guarded.Customer.Id))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using (var response = await Archive(reader, readerToken, guarded.Customer.Id))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

            // An archived customer cannot receive new licenses, installations or provisioning.
            var archivedTarget = await Seed();
            using (var response = await Archive(admin, adminToken, archivedTarget.Customer.Id))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            using (var response = await PostWithTokenAsync(admin, "/api/vendor/licenses/",
                new
                {
                    customerId = archivedTarget.Customer.Id, installationId = archivedTarget.Installation.Id,
                    productCode = "FARANOU-BASE", licenseKind = "perpetual", maxCompanies = 1,
                    subsystems = new[] { "finance" }, validFromUtc = DateTimeOffset.UtcNow
                }, adminToken, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_archived", ct);
            using (var response = await PostWithTokenAsync(admin, "/api/vendor/installations/",
                new { customerId = archivedTarget.Customer.Id, name = "late", deploymentType = "Dedicated" }, adminToken, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_archived", ct);
            using (var response = await PostWithTokenAsync(admin, "/api/vendor/provisioning-requests",
                new
                {
                    requestId = Guid.NewGuid(), customerId = archivedTarget.Customer.Id,
                    installationId = archivedTarget.Installation.Id, licenseId = archivedTarget.License.Id,
                    companyName = "late", companyType = "independent", initialAdminUserName = "admin1",
                    initialAdminEmail = "admin1@example.com", subsystems = new[] { "finance" },
                    fiscalPeriodTitle = "1405", fiscalPeriodStartDate = "2026-03-21",
                    fiscalPeriodEndDate = "2027-03-20"
                }, adminToken, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_archived", ct);
            Assert.Equal(untouched, await CountsAsync(archivedTarget.Customer.Id));

            // Revocation of an archived customer's issued license still works (D-171 §3.3 A).
            var revocable = await Seed();
            using (var response = await Archive(admin, adminToken, revocable.Customer.Id))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            Guid approvalId;
            string approvalVersion;
            using (var response = await PostWithTokenAsync(installer, $"/api/vendor/licenses/{revocable.License.Id}/approval-request",
                new { action = "revoke", rowVersion = Convert.ToBase64String(revocable.License.RowVersion) }, installerToken, ct))
            {
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
                using var json = await ReadJsonAsync(response, ct);
                approvalId = json.RootElement.GetProperty("id").GetGuid();
                approvalVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }
            using (var response = await PostWithTokenAsync(installer, $"/api/vendor/approvals/{approvalId}/decision",
                new { decision = "Approved", rowVersion = approvalVersion }, installerToken, ct))
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
            using (var scope = factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal(1, await db.SignedRevocationSnapshots.CountAsync(
                    value => value.TriggeringLicenseId == revocable.License.Id, ct));
            }

            // Stale row versions and wrong methods behave as everywhere else.
            var target = await Seed();
            using (var response = await Archive(admin, adminToken, target.Customer.Id, Convert.ToBase64String(new byte[8])))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "stale_row_version", ct);
            Assert.Equal(untouched, await CountsAsync(target.Customer.Id));
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    /// <summary>
    /// D-171 §3.1: work accepted while the customer was active completes after the archive. The
    /// full sequence — register a valid request, open its approval, archive the customer, sign the
    /// accepted request, deliver the signed package, then replay the request — must succeed, and the
    /// replay must return the stored answer byte-for-byte. A NEW request for the archived customer
    /// is still refused.
    /// </summary>
    [Fact]
    public async Task AcceptedProvisioningRequestSignsDeliversAndReplaysAfterTheCustomerWasArchived()
    {
        var ct = TestContext.Current.CancellationToken;
        if (SetupSqlServerConnection() is not { } baseConnection) return;
        var databaseName = "FaranouVendorArchiveProvisioning_" + Guid.NewGuid().ToString("N");
        var testConnection = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(baseConnection, databaseName, ct);
        try
        {
            using var licenseSigningKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            await using var factory = CreateSetupFactory(testConnection, services =>
            {
                services.RemoveAll<IProvisioningSigningProvider>();
                services.RemoveAll<ProvisioningPackageSigningTrustStore>();
                services.AddSingleton<FixedProvisioningSigningProvider>(_ => new FixedProvisioningSigningProvider());
                services.AddSingleton<IProvisioningSigningProvider>(
                    provider => provider.GetRequiredService<FixedProvisioningSigningProvider>());
                services.AddSingleton(provider =>
                {
                    var signer = provider.GetRequiredService<FixedProvisioningSigningProvider>();
                    return new ProvisioningPackageSigningTrustStore(
                    [
                        new ProvisioningPackageSigningTrustedKeyOptions
                        {
                            KeyId = FixedProvisioningSigningProvider.KeyId,
                            PublicKeySubjectPublicKeyInfoBase64 =
                                Convert.ToBase64String(signer.ExportPublicKey())
                        }
                    ]);
                });
            }).WithWebHostBuilder(webHost =>
            {
                webHost.ConfigureAppConfiguration((_, configuration) =>
                    configuration.AddInMemoryCollection(new Dictionary<string, string?>
                    {
                        ["Licensing:TrustedSigningKeys:test-license-key:PublicKeySubjectPublicKeyInfoBase64"] =
                            Convert.ToBase64String(licenseSigningKey.ExportSubjectPublicKeyInfo())
                    }));
            });
            await MigrateSetupDatabaseAsync(factory, ct);
            var permissions = SetupAdminPermissions
                .Concat([VendorPermissionCatalog.ApprovalsRead, VendorPermissionCatalog.ApprovalsRequest,
                    VendorPermissionCatalog.ApprovalsReview])
                .Distinct().ToArray();
            var adminUserName = await SeedSetupUserAsync(factory, "archprov-admin-", permissions);
            using var client = CreateSetupClient(factory);
            var token = await SignInForSetupAsync(factory, client, adminUserName, ct);

            // Seed an active customer with an active installation and an issued, really signed
            // license envelope (the resolver verifies the envelope against the trusted key).
            var now = DateTimeOffset.UtcNow;
            var customer = SeedCustomer("ARCH-PROV");
            var installation = SeedInstallation(customer.Id, "ARCH-PROV-INS");
            var license = SeedLicense(customer.Id, installation.Id, "ARCH-PROV-LIC", "perpetual", null);
            license.Status = "Issued";
            license.LastIssuedSequence = 1;
            license.MaxCompanies = 10;
            license.SubsystemsJson = "[\"finance\",\"sales\"]";
            license.GraceDays = 30;
            license.ValidFromUtc = now.AddMinutes(-5);
            await using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                db.AddRange(customer, installation, license);
                var licensePayload = new LicensePayload(
                    LicensePayload.LegacyFormatVersion, license.Id.ToString("D"), installation.InstallationCode,
                    license.ProductCode, license.LicenseKind, now, license.ValidFromUtc, null,
                    license.GraceDays, 1, new LicenseLimits(license.MaxCompanies, ["finance", "sales"]));
                var licensePayloadJson = CanonicalJson.SerializePayload(licensePayload);
                var licenseSignature = licenseSigningKey.SignData(
                    Encoding.UTF8.GetBytes(licensePayloadJson), HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                var licenseEnvelope = new LicenseEnvelope(
                    LicenseAlgorithms.CurrentFormatVersion, "test-license-key", LicenseAlgorithms.EcdsaP256Sha256,
                    licensePayloadJson, Convert.ToBase64String(licenseSignature));
                db.SignedLicenseEnvelopes.Add(new VendorSignedLicenseEnvelope
                {
                    Id = Guid.NewGuid(), LicenseId = license.Id, Sequence = 1,
                    KeyId = licenseEnvelope.Kid, Algorithm = licenseEnvelope.Algorithm,
                    EnvelopeJson = JsonSerializer.Serialize(licenseEnvelope),
                    PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(licensePayloadJson)))
                        .ToLowerInvariant(),
                    CreatedAtUtc = now
                });
                await db.SaveChangesAsync(ct);
            }

            // 1. Register a valid provisioning request.
            var provisioningRequestId = Guid.NewGuid();
            var provisioningBody = new
            {
                requestId = provisioningRequestId,
                customerId = customer.Id,
                installationId = installation.Id,
                licenseId = license.Id,
                companyName = "Archived Provisioning Company",
                companyType = "independent",
                initialAdminUserName = "initial-admin",
                initialAdminEmail = "admin@example.com",
                subsystems = new[] { "finance", "sales" },
                fiscalPeriodTitle = "سال مالی ۱۴۰۵",
                fiscalPeriodStartDate = new DateOnly(2026, 3, 21),
                fiscalPeriodEndDate = new DateOnly(2027, 3, 20)
            };
            Guid provisioningRecordId;
            string provisioningRequestRowVersion;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/provisioning-requests/",
                provisioningBody, token, ct))
            {
                Assert.Equal(HttpStatusCode.Created, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
                provisioningRecordId = json.RootElement.GetProperty("id").GetGuid();
                provisioningRequestRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
                Assert.Equal("AwaitingSigner", json.RootElement.GetProperty("status").GetString());
            }

            // 2. Open the approval for the accepted request.
            Guid approvalId;
            string approvalRowVersion;
            using (var response = await PostWithTokenAsync(client,
                $"/api/vendor/provisioning-requests/{provisioningRecordId:D}/approval-request",
                new { rowVersion = provisioningRequestRowVersion }, token, ct))
            {
                Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
                approvalId = json.RootElement.GetProperty("id").GetGuid();
                approvalRowVersion = json.RootElement.GetProperty("rowVersion").GetString()!;
            }

            // 3. Archive the customer (removal from the active list; every record stays).
            string customerRowVersion;
            using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                customerRowVersion = Convert.ToBase64String((await db.Customers.AsNoTracking()
                    .SingleAsync(value => value.Id == customer.Id, ct)).RowVersion);
            }
            using (var response = await PostWithTokenAsync(client, $"/api/vendor/customers/{customer.Id:D}/delete",
                new { rowVersion = customerRowVersion }, token, ct))
                Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);

            // 4. Sign the accepted request AFTER the archive: the license resolver must read the
            //    binding of the accepted exchange (allowArchivedTarget), not refuse as inactive.
            using (var response = await PostWithTokenAsync(client, $"/api/vendor/approvals/{approvalId:D}/decision",
                new { decision = "Approved", rowVersion = approvalRowVersion }, token, ct))
            {
                Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(ct));
            }
            using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var signed = await db.ProvisioningRequests.AsNoTracking()
                    .SingleAsync(value => value.Id == provisioningRecordId, ct);
                Assert.Equal("PendingDelivery", signed.Status);
                Assert.False(string.IsNullOrWhiteSpace(signed.SignatureBase64));
            }

            // 5. Deliver the signed package for the archived customer.
            using (var response = await PostWithTokenAsync(client,
                $"/api/vendor/provisioning-requests/{provisioningRecordId:D}/package/export", new { }, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
            using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                var delivered = await db.ProvisioningRequests.AsNoTracking()
                    .SingleAsync(value => value.Id == provisioningRecordId, ct);
                Assert.NotNull(delivered.DeliveredAtUtc);
            }

            // 6. Replay the same request: the stored answer comes back, byte-for-byte stable across
            //    replays (the row's status has legitimately moved on to PendingDelivery, so the stored
            //    answer is compared against itself, never re-executed or re-created).
            byte[] firstReplayBody;
            using (var response = await PostWithTokenAsync(client, "/api/vendor/provisioning-requests/",
                provisioningBody, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                firstReplayBody = await response.Content.ReadAsByteArrayAsync(ct);
            }
            using (var response = await PostWithTokenAsync(client, "/api/vendor/provisioning-requests/",
                provisioningBody, token, ct))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                var secondReplayBody = await response.Content.ReadAsByteArrayAsync(ct);
                Assert.Equal(firstReplayBody, secondReplayBody);
            }
            using (var scope = factory.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
                Assert.Equal(1, await db.ProvisioningRequests.CountAsync(
                    value => value.RequestId == provisioningRequestId.ToString("D"), ct));
            }

            // A NEW request for the archived customer is still refused.
            using (var response = await PostWithTokenAsync(client, "/api/vendor/provisioning-requests/",
                new
                {
                    requestId = Guid.NewGuid(),
                    customerId = customer.Id,
                    installationId = installation.Id,
                    licenseId = license.Id,
                    companyName = "Late Company",
                    companyType = "independent",
                    initialAdminUserName = "initial-admin",
                    initialAdminEmail = "admin@example.com",
                    subsystems = new[] { "finance" },
                    fiscalPeriodTitle = "سال مالی ۱۴۰۵",
                    fiscalPeriodStartDate = new DateOnly(2026, 3, 21),
                    fiscalPeriodEndDate = new DateOnly(2027, 3, 20)
                }, token, ct))
                await AssertErrorAsync(response, HttpStatusCode.Conflict, "customer_archived", ct);
        }
        finally
        {
            await DropDatabaseAsync(baseConnection, databaseName, CancellationToken.None);
        }
    }

    /// <summary>A deterministic provisioning signer for the archive/replay test.</summary>
    private sealed class FixedProvisioningSigningProvider : IProvisioningSigningProvider, IDisposable
    {
        public const string KeyId = "test-provisioning-key";

        private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var signature = _key.SignData(
                canonicalPayload.Span, HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return ValueTask.FromResult(
                LicenseSigningResult.Success(KeyId, LicenseAlgorithms.EcdsaP256Sha256, signature));
        }

        public byte[] ExportPublicKey() => _key.ExportSubjectPublicKeyInfo();

        public void Dispose() => _key.Dispose();
    }

    /// <summary>A minimal accepted-shape registration baseline for evidence seeding.</summary>
    private static VendorInstallationRegistration SeedRegistration(
        string customerReference, string installationId, int baselineVersion, string status, string decision)
    {
        var now = DateTimeOffset.UtcNow;
        return new VendorInstallationRegistration
        {
            Id = Guid.NewGuid(), CustomerReference = customerReference, InstallationId = installationId,
            BaselineVersion = baselineVersion, Status = status, Decision = decision,
            KeyId = "reg-key-1", KeyVersion = 1, PublicKeyFingerprintSha256 = new string('a', 64),
            AssuranceLevel = "SoftwareProtected", ProviderName = "test", MachineKind = "Dedicated",
            HardwareProfileJson = "{}", HardwareProfileSha256 = new string('b', 64),
            SoftwareProfileJson = "{}", ProductCode = "FARANOU-BASE", ProductVersion = "1.0",
            RequestId = Guid.NewGuid().ToString("D"), RegisteredAtUtc = now, UpdatedAtUtc = now
        };
    }

    private sealed record Unfinished(
        VendorCustomer Customer, VendorInstallation Installation, VendorLicense License, VendorSalesOrder Order);

    /// <summary>Signs offline-revocation snapshots so an archived customer's license stays revocable.</summary>
    private sealed class ArchiveRevocationSigner(ECDsa key) : IOfflineRevocationSigningProvider
    {
        public const string KeyId = "vendor-archive-revocation-2026";

        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(LicenseSigningResult.Success(KeyId, LicenseAlgorithms.EcdsaP256Sha256,
                key.SignData(canonicalPayload.Span, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }
}
