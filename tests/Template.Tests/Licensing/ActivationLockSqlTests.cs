using System.Security.Claims;
using Infrastructure.Licensing;
using Infrastructure.Provisioning;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The activation SQL application lock between connections, on real SQL Server.</summary>
[Collection(ActivationHttp.CollectionName)]
public sealed class ActivationLockSqlTests
{
    private static async Task<ActivationFactory> PristineAsync()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "FARANOU_TEST_SQLSERVER is required.");
        var factory = new ActivationFactory();
        await factory.InitializeAsync();
        await factory.ResetAsync();
        return factory;
    }

    private static Data.DatabaseContext Database(IServiceScope scope) =>
        scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();

    private static async Task<IServiceScope> HoldAsActivationAsync(ActivationFactory factory)
    {
        var scope = factory.Services.CreateScope();
        await Database(scope).Database.OpenConnectionAsync(TestContext.Current.CancellationToken);
        Assert.True(await ActivationSqlLock.TryAcquireAsync(Database(scope), TestContext.Current.CancellationToken));
        return scope;
    }

    private static async Task ReleaseAsync(IServiceScope scope)
    {
        await ActivationSqlLock.ReleaseQuietlyAsync(Database(scope), NullLogger.Instance);
        await Database(scope).Database.CloseConnectionAsync();
        scope.Dispose();
    }

    [Fact]
    public async Task ActivationAndUserNameClaims_ExcludeEachOther_WhileClaimsShareTheLock()
    {
        using var factory = await PristineAsync();
        var token = TestContext.Current.CancellationToken;
        using var first = factory.Services.CreateScope();
        using var second = factory.Services.CreateScope();

        var activation = await HoldAsActivationAsync(factory);
        Assert.Null(await ActivationSqlLock.TryHoldOffActivationAsync(Database(first), NullLogger.Instance, token));
        await ReleaseAsync(activation);

        var one = await ActivationSqlLock.TryHoldOffActivationAsync(Database(first), NullLogger.Instance, token);
        var two = await ActivationSqlLock.TryHoldOffActivationAsync(Database(second), NullLogger.Instance, token);
        Assert.NotNull(one);
        Assert.NotNull(two);
        using var blocked = factory.Services.CreateScope();
        await Database(blocked).Database.OpenConnectionAsync(token);
        Assert.False(await ActivationSqlLock.TryAcquireAsync(Database(blocked), token));

        await one.DisposeAsync();
        await two.DisposeAsync();
        Assert.True(await ActivationSqlLock.TryAcquireAsync(Database(blocked), token));
        await ActivationSqlLock.ReleaseQuietlyAsync(Database(blocked), NullLogger.Instance);
        await Database(blocked).Database.CloseConnectionAsync();
    }

    [Fact]
    public async Task AnApplyInsideAnActivation_ReleasesOnlyItsOwnHold()
    {
        using var factory = await PristineAsync();
        var token = TestContext.Current.CancellationToken;
        var activation = await HoldAsActivationAsync(factory);

        // The provisioning apply takes its shared hold on the activation's own context and connection.
        var nested = await ActivationSqlLock.TryHoldOffActivationAsync(Database(activation), NullLogger.Instance, token);
        Assert.NotNull(nested);
        await nested.DisposeAsync();

        Assert.Equal(System.Data.ConnectionState.Open, Database(activation).Database.GetDbConnection().State);
        using var other = factory.Services.CreateScope();
        Assert.Null(await ActivationSqlLock.TryHoldOffActivationAsync(Database(other), NullLogger.Instance, token));
        await ReleaseAsync(activation);
    }

    [Fact]
    public async Task UserCreationDuringAnActivation_IsRefused_AndWritesNothing()
    {
        using var factory = await PristineAsync();
        var token = TestContext.Current.CancellationToken;
        var admin = await factory.WithDatabaseAsync(async db =>
        {
            var seeded = await TestData.AddUserAsync(db);
            var role = await db.Roles.SingleOrDefaultAsync(item => item.Name == Constants.Role.Admin)
                ?? db.Roles.Add(new Domain.Role(Constants.Role.Admin)).Entity;
            role.IsActive = true;
            (await db.Users.SingleAsync(item => item.Id == seeded.Id)).Role = role;
            await db.SaveChangesAsync();
            return seeded;
        });
        var request = new Server.Api.CreateUserRequest("fresh.user", "نام", "خانوادگی", null, null,
            "Aa1!" + Guid.NewGuid().ToString("N"), null, true);
        request = request with { ConfirmPassword = request.Password };

        var activation = await HoldAsActivationAsync(factory);
        using var scope = factory.Services.CreateScope();
        var result = await Server.Api.UserAdministrationEndpoints.CreateUserAsync(
            new DefaultHttpContext { RequestServices = scope.ServiceProvider },
            new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, admin.Id.ToString()), new Claim("AccountKind", "User")], "test")),
            request, new AlwaysValidAntiforgery(), Database(scope),
            scope.ServiceProvider.GetRequiredService<Infrastructure.Security.PasswordHashService>(), TimeProvider.System, token);
        await ReleaseAsync(activation);

        Assert.Equal(StatusCodes.Status409Conflict, (result as IStatusCodeHttpResult)?.StatusCode);
        Assert.Equal(1, (await factory.CountsAsync()).Users);
    }

    [Fact]
    public async Task IdentityRecovery_WaitsForTheSqlLockOfAnotherConnection()
    {
        using var factory = await PristineAsync();
        var client = factory.CreateLocalBrowser();
        var activated = await factory.PostActivationAsync(client, factory.Material.Bundle());
        Assert.True(activated.IsSuccessStatusCode, await activated.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var directory = Directory.CreateTempSubdirectory("faranou-recovery-lock-").FullName;
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [InstallationBindingStore.DirectoryKey] = directory })
            .Build();
        var store = new InstallationBindingStore(configuration);
        var recovery = new InstallationIdentityRecoveryService(
            factory.Services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new CustomerProvisioningSettings()),
            Options.Create(new WindowsCngCustomerAcknowledgementSigningOptions()),
            Options.Create(new LicenseRuntimeGateOptions()),
            store, new NoKeys(), configuration,
            NullLogger<InstallationIdentityRecoveryService>.Instance)
        {
            RetryDelays = [TimeSpan.FromMilliseconds(50)]
        };

        var activation = await HoldAsActivationAsync(factory);
        try
        {
            await recovery.StartAsync(TestContext.Current.CancellationToken);
            Assert.False(recovery.Retries.IsCompleted);
            Assert.False(File.Exists(Path.Combine(directory, InstallationBindingStore.FileName)));
        }
        finally
        {
            await ReleaseAsync(activation);
        }

        await recovery.Retries.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        await recovery.StopAsync(TestContext.Current.CancellationToken);
        store.Reload();
        Assert.Equal(ActivationHttp.InstallationId, store.Current?.InstallationId);
        Directory.Delete(directory, recursive: true);
    }

    private sealed class NoKeys : IActivationKeyProvisioner
    {
        public Task<ActivationKeyResult> EnsureAsync(string installationId, bool confirmSoftwareProviderRisk,
            bool createMissing = true, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ActivationKeyResult(true, null));
    }

    private sealed class AlwaysValidAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => GetTokens(httpContext);
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => new("token", "cookie", "field", "header");
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public void SetCookieTokenAndHeader(HttpContext httpContext) { }
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
    }
}
