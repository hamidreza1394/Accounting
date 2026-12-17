using System.Buffers.Binary;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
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
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// Full SQL Server + HTTP integration suite for Phase 1 Vendor Operational Command issuance,
/// conflict/supersede semantics, tamper-checked offline export, truthful Vendor-side delivery
/// status, expiry enforcement, search/filter/pagination, RBAC/IDOR/antiforgery, and audit chain.
/// </summary>
public sealed class VendorOperationalCommandSqlServerIntegrationTests
{
    private const string TestKeyId = "vendor-opcmd-2026-v1";
    private const string CustomerAckKeyId = "customer-opcmd-ack-v1";
    private const string Password = "Strong-Vendor#2026-OpCmd";

    [Fact]
    public async Task FullOperationalCommandLifecycleSignExportDeliverSupersedeAndAuditChainWorkEndToEnd()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await CreateHarnessAsync(ct);

        // 1. Summary starts at zero and reports ready signer + trust store.
        using (var summaryRes = await harness.Client.GetAsync("/api/vendor/operational-commands/summary", ct))
        {
            Assert.Equal(HttpStatusCode.OK, summaryRes.StatusCode);
            Assert.True(summaryRes.Headers.CacheControl?.NoStore);
            using var doc = JsonDocument.Parse(await summaryRes.Content.ReadAsStringAsync(ct));
            Assert.Equal(0, doc.RootElement.GetProperty("totalCount").GetInt32());
            Assert.True(doc.RootElement.GetProperty("signerConfigured").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("trustedKeyCount").GetInt32());
            Assert.True(doc.RootElement.GetProperty("readyToIssue").GetBoolean());
        }

        // 2. Targets lookup returns seeded customer, installation, issued license, and bound company reference.
        using (var targetsRes = await harness.Client.GetAsync(
                   $"/api/vendor/operational-commands/targets?customerId={harness.CustomerId:D}&installationId={harness.InstallationId:D}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, targetsRes.StatusCode);
            using var doc = JsonDocument.Parse(await targetsRes.Content.ReadAsStringAsync(ct));
            var customers = doc.RootElement.GetProperty("customers").EnumerateArray().ToArray();
            Assert.Equal(2, customers.Length);
            Assert.Contains(customers, c => c.GetProperty("id").GetGuid() == harness.CustomerId);
            Assert.Single(doc.RootElement.GetProperty("installations").EnumerateArray());
            Assert.Single(doc.RootElement.GetProperty("licenses").EnumerateArray());
            var companies = doc.RootElement.GetProperty("companies").EnumerateArray().ToArray();
            Assert.Single(companies);
            Assert.Equal(harness.BoundCompanyReference, companies[0].GetProperty("companyReference").GetString());
        }

        // 3. Issue first lock command -> 201 Created, sequence = 1, status = Issued.
        var token = await AntiforgeryAsync(harness.Client, ct);
        Guid firstCommandId;
        string firstRowVersion;
        using (var createRes = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "non_payment",
                   reasonNote = "Invoice 1405-001 overdue",
                   referenceDocument = "INV-1405-001",
                   lifetimeHours = 24,
                   companyReference = harness.BoundCompanyReference,
                   licenseId = harness.LicenseId,
                   supersedeOpenCommands = false
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
            Assert.True(createRes.Headers.CacheControl?.NoStore);
            using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(ct));
            firstCommandId = doc.RootElement.GetProperty("id").GetGuid();
            firstRowVersion = doc.RootElement.GetProperty("rowVersion").GetString()!;
            Assert.Equal(1, doc.RootElement.GetProperty("sequence").GetInt32());
            Assert.Equal("lock", doc.RootElement.GetProperty("action").GetString());
            Assert.Equal("Issued", doc.RootElement.GetProperty("effectiveStatus").GetString());
            Assert.Equal(harness.BoundCompanyReference, doc.RootElement.GetProperty("companyReference").GetString());
            Assert.Equal(harness.LicenseId, doc.RootElement.GetProperty("licenseId").GetGuid());
            Assert.Equal(1, doc.RootElement.GetProperty("licenseSequence").GetInt32());
            Assert.Single(doc.RootElement.GetProperty("history").EnumerateArray());
        }

