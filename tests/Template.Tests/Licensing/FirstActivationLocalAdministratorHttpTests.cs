using System.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Faranou.Licensing.Contracts;
using Infrastructure.Provisioning;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Single-file activation with a locally defined administrator (provisioning schema v6) and the write-free
/// inspect step, on the real host and real SQL Server.
/// </summary>
[Collection(ActivationHttp.CollectionName)]
public sealed class FirstActivationLocalAdministratorHttpTests : IClassFixture<ActivationFactory>
{
    private const string Activate = "/api/v1/licensing/activation";
    private const string Inspect = "/api/v1/licensing/activation/inspect";
    private const string UserName = "local.admin";
    private const string Email = "local.admin@example.test";
    // Generated per run: no literal credential-shaped value lives in the repository.
    private static readonly string Password = "Aa1!" + Guid.NewGuid().ToString("N");

    private readonly ActivationFactory _factory;

    public FirstActivationLocalAdministratorHttpTests(ActivationFactory factory) => _factory = factory;

    private async Task<HttpClient> PristineAsync()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        _factory.AcknowledgementSignerUnavailable = false;
        await _factory.ResetAsync();
        _factory.Logs.Messages.Clear();
        return _factory.CreateLocalBrowser();
    }

    private string Bundle(CustomerProvisioningPackage? package = null) =>
        _factory.Material.Bundle(package: package ?? _factory.Material.SignLocalAdministratorPackage());

    private static object Admin(string? userName = null, string? email = null, string? password = null) =>
        new { userName = userName ?? UserName, email = email ?? Email, password = password ?? Password };

    private async Task<(HttpStatusCode Status, string Body)> PostAsync(
        HttpClient client, string url, object body, bool antiforgery = true,
        (string Name, string Value)? header = null, string? host = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        if (antiforgery)
        {
            var (name, value) = await _factory.GetAntiforgeryAsync(client);
            request.Headers.Add(name, value);
        }

        if (header is { } extra)
            request.Headers.Add(extra.Name, extra.Value);
        if (host is not null)
            request.Headers.Host = host;
        var response = await client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    private Task<(HttpStatusCode Status, string Body)> ActivateAsync(HttpClient client, string bundle, object? administrator) =>
        PostAsync(client, Activate, new { bundleJson = bundle, confirmSoftwareProviderRisk = false, administrator });

    private static string? Code(string body) =>
        JsonDocument.Parse(body).RootElement.TryGetProperty("detail", out var detail) ? detail.GetString() : null;

    private async Task AssertNothingWrittenAsync()
    {
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
        Assert.Equal(0, await _factory.WithDatabaseAsync(db => db.SecurityAuditEvents.CountAsync()));
        Assert.Null(await _factory.RevocationStore.GetCurrentAsync());
    }

    [Fact]
    public async Task Pristine_V6_CreatesTheTypedAdministrator_WithoutAnyToken_AndPasswordSignInWorks()
    {
        var client = await PristineAsync();
        var bundle = Bundle();

        var (status, body) = await ActivateAsync(client, bundle, Admin());

        Assert.True(status == HttpStatusCode.OK, body);
        var result = JsonDocument.Parse(body).RootElement;
        Assert.Equal("completed", result.GetProperty("phase").GetString());
        var company = result.GetProperty("companies")[0];
        Assert.Equal(UserName, company.GetProperty("initialAdminUserName").GetString());
        Assert.Equal(JsonValueKind.Null, company.GetProperty("enrollmentToken").ValueKind);
        Assert.DoesNotContain(Password, body, StringComparison.Ordinal);
        // Activation creates no session.
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/v1/session")).StatusCode);

        await _factory.WithDatabaseAsync(async db =>
        {
            var claim = await db.ProvisioningRequestClaims.SingleAsync();
            Assert.NotNull(claim.EnrollmentConsumedAtUtc);
            Assert.False(claim.MustChangePassword);
            Assert.True(claim.EnrollmentExpiresAtUtc <= claim.AppliedAtUtc);
            var user = await db.Users.SingleAsync();
            Assert.Equal(UserName, user.Username);
            Assert.Equal(Email, user.EmailAddress);
            Assert.DoesNotContain(Password, user.Password!, StringComparison.Ordinal);
            // The company ends up with its licensed subsystem active under a v2 license.
            var module = await db.CompanyModuleActivations.SingleAsync();
            Assert.Equal("finance", module.SubsystemCode);
            Assert.True(module.IsEnabled);
            Assert.All(await db.SecurityAuditEvents.ToListAsync(),
                audit => Assert.DoesNotContain(Password, audit.DetailsJson ?? "", StringComparison.Ordinal));
            return 0;
        });
        Assert.NotEmpty(_factory.Logs.Messages);
        Assert.DoesNotContain(_factory.Logs.Messages, message => message.Contains(Password, StringComparison.Ordinal));

        var (again, againBody) = await ActivateAsync(client, bundle, Admin());
        Assert.Equal(HttpStatusCode.Conflict, again);
        Assert.Equal("activation_closed", Code(againBody));

        var login = await Browser.PostLoginAsync(client, UserName, Password);
        Assert.Equal(HttpStatusCode.Redirect, login.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/session")).StatusCode);
    }

    [Theory]
    [InlineData("missing", "activation_administrator_required")]
    [InlineData("short-name", "activation_administrator_invalid")]
    [InlineData("bad-characters", "activation_administrator_invalid")]
    [InlineData("infrastructure-name", "activation_administrator_invalid")]
    [InlineData("bad-email", "activation_administrator_invalid")]
    [InlineData("short-password", "activation_password_policy")]
    [InlineData("common-password", "activation_password_policy")]
    public async Task MissingOrInvalidAdministrator_WritesNothing(string scenario, string expected)
    {
        var client = await PristineAsync();
        var administrator = scenario switch
        {
            "missing" => null,
            "short-name" => Admin(userName: "ab"),
            "bad-characters" => Admin(userName: "کاربر مدیر"),
            "infrastructure-name" => Admin(userName: "FARANOU-TEST-MASTER"),
            "bad-email" => Admin(email: "not-an-address"),
            "short-password" => Admin(password: "Aa1!x"),
            _ => Admin(password: "password")
        };

        var (status, body) = await ActivateAsync(client, Bundle(), administrator);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected, Code(body));
        await AssertNothingWrittenAsync();
    }

    [Fact]
    public async Task ATakenAdministratorName_IsScopedToThePackagesTenant_AndTheEmailStaysServerWide()
    {
        await PristineAsync();
        var existing = await _factory.WithDatabaseAsync(async db =>
        {
            var own = new Domain.Tenant { Name = "own", CustomerReference = "customer-own" };
            var other = new Domain.Tenant { Name = "other", CustomerReference = "customer-other" };
            db.Tenants.AddRange(own, other);
            var user = await TestData.AddUserAsync(db);
            var row = await db.Users.SingleAsync(item => item.Id == user.Id);
            row.TenantId = own.Id;
            await db.SaveChangesAsync();
            return user;
        });
        using var scope = _factory.Services.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<CustomerProvisioningApplyService>();
        var token = TestContext.Current.CancellationToken;

        Assert.Equal(CustomerProvisioningApplyService.AdministratorConflict, await apply.CheckAdministratorAvailableAsync(
            existing.Username, "fresh.admin@example.test", "customer-own", token));
        Assert.Null(await apply.CheckAdministratorAvailableAsync(
            existing.Username, "fresh.admin@example.test", "customer-other", token));
        Assert.Equal(CustomerProvisioningApplyService.AdministratorConflict, await apply.CheckAdministratorAvailableAsync(
            "fresh.admin", $"{existing.Username}@example.test", "customer-other", token));
    }

    [Fact]
    public async Task ATakenAdministratorNameOrEmail_IsDetectedByTheWriteFreeCheck_CaseInsensitively()
    {
        // A door that is still open never has a foreign user behind it (an Unlicensed database is empty; in
        // BootstrapPending only the provisioned administrator of the earlier file exists), so the check that
        // CustomerActivationService runs before the first key, binding, revocation state or row is written is
        // exercised against the real database directly: the package's tenant for the name, the whole server for the
        // e-mail, any letter case.
        await PristineAsync();
        var existing = await _factory.WithDatabaseAsync(db => TestData.AddUserAsync(db));
        using var scope = _factory.Services.CreateScope();
        var apply = scope.ServiceProvider.GetRequiredService<CustomerProvisioningApplyService>();
        var cancellationToken = TestContext.Current.CancellationToken;

        Assert.Equal(CustomerProvisioningApplyService.AdministratorConflict, await apply.CheckAdministratorAvailableAsync(
            existing.Username.ToUpperInvariant(), "fresh.admin@example.test", "no-such-customer", cancellationToken));
        Assert.Equal(CustomerProvisioningApplyService.AdministratorConflict, await apply.CheckAdministratorAvailableAsync(
            "fresh.admin", $"{existing.Username.ToUpperInvariant()}@EXAMPLE.TEST", "no-such-customer", cancellationToken));
        Assert.Null(await apply.CheckAdministratorAvailableAsync("fresh.admin", "fresh.admin@example.test", "no-such-customer", cancellationToken));
        // The check itself writes nothing.
        Assert.Equal((0, 0, 1, 0, 0), await _factory.CountsAsync());
        Assert.Equal(0, await _factory.WithDatabaseAsync(db => db.SecurityAuditEvents.CountAsync()));
    }

    [Fact]
    public async Task OlderSchema_RefusesAnAdministrator_AndCreatesNothing()
    {
        var client = await PristineAsync();

        var (status, body) = await ActivateAsync(client, _factory.Material.Bundle(), Admin());

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("activation_administrator_invalid", Code(body));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task V6PackageBesideAnotherPackage_IsRefused()
    {
        var client = await PristineAsync();
        var envelope = _factory.Material.SignLicense().Envelope;
        var bundle = JsonSerializer.Serialize(new CustomerActivationBundle(
            CustomerActivationBundle.CurrentFormatVersion,
            JsonSerializer.Serialize(envelope, ActivationHttp.Web),
            ActivationMaterial.Snapshot(),
            new[] { _factory.Material.SignLocalAdministratorPackage(), _factory.Material.SignPackage() }),
            ActivationHttp.Web);

        var (status, body) = await ActivateAsync(client, bundle, Admin());

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("activation_bundle_invalid", Code(body));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
    }

    [Fact]
    public async Task ConcurrentRequests_CreateOneAdministrator()
    {
        var client = await PristineAsync();
        var bundle = Bundle();
        var (name, value) = await _factory.GetAntiforgeryAsync(client);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(index =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, Activate)
            {
                Content = JsonContent.Create(new
                {
                    bundleJson = bundle,
                    confirmSoftwareProviderRisk = false,
                    administrator = Admin(userName: "admin" + index, email: $"admin{index}@example.test")
                })
            };
            request.Headers.Add(name, value);
            return client.SendAsync(request);
        }));

        Assert.Single(responses, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Equal((1, 1, 1, 1, 1), await _factory.CountsAsync());
    }

    [Fact]
    public async Task UnavailableSigner_IsRetryable_WritesNoState_AndTheSameFileSucceedsLater()
    {
        var client = await PristineAsync();
        var bundle = Bundle();
        _factory.AcknowledgementSignerUnavailable = true;

        var (status, body) = await ActivateAsync(client, bundle, Admin());

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("provisioning_acknowledgement_signer_unavailable", Code(body));
        Assert.Equal((0, 0, 0, 0, 0), await _factory.CountsAsync());
        Assert.Null(await _factory.RevocationStore.GetCurrentAsync());

        _factory.AcknowledgementSignerUnavailable = false;
        var (retry, retryBody) = await ActivateAsync(client, bundle, Admin());
        Assert.True(retry == HttpStatusCode.OK, retryBody);
    }

    [Fact]
    public async Task Inspect_AnswersOnlyNameAndAdministratorNeed_AndWritesNothing()
    {
        var client = await PristineAsync();

        var (status, body) = await PostAsync(client, Inspect, new { bundleJson = Bundle() });
        Assert.True(status == HttpStatusCode.OK, body);
        var result = JsonDocument.Parse(body).RootElement;
        Assert.Equal(["companyName", "requiresAdministrator"], result.EnumerateObject().Select(item => item.Name));
        Assert.Equal("شرکت فعال‌سازی نخست", result.GetProperty("companyName").GetString());
        Assert.True(result.GetProperty("requiresAdministrator").GetBoolean());

        var (older, olderBody) = await PostAsync(client, Inspect, new { bundleJson = _factory.Material.Bundle() });
        Assert.True(older == HttpStatusCode.OK, olderBody);
        Assert.False(JsonDocument.Parse(olderBody).RootElement.GetProperty("requiresAdministrator").GetBoolean());

        await AssertNothingWrittenAsync();
    }

    [Theory]
    [InlineData("tampered-package", "provisioning_signature_invalid")]
    [InlineData("untrusted-package-key", "provisioning_trusted_key_unknown")]
    [InlineData("tampered-license", "signature_invalid")]
    [InlineData("expired", "provisioning_package_expired")]
    [InlineData("clock-behind", "provisioning_package_not_yet_valid")]
    [InlineData("other-installation", "provisioning_installation_mismatch")]
    [InlineData("other-customer", "provisioning_customer_mismatch")]
    public async Task Inspect_RefusesWithTheSpecificCode_AndWritesNothing(string scenario, string expected)
    {
        var client = await PristineAsync();
        var package = _factory.Material.SignLocalAdministratorPackage();
        var license = _factory.Material.SignLicense().Envelope;
        package = scenario switch
        {
            "tampered-package" => package with { PayloadJson = package.PayloadJson.Replace("independent", "parent", StringComparison.Ordinal) },
            "untrusted-package-key" => package with { KeyId = "unknown-key" },
            "expired" => _factory.Material.SignLocalAdministratorPackage(DateTimeOffset.UtcNow.AddDays(-31)),
            "clock-behind" => _factory.Material.SignLocalAdministratorPackage(DateTimeOffset.UtcNow.AddHours(1)),
            "other-installation" => _factory.Material.SignLocalAdministratorPackage(installationId: "another-installation"),
            "other-customer" => _factory.Material.SignLocalAdministratorPackage(customerReference: "another-customer"),
            _ => package
        };
        if (scenario == "tampered-license")
            license = license with { PayloadJson = license.PayloadJson.Replace("\"finance\"", "\"sales\"", StringComparison.Ordinal) };

        var (status, body) = await PostAsync(
            client, Inspect, new { bundleJson = _factory.Material.Bundle(license, package) });

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(expected, Code(body));
        await AssertNothingWrittenAsync();
    }

    [Fact]
    public async Task Inspect_HasTheSameDoorGuardsAsActivation()
    {
        var client = await PristineAsync();
        var request = new { bundleJson = Bundle() };

        var remote = await PostAsync(_factory.CreateLocalBrowser("10.0.0.7"), Inspect, request);
        Assert.Equal((HttpStatusCode.Forbidden, "activation_local_only"), (remote.Status, Code(remote.Body)));
        var forwarded = await PostAsync(client, Inspect, request, header: ("X-Forwarded-For", "127.0.0.1"));
        Assert.Equal(HttpStatusCode.Forbidden, forwarded.Status);
        var foreignHost = await PostAsync(client, Inspect, request, host: "faranou.example.test");
        Assert.NotEqual(HttpStatusCode.OK, foreignHost.Status);
        var noToken = await PostAsync(client, Inspect, request, antiforgery: false);
        Assert.Equal((HttpStatusCode.BadRequest, "activation_antiforgery_invalid"), (noToken.Status, Code(noToken.Body)));
        var oversized = await PostAsync(client, Inspect, new { bundleJson = new string('x', 1_100_000) });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.Status);

        await AssertNothingWrittenAsync();
    }

    [Fact]
    public async Task OperatorApplyPath_RefusesV6()
    {
        await PristineAsync();
        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CustomerProvisioningApplyService>();

        var result = await service.ApplyAsync(
            _factory.Material.SignLocalAdministratorPackage(), TestContext.Current.CancellationToken);

        Assert.Equal("provisioning_administrator_required", result.ErrorCode);
        Assert.Null(result.Acknowledgement);
        await AssertNothingWrittenAsync();
    }
}
