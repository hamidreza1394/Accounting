using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Infrastructure.Files;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>Where the bytes of an attachment go, over the same host: the store, retention, transfer and way back.</summary>
public sealed partial class WarehouseHttpTests
{
    private const string AdminUrl = "/api/v1/admin/file-storage";

    private sealed class LaterClock(TimeSpan later) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + later;
    }

    private T Service<T>() where T : notnull => factory.Services.GetRequiredService<T>();

    private async Task<(Setup Setup, HttpClient Client, string Path, Guid Id)> UploadAsync(byte[] content, string name = "نامه.txt")
    {
        var setup = await SeedAsync();
        var client = await SignInAsync(setup);
        var warehouse = await CreateAsync(client, setup, "الف");
        var path = $"{Url}/{Id(warehouse)}/attachments";
        var id = Guid.NewGuid();
        var sent = await PostAsync(client, path,
            new { periodId = setup.PeriodId, uploadId = id, name, content = Convert.ToBase64String(content) });
        Assert.Equal(HttpStatusCode.NoContent, sent.StatusCode);
        return (setup, client, path, id);
    }

    private Task<(Domain.WarehouseAttachment Attachment, Domain.StoredFile? File)> StoredAsync(Guid attachmentId) =>
        factory.WithDatabaseAsync(async db =>
        {
            var attachment = await db.WarehouseAttachments.AsNoTracking().SingleAsync(x => x.Id == attachmentId, Token);
            var file = await db.StoredFiles.AsNoTracking().SingleOrDefaultAsync(x => x.Id == attachment.StoredFileId, Token);
            return (attachment, file);
        });

    [Fact]
    public async Task AnUploadLivesInTheStore_UnderItsTenantAndCompany_AndTheDatabaseKeepsNoBytes()
    {
        var (setup, client, path, id) = await UploadAsync([1, 2, 3]);
        using var _ = client;

        var (attachment, file) = await StoredAsync(id);

        Assert.Empty(attachment.Content);
        Assert.NotNull(file);
        Assert.StartsWith($"{attachment.TenantId:N}/{setup.Company.Id:N}/{DateTime.UtcNow:yyyy}/", file.RelativePath, StringComparison.Ordinal);
        Assert.Equal(FileService.Hash([1, 2, 3]), file.Sha256);
        Assert.Equal(new byte[] { 1, 2, 3 }, await client.GetByteArrayAsync($"{path}/{id}", Token));

        // A file that went missing is reported, not served as empty.
        Service<IFileStore>().Delete(file.RelativePath);
        await RefusedAsync(await client.GetAsync($"{path}/{id}", Token), HttpStatusCode.ServiceUnavailable, "file_unavailable");
    }

    [Theory]
    [InlineData("tool.exe", new byte[] { 1 })]
    [InlineData("letter.txt", new byte[] { 0x4D, 0x5A, 0, 0 })]
    [InlineData("scan.pdf", new byte[] { 1, 2, 3 })]
    public async Task ARefusedFileLeavesNeitherARowNorAFile(string name, byte[] content)
    {
        var setup = await SeedAsync();
        using var client = await SignInAsync(setup);
        var warehouse = await CreateAsync(client, setup, "الف");

        var sent = await PostAsync(client, $"{Url}/{Id(warehouse)}/attachments",
            new { periodId = setup.PeriodId, uploadId = Guid.NewGuid(), name, content = Convert.ToBase64String(content) });

        Assert.Equal(HttpStatusCode.BadRequest, sent.StatusCode);
        Assert.False(await factory.WithDatabaseAsync(db => db.StoredFiles.AnyAsync(x => x.CompanyId == setup.Company.Id, Token)));
        Assert.DoesNotContain(Service<IFileStore>().Enumerate(), x => x.RelativePath.Contains($"/{setup.Company.Id:N}/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ARemovedFileIsKeptThirtyDays_ThenDeleted_AndAReferencedOneNeverIs()
    {
        var (setup, client, path, id) = await UploadAsync([7, 7]);
        using var _ = client;
        var (_, file) = await StoredAsync(id);
        var keptId = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(client, path,
            new { periodId = setup.PeriodId, uploadId = keptId, name = "b.txt", content = Convert.ToBase64String([8]) })).StatusCode);
        var (_, kept) = await StoredAsync(keptId);

        Assert.Equal(HttpStatusCode.NoContent, (await PostAsync(client, $"{path}/{id}/delete", new { periodId = setup.PeriodId })).StatusCode);
        var released = await factory.WithDatabaseAsync(db => db.StoredFiles.AsNoTracking().SingleAsync(x => x.Id == file!.Id, Token));
        Assert.NotNull(released.DeletedAtUtc);
        Assert.Equal(released.DeletedAtUtc + FileService.Retention, released.PurgeAfterUtc);

        async Task MaintainAsync(TimeSpan later)
        {
            var maintenance = new FileMaintenanceService(Service<IServiceScopeFactory>(), Service<IFileStore>(), new LaterClock(later),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<FileMaintenanceService>.Instance);
            await factory.WithDatabaseAsync(db => maintenance.RunAsync(db, Token));
        }

        await MaintainAsync(TimeSpan.FromDays(29));
        Assert.NotNull(await Service<IFileStore>().ReadAsync(file!.RelativePath, Token));

        await MaintainAsync(TimeSpan.FromDays(31));
        Assert.Null(await Service<IFileStore>().ReadAsync(file.RelativePath, Token));
        Assert.False(await factory.WithDatabaseAsync(db => db.StoredFiles.AnyAsync(x => x.Id == file.Id, Token)));
        Assert.NotNull(await Service<IFileStore>().ReadAsync(kept!.RelativePath, Token));
    }

    [Fact]
    public async Task AnotherCompanysFileCannotBeAttached_AndIsNotReadForIt()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "Composite foreign keys need SQL Server (FARANOU_TEST_SQLSERVER).");
        var (_, first, _, firstId) = await UploadAsync([1]);
        var (other, second, _, secondId) = await UploadAsync([2]);
        using var a = first;
        using var b = second;
        var (_, foreign) = await StoredAsync(firstId);
        var (mine, _) = await StoredAsync(secondId);

        await Assert.ThrowsAnyAsync<Exception>(() => factory.WithDatabaseAsync(db => db.WarehouseAttachments
            .Where(x => x.Id == secondId).ExecuteUpdateAsync(s => s.SetProperty(x => x.StoredFileId, foreign!.Id), Token)));
        Assert.Null(await factory.WithDatabaseAsync(db =>
            Service<FileService>().ReadAsync(db, mine.TenantId, other.Company.Id, foreign!.Id, Token)));
    }

    [Fact]
    public async Task OldContentIsCopiedOnce_Kept_AndCanBeRestored()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "The transfer needs transactions (FARANOU_TEST_SQLSERVER).");
        var (setup, client, path, id) = await UploadAsync([4, 5]);
        using var _ = client;
        // A row as the previous version wrote it: the bytes in the database, no stored file.
        await factory.WithDatabaseAsync(db => db.WarehouseAttachments.Where(x => x.Id == id).ExecuteUpdateAsync(
            s => s.SetProperty(x => x.StoredFileId, (Guid?)null).SetProperty(x => x.Content, new byte[] { 4, 5 }), Token));
        var transfer = Service<FileTransferService>();

        var moved = await factory.WithDatabaseAsync(db => transfer.MigrateAsync(db, (_, _) => { }, Token));
        var again = await factory.WithDatabaseAsync(db => transfer.MigrateAsync(db, (_, _) => { }, Token));

        Assert.Equal(TransferStatus.Moved, Assert.Single(moved, x => x.AttachmentId == id).Status);
        Assert.DoesNotContain(again, x => x.AttachmentId == id);
        var (attachment, file) = await StoredAsync(id);
        Assert.Equal(new byte[] { 4, 5 }, attachment.Content);
        Assert.Equal(FileService.Hash([4, 5]), file!.Sha256);
        Assert.Equal(new byte[] { 4, 5 }, await client.GetByteArrayAsync($"{path}/{id}", Token));

        // The way back fills only the rows the new version wrote, which have no bytes in the database.
        await factory.WithDatabaseAsync(db => db.WarehouseAttachments.Where(x => x.Id == id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, Array.Empty<byte>()), Token));
        var restored = await factory.WithDatabaseAsync(db => transfer.RestoreAsync(db, Token));

        Assert.Equal(TransferStatus.Moved, Assert.Single(restored, x => x.AttachmentId == id).Status);
        Assert.Equal(new byte[] { 4, 5 }, (await StoredAsync(id)).Attachment.Content);
    }

    private sealed class RefusedAttachmentSave : DbCommandInterceptor
    {
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default) => Refuse(command, result);

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default) => Refuse(command, result);

        private static ValueTask<InterceptionResult<T>> Refuse<T>(DbCommand command, InterceptionResult<T> result) =>
            command.CommandText.Contains("INSERT INTO [WarehouseAttachments]", StringComparison.Ordinal)
            || command.CommandText.Contains("MERGE [WarehouseAttachments]", StringComparison.Ordinal)
                ? throw new InvalidOperationException("The database refused the attachment.")
                : ValueTask.FromResult(result);
    }

    [Fact]
    public async Task WhenTheDatabaseRefusesTheUpload_NoFileAndNoRowStay()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "Commands are only intercepted on a relational database.");
        var setup = await SeedAsync();
        using var host = factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(
            services => services.ConfigureDbContext<Data.DatabaseContext>(options => options.AddInterceptors(new RefusedAttachmentSave()))));
        using var client = await SignInAsync(setup, host);
        var warehouse = await CreateAsync(client, setup, "الف");

        var sent = await PostAsync(client, $"{Url}/{Id(warehouse)}/attachments",
            new { periodId = setup.PeriodId, uploadId = Guid.NewGuid(), name = "a.txt", content = Convert.ToBase64String([1]) });

        Assert.False(sent.IsSuccessStatusCode);
        Assert.False(await factory.WithDatabaseAsync(db => db.StoredFiles.AnyAsync(x => x.CompanyId == setup.Company.Id, Token)));
        Assert.DoesNotContain(Service<IFileStore>().Enumerate(),
            x => x.RelativePath.Contains($"/{setup.Company.Id:N}/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WhenTheFolderCannotBeWritten_TheUploadIsRefused_AndNothingIsRecorded()
    {
        var setup = await SeedAsync();
        var blocker = Path.GetTempFileName();
        using var host = factory.WithWebHostBuilder(builder => builder.UseSetting(DiskFileStore.RootSetting, Path.Combine(blocker, "files")));
        using var client = await SignInAsync(setup, host);
        var warehouse = await CreateAsync(client, setup, "الف");

        var sent = await PostAsync(client, $"{Url}/{Id(warehouse)}/attachments",
            new { periodId = setup.PeriodId, uploadId = Guid.NewGuid(), name = "a.txt", content = Convert.ToBase64String([1]) });

        await RefusedAsync(sent, HttpStatusCode.ServiceUnavailable, "file_store_unavailable");
        Assert.False(await factory.WithDatabaseAsync(db => db.WarehouseAttachments.AnyAsync(x => x.CompanyId == setup.Company.Id, Token)));
        File.Delete(blocker);
    }

    [Fact]
    public async Task FileStorageAdministrationIsForTheInstallationAdministratorOnly()
    {
        var (setup, client, _, _) = await UploadAsync([1]);
        using var _ = client;
        foreach (var path in new[] { AdminUrl, $"{AdminUrl}/files", $"{AdminUrl}/transfer" })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path, Token)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(client, $"{AdminUrl}/transfer/start", new { backupConfirmed = true })).StatusCode);

        var admin = await factory.WithDatabaseAsync(async db =>
        {
            var user = await TestData.AddUserAsync(db);
            var role = await db.Roles.FirstOrDefaultAsync(x => x.Name == Constants.Role.Admin);
            if (role is null)
            {
                role = new Domain.Role(Constants.Role.Admin) { IsActive = true };
                db.Roles.Add(role);
                await db.SaveChangesAsync();
            }

            var row = await db.Users.SingleAsync(x => x.Id == user.Id);
            row.RoleId = role.Id;
            row.TenantId = TradeHttp.DeploymentTenantId;
            await db.SaveChangesAsync();
            return user;
        });
        using var manager = TradeHttp.Create(factory, out var unused);
        await Browser.SignInAsync(manager, admin);

        var status = await ReadAsync(await manager.GetAsync(AdminUrl, Token));
        Assert.True(status.GetProperty("available").GetBoolean());
        Assert.Contains(status.GetProperty("companies").EnumerateArray(),
            x => x.GetProperty("companyId").GetGuid() == setup.Company.Id && x.GetProperty("files").GetInt32() == 1);
        var listed = await ReadAsync(await manager.GetAsync($"{AdminUrl}/files?recycled=false", Token));
        Assert.True(listed.GetProperty("total").GetInt32() >= 1);
        Assert.False(listed.GetProperty("items")[0].TryGetProperty("relativePath", out var hidden));
        await RefusedAsync(await PostAsync(manager, $"{AdminUrl}/transfer/start", new { backupConfirmed = false }), HttpStatusCode.BadRequest);
        // Without the anti-forgery token nothing starts.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await manager.PostAsJsonAsync($"{AdminUrl}/transfer/start", new { backupConfirmed = true }, Token)).StatusCode);
        Assert.True((await PostAsync(manager, $"{AdminUrl}/check", new { })).IsSuccessStatusCode);
        // A stop names the run it was meant for; a run that is not going on is never stopped.
        await RefusedAsync(await PostAsync(manager, $"{AdminUrl}/transfer/stop", new { runId = Guid.NewGuid() }), HttpStatusCode.Conflict);
    }
}