        // 4. Duplicate/conflicting open command is rejected with 409 unless supersedeOpenCommands=true.
        using (var dupRes = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "non_payment",
                   lifetimeHours = 12,
                   companyReference = harness.BoundCompanyReference,
                   supersedeOpenCommands = false
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, dupRes.StatusCode);
            Assert.Equal("operational_command_open_duplicate", await ReadErrorAsync(dupRes, ct));
        }

        using (var conflictRes = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "unlock",
                   reasonCode = "payment_settled",
                   lifetimeHours = 12,
                   companyReference = harness.BoundCompanyReference,
                   supersedeOpenCommands = false
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflictRes.StatusCode);
            Assert.Equal("operational_command_open_conflict", await ReadErrorAsync(conflictRes, ct));
        }

        // 5. Offline export returns cryptographically verifiable D-131 envelope & never fakes Applied.
        using (var exportRes = await SendPostAsync(
                   harness.Client, $"/api/vendor/operational-commands/{firstCommandId:D}/export", new { }, token, ct))
        {
            Assert.Equal(HttpStatusCode.OK, exportRes.StatusCode);
            Assert.True(exportRes.Headers.CacheControl?.NoStore);
            Assert.Equal("application/json", exportRes.Content.Headers.ContentType?.MediaType);
            var json = await exportRes.Content.ReadAsStringAsync(ct);
            var envelope = JsonSerializer.Deserialize<VendorOperationalCommandEnvelope>(
                json, new JsonSerializerOptions { PropertyNameCaseInsensitive = false, PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            Assert.NotNull(envelope);
            Assert.True(VendorOperationalCommandValidator.TryValidateAndVerify(
                envelope!, harness.PublicKeySpki, DateTimeOffset.UtcNow, out var verified, out var verifyError), verifyError);
            Assert.NotNull(verified);
            Assert.Equal(1, verified!.Sequence);
            Assert.Equal("lock", verified.Action);
            Assert.Equal(harness.CustomerNumber, verified.CustomerReference);
            Assert.Equal(harness.InstallationCode, verified.InstallationId);
            Assert.Equal(harness.BoundCompanyReference, verified.CompanyReference);
        }

        // 6. Mark delivered transitions Issued -> Delivered (stale RowVersion is rejected with 409).
        using (var staleDeliverRes = await SendPostAsync(
                   harness.Client, $"/api/vendor/operational-commands/{firstCommandId:D}/deliver",
                   new { rowVersion = Convert.ToBase64String(new byte[8]), note = "wrong version" }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, staleDeliverRes.StatusCode);
            Assert.Equal("stale_operational_command_version", await ReadErrorAsync(staleDeliverRes, ct));
        }

        // Refresh rowVersion after export updated the row.
        using (var detailRes = await harness.Client.GetAsync($"/api/vendor/operational-commands/{firstCommandId:D}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
            using var doc = JsonDocument.Parse(await detailRes.Content.ReadAsStringAsync(ct));
            firstRowVersion = doc.RootElement.GetProperty("rowVersion").GetString()!;
            Assert.Equal(1, doc.RootElement.GetProperty("exportCount").GetInt32());
            Assert.Equal("Issued", doc.RootElement.GetProperty("effectiveStatus").GetString());
        }

        using (var deliverRes = await SendPostAsync(
                   harness.Client, $"/api/vendor/operational-commands/{firstCommandId:D}/deliver",
                   new { rowVersion = firstRowVersion, note = "Handed over via ticket #991" }, token, ct))
        {
            Assert.Equal(HttpStatusCode.OK, deliverRes.StatusCode);
            using var doc = JsonDocument.Parse(await deliverRes.Content.ReadAsStringAsync(ct));
            Assert.Equal("Delivered", doc.RootElement.GetProperty("effectiveStatus").GetString());
            Assert.False(doc.RootElement.GetProperty("canMarkDelivered").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("canSupersede").GetBoolean());
        }

        // 7. Issuing opposing unlock command with supersedeOpenCommands=true increments sequence to 2 and supersedes command #1.
        Guid secondCommandId;
        string secondRowVersion;
        using (var secondRes = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "unlock",
                   reasonCode = "payment_settled",
                   reasonNote = "Settled via bank receipt",
                   referenceDocument = "RCPT-9001",
                   lifetimeHours = 48,
                   companyReference = harness.BoundCompanyReference,
                   supersedeOpenCommands = true
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Created, secondRes.StatusCode);
            using var doc = JsonDocument.Parse(await secondRes.Content.ReadAsStringAsync(ct));
            secondCommandId = doc.RootElement.GetProperty("id").GetGuid();
            secondRowVersion = doc.RootElement.GetProperty("rowVersion").GetString()!;
            Assert.Equal(2, doc.RootElement.GetProperty("sequence").GetInt32());
            Assert.Equal("unlock", doc.RootElement.GetProperty("action").GetString());
        }

        // Verify first command is now Superseded and cannot be exported anymore.
        using (var firstDetailRes = await harness.Client.GetAsync($"/api/vendor/operational-commands/{firstCommandId:D}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, firstDetailRes.StatusCode);
            using var doc = JsonDocument.Parse(await firstDetailRes.Content.ReadAsStringAsync(ct));
            Assert.Equal("Superseded", doc.RootElement.GetProperty("effectiveStatus").GetString());
            Assert.Equal(secondCommandId, doc.RootElement.GetProperty("supersededByCommandId").GetGuid());
            Assert.False(doc.RootElement.GetProperty("canExport").GetBoolean());
            Assert.Equal(4, doc.RootElement.GetProperty("history").GetArrayLength()); // Issued, Exported, Delivered, Superseded
        }

        using (var supersededExportRes = await SendPostAsync(
                   harness.Client, $"/api/vendor/operational-commands/{firstCommandId:D}/export", new { }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, supersededExportRes.StatusCode);
            Assert.Equal("operational_command_not_exportable", await ReadErrorAsync(supersededExportRes, ct));
        }

        // 8. List with search, status filter, action filter, and pagination works server-side.
        using (var listRes = await harness.Client.GetAsync(
                   "/api/vendor/operational-commands?page=1&pageSize=10&action=unlock&status=Issued&search=RCPT-9001", ct))
        {
            Assert.Equal(HttpStatusCode.OK, listRes.StatusCode);
            using var doc = JsonDocument.Parse(await listRes.Content.ReadAsStringAsync(ct));
            Assert.Equal(1, doc.RootElement.GetProperty("totalCount").GetInt32());
            var item = doc.RootElement.GetProperty("items")[0];
            Assert.Equal(secondCommandId, item.GetProperty("id").GetGuid());
        }

        // 9. Manual supersede of open command transitions Issued -> Superseded.
        using (var manualSupRes = await SendPostAsync(
                   harness.Client, $"/api/vendor/operational-commands/{secondCommandId:D}/supersede",
                   new { rowVersion = secondRowVersion, note = "Withdrawn prior to dispatch" }, token, ct))
        {
            Assert.Equal(HttpStatusCode.OK, manualSupRes.StatusCode);
            using var doc = JsonDocument.Parse(await manualSupRes.Content.ReadAsStringAsync(ct));
            Assert.Equal("Superseded", doc.RootElement.GetProperty("effectiveStatus").GetString());
        }

        // 9b. Populated summary endpoint exercises all SQL aggregate queries against real SQL Server.
        using (var populatedSummaryRes = await harness.Client.GetAsync("/api/vendor/operational-commands/summary", ct))
        {
            Assert.Equal(HttpStatusCode.OK, populatedSummaryRes.StatusCode);
            using var doc = JsonDocument.Parse(await populatedSummaryRes.Content.ReadAsStringAsync(ct));
            Assert.Equal(2, doc.RootElement.GetProperty("totalCount").GetInt32());
            Assert.Equal(2, doc.RootElement.GetProperty("supersededCount").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("lockCount").GetInt32());
            Assert.Equal(1, doc.RootElement.GetProperty("unlockCount").GetInt32());
            Assert.Single(doc.RootElement.GetProperty("installationStatuses").EnumerateArray());
        }

        // 10. Audit hash chain across all events is cryptographically intact.
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var chain = await VendorAuditChainVerifier.VerifyAsync(db, ct);
            Assert.True(chain.IsValid, chain.FailureCode);
            Assert.True(await db.AuditEvents.AsNoTracking().AnyAsync(
                e => e.ActionCode == "vendor.operational-command.issued", ct));
            Assert.True(await db.AuditEvents.AsNoTracking().AnyAsync(
                e => e.ActionCode == "vendor.operational-command.exported", ct));
            Assert.True(await db.AuditEvents.AsNoTracking().AnyAsync(
                e => e.ActionCode == "vendor.operational-command.delivered", ct));
            Assert.True(await db.AuditEvents.AsNoTracking().AnyAsync(
                e => e.ActionCode == "vendor.operational-command.superseded", ct));
        }
    }

    [Fact]
    public async Task OfflineAcknowledgementImportRequiresAntiforgeryAndUsesTheSharedVerifier()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await CreateHarnessAsync(ct);
        var csrf = await AntiforgeryAsync(harness.Client, ct);

        Guid commandId;
        using (var createResponse = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "security_incident",
                   lifetimeHours = 24,
                   companyReference = harness.BoundCompanyReference,
                   licenseId = harness.LicenseId
               }, csrf, ct))
        {
            Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);
            using var document = JsonDocument.Parse(await createResponse.Content.ReadAsStringAsync(ct));
            commandId = document.RootElement.GetProperty("id").GetGuid();
        }

        var command = await harness.GetCommandAsync(commandId, ct);
        Assert.True(command.LicenseId.HasValue);
        Assert.Equal(harness.LicenseId, command.LicenseId.Value);
        // The signed command carries the license GUID; Customer ACK v2 echoes that exact value,
        // not the Vendor-only display LicenseNumber.
        var validAck = harness.SignAckV2(command);
        using (var ackPayload = JsonDocument.Parse(validAck.AcknowledgementJson))
        {
            Assert.Equal(harness.LicenseId.ToString("D"), ackPayload.RootElement.GetProperty("licenseId").GetString());
        }
        var importPath = $"/api/vendor/operational-commands/{commandId:D}/acknowledgement/import";

        // Offline import remains a privileged, CSRF-protected operator action.
        using (var missingCsrf = await harness.Client.PostAsJsonAsync(importPath, validAck, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingCsrf.StatusCode);
            Assert.Equal("invalid_antiforgery_token", await ReadErrorAsync(missingCsrf, ct));
        }

        // A correctly signed receipt with a different license GUID is rejected without transitioning the row.
        var wrongLicenseAck = harness.SignAckV2(command, Guid.NewGuid().ToString("D"));
        using (var wrongLicense = await SendPostAsync(harness.Client, importPath, wrongLicenseAck, csrf, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongLicense.StatusCode);
            Assert.Equal("vendor_command_acknowledgement_binding_mismatch", await ReadErrorAsync(wrongLicense, ct));
        }
        Assert.Equal(VendorOperationalCommandStatuses.Issued, await harness.GetPersistedStatusAsync(commandId, ct));

        // Invalid cryptographic material is also rejected without transitioning the Vendor row.
        var tamperedAck = validAck with { SignatureBase64 = Convert.ToBase64String(new byte[64]) };
        using (var invalidSignature = await SendPostAsync(harness.Client, importPath, tamperedAck, csrf, ct))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidSignature.StatusCode);
        }
        Assert.Equal(VendorOperationalCommandStatuses.Issued, await harness.GetPersistedStatusAsync(commandId, ct));

        // A valid offline file goes through the same processor as M2M intake; exact replay is idempotent.
        using (var imported = await SendPostAsync(harness.Client, importPath, validAck, csrf, ct))
        {
            Assert.Equal(HttpStatusCode.OK, imported.StatusCode);
            using var document = JsonDocument.Parse(await imported.Content.ReadAsStringAsync(ct));
            Assert.Equal(VendorOperationalCommandStatuses.Applied,
                document.RootElement.GetProperty("persistedStatus").GetString());
            Assert.False(document.RootElement.GetProperty("replayed").GetBoolean());
        }
        using (var replay = await SendPostAsync(harness.Client, importPath, validAck, csrf, ct))
        {
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
            using var document = JsonDocument.Parse(await replay.Content.ReadAsStringAsync(ct));
            Assert.True(document.RootElement.GetProperty("replayed").GetBoolean());
        }
        Assert.Equal(VendorOperationalCommandStatuses.Applied, await harness.GetPersistedStatusAsync(commandId, ct));
    }

    [Fact]
    public async Task ExportFailsClosedOnTamperedHashOrExpiredCommand()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await CreateHarnessAsync(ct);
        var token = await AntiforgeryAsync(harness.Client, ct);

        Guid commandId;
        using (var createRes = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "security_incident",
                   lifetimeHours = 6
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
            using var doc = JsonDocument.Parse(await createRes.Content.ReadAsStringAsync(ct));
            commandId = doc.RootElement.GetProperty("id").GetGuid();
        }

        // Tamper PayloadSha256 directly in DB -> export must fail closed with 409 integrity failure.
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var row = await db.OperationalCommands.SingleAsync(item => item.Id == commandId, ct);
            row.PayloadSha256 = new string('0', 64);
            await db.SaveChangesAsync(ct);
        }

        using (var tamperedRes = await SendPostAsync(
                   harness.Client, $"/api/vendor/operational-commands/{commandId:D}/export", new { }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, tamperedRes.StatusCode);
            Assert.Equal("operational_command_integrity_failed", await ReadErrorAsync(tamperedRes, ct));
        }

        // Restore hash but move ExpiresAtUtc to the past -> effectiveStatus=Expired and export fails closed.
        await using (var scope = harness.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var row = await db.OperationalCommands.SingleAsync(item => item.Id == commandId, ct);
            row.PayloadSha256 = VendorOperationalCommandValidator.ComputePayloadSha256(row.PayloadJson);
            row.ExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(-5);
            await db.SaveChangesAsync(ct);
        }

        using (var detailRes = await harness.Client.GetAsync($"/api/vendor/operational-commands/{commandId:D}", ct))
        {
            Assert.Equal(HttpStatusCode.OK, detailRes.StatusCode);
            using var doc = JsonDocument.Parse(await detailRes.Content.ReadAsStringAsync(ct));
            Assert.Equal("Expired", doc.RootElement.GetProperty("effectiveStatus").GetString());
            Assert.True(doc.RootElement.GetProperty("isExpired").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("canExport").GetBoolean());
        }

        using (var expiredExportRes = await SendPostAsync(
                   harness.Client, $"/api/vendor/operational-commands/{commandId:D}/export", new { }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, expiredExportRes.StatusCode);
            Assert.Equal("operational_command_expired", await ReadErrorAsync(expiredExportRes, ct));
        }
    }

    [Fact]
    public async Task SecurityBoundariesEnforceFailClosedSignerRbacAntiforgeryAndOwnership()
    {
        var ct = TestContext.Current.CancellationToken;

        // 1. Unavailable signer fails closed with 503 and persists zero rows.
        await using (var noSigner = await CreateHarnessAsync(ct, configureSigner: false))
        {
            var token = await AntiforgeryAsync(noSigner.Client, ct);
            using var res = await SendPostAsync(noSigner.Client, "/api/vendor/operational-commands", new
            {
                customerId = noSigner.CustomerId,
                installationId = noSigner.InstallationId,
                action = "lock",
                reasonCode = "non_payment",
                lifetimeHours = 12
            }, token, ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, res.StatusCode);
            Assert.Equal("operational_command_signing_unavailable", await ReadErrorAsync(res, ct));

            await using var scope = noSigner.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            Assert.Equal(0, await db.OperationalCommands.CountAsync(ct));
        }

        // 2. Unbound CompanyReference, missing antiforgery, and cross-customer installation mismatch are denied.
        await using (var harness = await CreateHarnessAsync(ct))
        {
            // Missing antiforgery token -> 400
            using var noCsrfRes = await harness.Client.PostAsJsonAsync("/api/vendor/operational-commands", new
            {
                customerId = harness.CustomerId,
                installationId = harness.InstallationId,
                action = "lock",
                reasonCode = "non_payment"
            }, ct);
            Assert.Equal(HttpStatusCode.BadRequest, noCsrfRes.StatusCode);
            Assert.Equal("invalid_antiforgery_token", await ReadErrorAsync(noCsrfRes, ct));

            var token = await AntiforgeryAsync(harness.Client, ct);

            // Cross-customer installation mismatch -> denied by resource evaluator (403)
            using var wrongCustomerRes = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
            {
                customerId = harness.OtherCustomerId,
                installationId = harness.InstallationId,
                action = "lock",
                reasonCode = "non_payment"
            }, token, ct);
            Assert.Equal(HttpStatusCode.Forbidden, wrongCustomerRes.StatusCode);

            // Arbitrary client-invented CompanyReference not bound to installation -> 400
            using var badCompanyRes = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
            {
                customerId = harness.CustomerId,
                installationId = harness.InstallationId,
                action = "lock",
                reasonCode = "non_payment",
                companyReference = Guid.NewGuid().ToString("D")
            }, token, ct);
            Assert.Equal(HttpStatusCode.BadRequest, badCompanyRes.StatusCode);
            Assert.Equal("company_reference_not_bound_to_installation", await ReadErrorAsync(badCompanyRes, ct));
        }

        // 3. Operator without operational-commands permissions gets 403 on read & issue endpoints.
        await using (var denied = await CreateHarnessAsync(ct, grantRead: false, grantIssue: false))
        {
            using var summaryRes = await denied.Client.GetAsync("/api/vendor/operational-commands/summary", ct);
            Assert.Equal(HttpStatusCode.Forbidden, summaryRes.StatusCode);

            using var listRes = await denied.Client.GetAsync("/api/vendor/operational-commands", ct);
            Assert.Equal(HttpStatusCode.Forbidden, listRes.StatusCode);

            var token = await AntiforgeryAsync(denied.Client, ct);
            using var issueRes = await SendPostAsync(denied.Client, "/api/vendor/operational-commands", new
            {
                customerId = denied.CustomerId,
                installationId = denied.InstallationId,
                action = "lock",
                reasonCode = "non_payment"
            }, token, ct);
            Assert.Equal(HttpStatusCode.Forbidden, issueRes.StatusCode);
        }
    }

    [Fact]
    public async Task ScopeOverlapRulesEnforceAllFiveMatrixCasesAndSupersedeOnlyOverlappingScopesOnSqlServer()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await CreateHarnessAsync(ct, seedSecondCompany: true);
        var token = await AntiforgeryAsync(harness.Client, ct);

        // Matrix row 5: Company A + Company B -> NO overlap; both can be active simultaneously.
        Guid companyACmdId;
        Guid companyBCmdId;
        using (var resA = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "non_payment",
                   companyReference = harness.BoundCompanyReference
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Created, resA.StatusCode);
            using var doc = JsonDocument.Parse(await resA.Content.ReadAsStringAsync(ct));
            companyACmdId = doc.RootElement.GetProperty("id").GetGuid();
        }

        using (var resB = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "contract_breach",
                   companyReference = harness.SecondBoundCompanyReference
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Created, resB.StatusCode);
            using var doc = JsonDocument.Parse(await resB.Content.ReadAsStringAsync(ct));
            companyBCmdId = doc.RootElement.GetProperty("id").GetGuid();
        }

        // Matrix row 4: Company A + Company A -> 409 Conflict (duplicate).
        using (var dupA = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "non_payment",
                   companyReference = harness.BoundCompanyReference
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, dupA.StatusCode);
            Assert.Equal("operational_command_open_duplicate", await ReadErrorAsync(dupA, ct));
        }

        // Matrix row 3: Company A open + Installation-wide -> 409 Conflict.
        using (var installWhileCompanyOpen = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "security_incident"
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, installWhileCompanyOpen.StatusCode);
            Assert.Equal("operational_command_open_conflict", await ReadErrorAsync(installWhileCompanyOpen, ct));
        }

        // Superseding Company A with a new Company A unlock leaves Company B untouched.
        using (var supersedeAOnly = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "unlock",
                   reasonCode = "payment_settled",
                   companyReference = harness.BoundCompanyReference,
                   supersedeOpenCommands = true
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Created, supersedeAOnly.StatusCode);
        }

        using (var scope = harness.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            var cmdA = await db.OperationalCommands.AsNoTracking().SingleAsync(x => x.Id == companyACmdId, ct);
            var cmdB = await db.OperationalCommands.AsNoTracking().SingleAsync(x => x.Id == companyBCmdId, ct);
            Assert.Equal(VendorOperationalCommandStatuses.Superseded, cmdA.Status);
            Assert.Equal(VendorOperationalCommandStatuses.Issued, cmdB.Status);
        }

        // Installation-wide with supersedeOpenCommands=true supersedes BOTH open company commands.
        using (var installSupersede = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "security_incident",
                   supersedeOpenCommands = true
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Created, installSupersede.StatusCode);
        }

        // Matrix row 1: Installation-wide + Installation-wide -> 409 Conflict.
        using (var installDup = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "lock",
                   reasonCode = "security_incident"
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, installDup.StatusCode);
            Assert.Equal("operational_command_open_duplicate", await ReadErrorAsync(installDup, ct));
        }

        // Matrix row 2: Installation-wide open + Company A -> 409 Conflict.
        using (var companyWhileInstallOpen = await SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
               {
                   customerId = harness.CustomerId,
                   installationId = harness.InstallationId,
                   action = "unlock",
                   reasonCode = "customer_request",
                   companyReference = harness.BoundCompanyReference
               }, token, ct))
        {
            Assert.Equal(HttpStatusCode.Conflict, companyWhileInstallOpen.StatusCode);
            Assert.Equal("operational_command_open_conflict", await ReadErrorAsync(companyWhileInstallOpen, ct));
        }
    }

    [Fact]
    public async Task ConcurrentIssuancePreventsOverlappingActiveCommandsWhileAllowingDistinctCompaniesOnSqlServer()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var harness = await CreateHarnessAsync(ct, seedSecondCompany: true);
        var token = await AntiforgeryAsync(harness.Client, ct);

        // 1. Concurrent race: Installation-wide lock vs Company A lock -> strictly ONE wins (201), the other gets 409.
        var installTask = SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
        {
            customerId = harness.CustomerId,
            installationId = harness.InstallationId,
            action = "lock",
            reasonCode = "security_incident"
        }, token, ct);
        var companyATask = SendPostAsync(harness.Client, "/api/vendor/operational-commands", new
        {
            customerId = harness.CustomerId,
            installationId = harness.InstallationId,
            action = "lock",
            reasonCode = "non_payment",
            companyReference = harness.BoundCompanyReference
        }, token, ct);

        var raceResults = await Task.WhenAll(installTask, companyATask);
        try
        {
            Assert.Equal(1, raceResults.Count(r => r.StatusCode == HttpStatusCode.Created));
            Assert.Equal(1, raceResults.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        }
        finally
        {
            foreach (var r in raceResults) r.Dispose();
        }

        // 2. Concurrent race on a fresh installation: Company A + Company B -> BOTH succeed with distinct monotonic sequences.
        await using var freshHarness = await CreateHarnessAsync(ct, seedSecondCompany: true);
        var freshToken = await AntiforgeryAsync(freshHarness.Client, ct);

        var compATask = SendPostAsync(freshHarness.Client, "/api/vendor/operational-commands", new
        {
            customerId = freshHarness.CustomerId,
            installationId = freshHarness.InstallationId,
            action = "lock",
            reasonCode = "non_payment",
            companyReference = freshHarness.BoundCompanyReference
        }, freshToken, ct);
        var compBTask = SendPostAsync(freshHarness.Client, "/api/vendor/operational-commands", new
        {
            customerId = freshHarness.CustomerId,
            installationId = freshHarness.InstallationId,
            action = "lock",
            reasonCode = "contract_breach",
            companyReference = freshHarness.SecondBoundCompanyReference
        }, freshToken, ct);

        var parallelDistinct = await Task.WhenAll(compATask, compBTask);
        try
        {
            Assert.All(parallelDistinct, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        }
        finally
        {
            foreach (var r in parallelDistinct) r.Dispose();
        }

        using var verifyScope = freshHarness.Factory.Services.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<VendorDbContext>();
        var sequences = await db.OperationalCommands.AsNoTracking()
            .Where(x => x.InstallationId == freshHarness.InstallationId)
            .OrderBy(x => x.Sequence)
            .Select(x => x.Sequence)
            .ToListAsync(ct);
        Assert.Equal(new[] { 1, 2 }, sequences);
    }

    private static async Task<Harness> CreateHarnessAsync(
        CancellationToken ct,
        bool configureSigner = true,
        bool grantRead = true,
        bool grantIssue = true,
        bool seedSecondCompany = false)
    {
        var configuredConnection = Environment.GetEnvironmentVariable("FARANO_VENDOR_TEST_SQLSERVER");
        if (string.IsNullOrWhiteSpace(configuredConnection))
        {
            if (string.Equals(Environment.GetEnvironmentVariable("FARANO_REQUIRE_VENDOR_SQLSERVER"), "1", StringComparison.Ordinal))
                Assert.Fail("CI requires FARANO_VENDOR_TEST_SQLSERVER for Vendor operational-command integration tests.");
            Assert.Skip("A disposable SQL Server connection is required for Vendor operational-command integration tests.");
            return null!;
        }

        var databaseName = "FaranouVendorOpCmd_" + Guid.NewGuid().ToString("N")[..24];
        var testConnection = new SqlConnectionStringBuilder(configuredConnection) { InitialCatalog = databaseName }.ConnectionString;
        await CreateDatabaseAsync(configuredConnection, databaseName, ct);

        var signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var publicKeySpki = signingKey.ExportSubjectPublicKeyInfo();
        var publicKeyBase64 = Convert.ToBase64String(publicKeySpki);
        var customerAckKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var customerAckPublicKeyBase64 = Convert.ToBase64String(customerAckKey.ExportSubjectPublicKeyInfo());

        var customerId = Guid.NewGuid();
        var otherCustomerId = Guid.NewGuid();
        var installationId = Guid.NewGuid();
        var licenseId = Guid.NewGuid();
        var customerNumber = "CUS-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var installationCode = "INS-" + Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        var boundCompanyRef = Guid.NewGuid().ToString("D");
        var secondCompanyRef = "cmp-beta-" + Guid.NewGuid().ToString("N")[..12];
        var now = DateTimeOffset.UtcNow;

        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(webHost =>
        {
            webHost.ConfigureAppConfiguration((_, config) =>
            {
                var values = new Dictionary<string, string?>
                {
                    ["ConnectionStrings:VendorDb"] = testConnection,
                    ["ProvisioningAcknowledgementTrust:Keys:0:KeyId"] = CustomerAckKeyId,
                    ["ProvisioningAcknowledgementTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] = customerAckPublicKeyBase64,
                    ["ProvisioningAcknowledgementTrust:Keys:0:Revoked"] = "false",
                    ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:CustomerReference"] = customerNumber,
                    ["ProvisioningAcknowledgementTrust:Keys:0:AllowedInstallations:0:InstallationCode"] = installationCode
                };
                if (configureSigner)
                {
                    values["OperationalCommandSigningTrust:Keys:0:KeyId"] = TestKeyId;
                    values["OperationalCommandSigningTrust:Keys:0:PublicKeySubjectPublicKeyInfoBase64"] = publicKeyBase64;
                    values["OperationalCommandSigningTrust:Keys:0:Revoked"] = "false";
                }
                config.AddInMemoryCollection(values);
            });
            webHost.ConfigureServices(services =>
            {
                if (configureSigner)
                {
                    services.RemoveAll<IOperationalCommandSigningProvider>();
                    services.AddSingleton<IOperationalCommandSigningProvider>(
                        new InMemoryOperationalCommandSigner(signingKey, TestKeyId));
                }
            });
        });

        await using (var setupScope = factory.Services.CreateAsyncScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<VendorDbContext>();
            await db.Database.MigrateAsync(ct);

            var roles = setupScope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole<Guid>>>();
            var role = new IdentityRole<Guid>("opcmd-test-role") { Id = Guid.NewGuid() };
            Assert.True((await roles.CreateAsync(role)).Succeeded);
            if (grantRead)
                Assert.True((await roles.AddClaimAsync(role,
                    new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.OperationalCommandsRead))).Succeeded);
            if (grantIssue)
                Assert.True((await roles.AddClaimAsync(role,
                    new Claim(VendorPermissionCatalog.ClaimType, VendorPermissionCatalog.OperationalCommandsIssue))).Succeeded);

            var users = setupScope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
            var user = new VendorAdminUser
            {
                UserName = "opcmd-admin-" + Guid.NewGuid().ToString("N")[..10],
                Email = Guid.NewGuid().ToString("N") + "@example.invalid",
                EmailConfirmed = true,
                IsEnabled = true,
                MustChangePassword = false,
                CreatedAtUtc = now
            };
            Assert.True((await users.CreateAsync(user, Password)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, role.Name!)).Succeeded);
            Assert.True((await users.ResetAuthenticatorKeyAsync(user)).Succeeded);
            Assert.True((await users.SetTwoFactorEnabledAsync(user, true)).Succeeded);

            db.Customers.AddRange(
                new VendorCustomer
                {
                    Id = customerId,
                    CustomerNumber = customerNumber,
                    LegalName = "شرکت نمونه آلفا",
                    DisplayName = "آلفا",
                    Status = "Active",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                },
                new VendorCustomer
                {
                    Id = otherCustomerId,
                    CustomerNumber = "CUS-OTHER-01",
                    LegalName = "شرکت دیگر بتا",
                    DisplayName = "بتا",
                    Status = "Active",
                    CreatedAtUtc = now,
                    UpdatedAtUtc = now
                });

            db.Installations.Add(new VendorInstallation
            {
                Id = installationId,
                CustomerId = customerId,
                InstallationCode = installationCode,
                Name = "نصب مرکزی تهران",
                Environment = "Production",
                Status = "Active",
                CreatedAtUtc = now
            });

            db.Licenses.Add(new VendorLicense
            {
                Id = licenseId,
                CustomerId = customerId,
                InstallationId = installationId,
                LicenseNumber = "LIC-OPCMD-01",
                ProductCode = "farano-accounting",
                LicenseKind = LicensePayload.KindPerpetual,
                MaxCompanies = 2,
                SubsystemsJson = "[\"finance\"]",
                Status = "Issued",
                LastIssuedSequence = 1,
                ValidFromUtc = now.AddDays(-10),
                CreatedAtUtc = now
            });

            var provisioningPayload = new CustomerProvisioningPayload(
                SchemaVersion: 5,
                RequestId: Guid.NewGuid().ToString("D"),
                CustomerReference: customerNumber,
                InstallationId: installationCode,
                CompanyName: "شرکت تجاری آلفا",
                CompanyType: "independent",
                InitialAdminUserName: "alpha_admin",
                Subsystems: ["finance"],
                IssuedAtUtc: now.AddDays(-5),
                ExpiresAtUtc: now.AddDays(5),
                Nonce: VendorOperationalCommandRules.GenerateNonce(),
                FiscalPeriodTitle: "سال مالی ۱۴۰۵",
                FiscalPeriodStartDate: new DateOnly(2026, 3, 21),
                FiscalPeriodEndDate: new DateOnly(2027, 3, 20),
                ParentCompanyReference: null,
                InitialAdminEmail: "admin@alpha.invalid",
                LicenseId: licenseId.ToString("D"),
                Sequence: 1,
                CompanyReference: boundCompanyRef);

            var provJson = JsonSerializer.Serialize(provisioningPayload,
                new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
            db.ProvisioningRequests.Add(new VendorProvisioningRequest
            {
                Id = Guid.NewGuid(),
                CustomerId = customerId,
                InstallationId = installationId,
                RequestId = provisioningPayload.RequestId,
                Nonce = provisioningPayload.Nonce,
                PayloadJson = provJson,
                PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(provJson))).ToLowerInvariant(),
                Status = "Confirmed",
                CreatedAtUtc = now.AddDays(-5),
                UpdatedAtUtc = now.AddDays(-5)
            });

            if (seedSecondCompany)
            {
                var secondPayload = new CustomerProvisioningPayload(
                    SchemaVersion: 5,
                    RequestId: Guid.NewGuid().ToString("D"),
                    CustomerReference: customerNumber,
                    InstallationId: installationCode,
                    CompanyName: "شرکت تجاری بتا",
                    CompanyType: "independent",
                    InitialAdminUserName: "beta_admin",
                    Subsystems: ["finance"],
                    IssuedAtUtc: now.AddDays(-5),
                    ExpiresAtUtc: now.AddDays(5),
                    Nonce: VendorOperationalCommandRules.GenerateNonce(),
                    FiscalPeriodTitle: "سال مالی ۱۴۰۵",
                    FiscalPeriodStartDate: new DateOnly(2026, 3, 21),
                    FiscalPeriodEndDate: new DateOnly(2027, 3, 20),
                    ParentCompanyReference: null,
                    InitialAdminEmail: "admin@beta.invalid",
                    LicenseId: licenseId.ToString("D"),
                    Sequence: 2,
                    CompanyReference: secondCompanyRef);

                var secondProvJson = JsonSerializer.Serialize(secondPayload,
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
                db.ProvisioningRequests.Add(new VendorProvisioningRequest
                {
                    Id = Guid.NewGuid(),
                    CustomerId = customerId,
                    InstallationId = installationId,
                    RequestId = secondPayload.RequestId,
                    Nonce = secondPayload.Nonce,
                    PayloadJson = secondProvJson,
                    PayloadSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secondProvJson))).ToLowerInvariant(),
                    Status = "Confirmed",
                    CreatedAtUtc = now.AddDays(-5),
                    UpdatedAtUtc = now.AddDays(-5)
                });
            }

            await db.SaveChangesAsync(ct);
        }

        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true
        });
        await SignInAsync(client, factory, ct);

        return new Harness(
            factory, client, signingKey, customerAckKey, publicKeySpki,
            customerId, otherCustomerId, installationId, licenseId,
            customerNumber, installationCode, boundCompanyRef, secondCompanyRef,
            databaseName, configuredConnection);
    }

    private static async Task SignInAsync(HttpClient client, WebApplicationFactory<Program> factory, CancellationToken ct)
    {
        var token = await AntiforgeryAsync(client, ct);
        string userName;
        string authenticatorKey;
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            userName = await db.Users.AsNoTracking()
                .Where(u => u.UserName!.StartsWith("opcmd-admin-"))
                .Select(u => u.UserName!)
                .SingleAsync(ct);
            var users = scope.ServiceProvider.GetRequiredService<UserManager<VendorAdminUser>>();
            var user = await users.FindByNameAsync(userName);
            Assert.NotNull(user);
            authenticatorKey = (await users.GetAuthenticatorKeyAsync(user!))!;
        }

        using var pwdRes = await SendPostAsync(client, "/api/auth/password",
            new { userName, password = Password }, token, ct);
        Assert.Equal(HttpStatusCode.OK, pwdRes.StatusCode);

        var mfaToken = await AntiforgeryAsync(client, ct);
        using var mfaRes = await SendPostAsync(client, "/api/auth/totp/verify",
            new { code = GenerateTotpCode(authenticatorKey) }, mfaToken, ct);
        Assert.Equal(HttpStatusCode.OK, mfaRes.StatusCode);
    }

    private static async Task<string> AntiforgeryAsync(HttpClient client, CancellationToken ct)
    {
        using var response = await client.GetAsync("/api/auth/antiforgery", ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        var token = doc.RootElement.GetProperty("requestToken").GetString();
        Assert.False(string.IsNullOrWhiteSpace(token));
        return token!;
    }

    private static async Task<HttpResponseMessage> SendPostAsync(
        HttpClient client, string path, object body, string antiforgeryToken, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body)
        };
        request.Headers.Add("X-CSRF-TOKEN", antiforgeryToken);
        return await client.SendAsync(request, ct);
    }

    private static async Task<string?> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return doc.RootElement.TryGetProperty("error", out var prop) ? prop.GetString() : null;
    }

    private static string GenerateTotpCode(string base32Key)
    {
        var keyBytes = DecodeBase32(base32Key);
        var step = DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 30;
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(keyBytes, counter, hash);
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24)
                     | ((hash[offset + 1] & 0xff) << 16)
                     | ((hash[offset + 2] & 0xff) << 8)
                     | (hash[offset + 3] & 0xff);
        return (binary % 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
    }

    private static byte[] DecodeBase32(string input)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var cleaned = input.Replace(" ", string.Empty, StringComparison.Ordinal).TrimEnd('=').ToUpperInvariant();
        var output = new List<byte>(cleaned.Length * 5 / 8);
        var bits = 0;
        var value = 0;
        foreach (var ch in cleaned)
        {
            var idx = alphabet.IndexOf(ch);
            if (idx < 0) continue;
            value = (value << 5) | idx;
            bits += 5;
            if (bits >= 8)
            {
                output.Add((byte)((value >> (bits - 8)) & 0xff));
                bits -= 8;
            }
        }
        return output.ToArray();
    }

    private static async Task CreateDatabaseAsync(string baseConnection, string databaseName, CancellationToken ct)
    {
        var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
        await using var conn = new SqlConnection(master);
        await conn.OpenAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = $"CREATE DATABASE [{databaseName}];";
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static async Task DropDatabaseAsync(string baseConnection, string databaseName)
    {
        try
        {
            var master = new SqlConnectionStringBuilder(baseConnection) { InitialCatalog = "master" }.ConnectionString;
            await using var conn = new SqlConnection(master);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{databaseName}];";
            await cmd.ExecuteNonQueryAsync();
        }
        catch
        {
            // Best-effort cleanup of disposable test DB.
        }
    }

    private sealed class InMemoryOperationalCommandSigner(ECDsa key, string keyId) : IOperationalCommandSigningProvider
    {
        public ValueTask<LicenseSigningResult> SignAsync(
            ReadOnlyMemory<byte> canonicalPayload,
            CancellationToken cancellationToken = default)
        {
            var sig = key.SignData(
                canonicalPayload.Span,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return ValueTask.FromResult(LicenseSigningResult.Success(keyId, LicenseAlgorithms.EcdsaP256Sha256, sig));
        }
    }

    private sealed class Harness(
        WebApplicationFactory<Program> factory,
        HttpClient client,
        ECDsa signingKey,
        ECDsa customerAckKey,
        byte[] publicKeySpki,
        Guid customerId,
        Guid otherCustomerId,
        Guid installationId,
        Guid licenseId,
        string customerNumber,
        string installationCode,
        string boundCompanyReference,
        string secondBoundCompanyReference,
        string databaseName,
        string baseConnection) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;
        public HttpClient Client { get; } = client;
        public byte[] PublicKeySpki { get; } = publicKeySpki;
        public Guid CustomerId { get; } = customerId;
        public Guid OtherCustomerId { get; } = otherCustomerId;
        public Guid InstallationId { get; } = installationId;
        public Guid LicenseId { get; } = licenseId;
        public string CustomerNumber { get; } = customerNumber;
        public string InstallationCode { get; } = installationCode;
        public string BoundCompanyReference { get; } = boundCompanyReference;
        public string SecondBoundCompanyReference { get; } = secondBoundCompanyReference;

        public async Task<VendorOperationalCommand> GetCommandAsync(Guid id, CancellationToken ct)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await db.OperationalCommands.AsNoTracking().SingleAsync(command => command.Id == id, ct);
        }

        public async Task<string> GetPersistedStatusAsync(Guid id, CancellationToken ct)
        {
            await using var scope = Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VendorDbContext>();
            return await db.OperationalCommands.AsNoTracking()
                .Where(command => command.Id == id)
                .Select(command => command.Status)
                .SingleAsync(ct);
        }

        public VendorCommandAcknowledgementEnvelope SignAckV2(
            VendorOperationalCommand command,
            string? licenseIdOverride = null)
        {
            var started = DateTimeOffset.UtcNow.AddMilliseconds(-10);
            var completed = started.AddMilliseconds(10);
            var acknowledgement = new VendorCommandAcknowledgementV2(
                VendorCommandAcknowledgementValidator.SchemaVersionV2,
                Guid.NewGuid().ToString("D"),
                command.CommandId,
                Guid.NewGuid().ToString("D"),
                command.CustomerReference,
                command.InstallationCode,
                licenseIdOverride ?? command.LicenseId?.ToString("D"),
                command.CompanyReference,
                command.Action,
                command.Sequence,
                command.Nonce,
                command.PayloadSha256,
                VendorCommandAcknowledgementValidator.ResultApplied,
                started,
                completed,
                10,
                null);
            var json = VendorCommandAcknowledgementValidator.SerializeV2(acknowledgement);
            var signature = customerAckKey.SignData(
                Encoding.UTF8.GetBytes(json),
                HashAlgorithmName.SHA256,
                DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return new VendorCommandAcknowledgementEnvelope(
                VendorCommandAcknowledgementValidator.FormatVersionV2,
                CustomerAckKeyId,
                LicenseAlgorithms.EcdsaP256Sha256,
                json,
                Convert.ToBase64String(signature));
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
            signingKey.Dispose();
            customerAckKey.Dispose();
            await DropDatabaseAsync(baseConnection, databaseName);
        }
    }
}
