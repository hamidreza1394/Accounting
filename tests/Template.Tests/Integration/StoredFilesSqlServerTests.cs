using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Infrastructure.Files;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>The way back to the previous version, on a real SQL Server.</summary>
public sealed class StoredFilesSqlServerTests
{
    private const string PreviousMigration = "20261228060313_ReuseRemovedUnitCodes";

    [Fact]
    public async Task RestoringContent_ReleasesAPhotosDiskCopy_AndTheMigrationCanThenBeReverted()
    {
        Assert.SkipUnless(IntegrationDatabase.UsesSqlServer, "SQL Server is not configured (FARANOU_TEST_SQLSERVER).");
        var cancellationToken = TestContext.Current.CancellationToken;
        var connection = new SqlConnectionStringBuilder(IntegrationDatabase.SqlServerConnectionString!)
        {
            InitialCatalog = "FaranouTests_FILES_" + Guid.NewGuid().ToString("N")[..12],
        }.ConnectionString;
        var root = Path.Combine(Path.GetTempPath(), "faranou-file-restore", Guid.NewGuid().ToString("N"));
        await using var database = new Data.DatabaseContext(new DbContextOptionsBuilder<Data.DatabaseContext>()
            .UseSqlServer(connection, sql => sql.MigrationsAssembly(typeof(Data.DatabaseContext).Assembly.FullName))
            .Options);
        try
        {
            // The script reverses this one migration, so the database stops at it; later ones are reversed first.
            await database.GetService<IMigrator>().MigrateAsync("20261228104536_AddStoredFiles", cancellationToken);
            var tenant = new Domain.Tenant(Guid.NewGuid()) { Name = "مشتری" };
            var company = new Domain.Company { Name = "شرکت", IsActive = true, TenantId = tenant.Id };
            var employee = new Domain.CompanyEmployee
            {
                CompanyId = company.Id, EmployeeNumber = "P-1", FirstName = "علی", LastName = "محمدی",
                EmploymentStatus = Domain.CompanyEmployeeEmploymentStatus.Active,
            };
            database.AddRange(tenant, company, employee);
            await database.SaveChangesAsync(cancellationToken);

            var store = new DiskFileStore(new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { [DiskFileStore.RootSetting] = root }).Build());
            var files = new FileService(store, NullLogger<FileService>.Instance);
            using var staged = await files.StageAsync(database, tenant.Id, company.Id, Guid.Empty, "employee-photo",
                "image/png", [1, 2, 3], DateTime.UtcNow, cancellationToken);
            database.CompanyEmployeePhotos.Add(new Domain.CompanyEmployeePhoto
            {
                TenantId = tenant.Id, CompanyId = company.Id, EmployeeId = employee.Id, ContentType = "image/png",
                ContentLength = 3, Content = [], StoredFileId = staged.File.Id, UpdatedByUserId = Guid.NewGuid(),
            });
            await database.SaveChangesAsync(cancellationToken);
            staged.Keep();

            var folder = new DirectoryInfo(AppContext.BaseDirectory);
            while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Template.sln")))
            {
                folder = folder.Parent;
            }

            var rollback = await File.ReadAllTextAsync(
                Path.Combine(folder!.FullName, "scripts", "sql", "rollback-20261228104536-AddStoredFiles.sql"), cancellationToken);
            // The committed script is what EF would run today, behind its guard.
            var generated = database.GetService<IMigrator>().GenerateScript("20261228104536_AddStoredFiles", PreviousMigration);
            // EF numbers its variables across one context, so the numbers are not part of the comparison.
            static string Lines(string value) => System.Text.RegularExpressions.Regex.Replace(
                value.Replace("\r\n", "\n").Replace("\nGO", "").Trim('\uFEFF', '\n', ' '), "@var[0-9]*", "@var");
            Assert.EndsWith(Lines(generated), Lines(rollback), StringComparison.Ordinal);
            // While a file is only on disk, the script changes nothing.
            var refused = await Assert.ThrowsAsync<SqlException>(() => database.Database.ExecuteSqlRawAsync(rollback, cancellationToken));
            Assert.Equal(51300, refused.Number);

            var transfer = new FileTransferService(files, store, TimeProvider.System, NullLogger<FileTransferService>.Instance);
            var restored = await transfer.RestoreAsync(database, cancellationToken);

            Assert.Equal(TransferStatus.Moved, Assert.Single(restored).Status);
            var photo = await database.CompanyEmployeePhotos.AsNoTracking().SingleAsync(cancellationToken);
            Assert.Equal(new byte[] { 1, 2, 3 }, photo.Content);
            Assert.Null(photo.StoredFileId);

            database.ChangeTracker.Clear();
            await database.Database.ExecuteSqlRawAsync(rollback, cancellationToken);

            Assert.Equal(PreviousMigration, (await database.Database.GetAppliedMigrationsAsync(cancellationToken)).Last());
            var kept = await database.Database
                .SqlQueryRaw<long>("SELECT DATALENGTH([Content]) AS [Value] FROM [CompanyEmployeePhotos]")
                .SingleAsync(cancellationToken);
            Assert.Equal(3L, kept);
        }
        finally
        {
            await database.Database.EnsureDeletedAsync(CancellationToken.None);
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
