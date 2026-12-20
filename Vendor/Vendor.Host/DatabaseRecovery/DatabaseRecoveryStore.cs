using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using Faranou.Vendor.Host.Signing.Development;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>
/// Decrypted payload of the protected recovery store. Lives only in process memory and inside the
/// Data Protection ciphertext on disk; never written as plain JSON or returned to HTTP clients.
/// </summary>
internal sealed record DatabaseRecoveryEnvelope(
    int Version,
    string? RuntimeConnection,
    string? MigrationConnection,
    DateTimeOffset SavedAtUtc);

/// <summary>
/// Secret-free local audit entry appended to the <c>.audit</c> file when the Vendor database is unreachable
/// (or <see cref="Faranou.Vendor.Persistence.Auditing.IVendorAuditWriter"/> fails). Fixed shape: no free-text fields.
/// </summary>
public sealed record LocalRecoveryAuditEntry(
    DateTimeOffset AtUtc,
    string Step,
    string Outcome,
    string Code,
    string CorrelationId,
    string ActorKind);

internal interface IDatabaseRecoveryStore
{
    Task SaveRuntimeConnectionAsync(
        string runtimeConnection,
        string? migrationConnection,
        CancellationToken cancellationToken);

    Task SaveMigrationConnectionAsync(string migrationConnection, CancellationToken cancellationToken);

    Task<DatabaseRecoveryEnvelope?> LoadAsync(CancellationToken cancellationToken);

    Task AppendLocalAuditAsync(LocalRecoveryAuditEntry entry, CancellationToken cancellationToken);
}

/// <summary>Store failure carrying a stable code and hand-written Persian text (never inner exception text).</summary>
internal sealed class DatabaseRecoveryStoreException(string code, string safeMessageFa) : Exception(safeMessageFa)
{
    internal string Code { get; } = code;
    internal string SafeMessageFa { get; } = safeMessageFa;
}

/// <summary>
/// Persists recovery connection strings encrypted with ASP.NET Core Data Protection
/// (<c>Faranou.Vendor.DatabaseRecovery.ConnectionStrings.v1</c>) into a non-<c>.json</c> binary file
/// (<c>.dat</c>) under an owner-only directory outside <c>wwwroot</c>. Writes are atomic (temporary file in
/// the same directory, <c>0600</c> on Unix set at creation and re-asserted before rename, then
/// <see cref="File.Move(string, string, bool)"/>), verified by decrypting and comparing the read-back bytes,
/// and roll back to the previous file bytes if write or read-back verification fails.
/// </summary>
internal sealed class DatabaseRecoveryStore : IDatabaseRecoveryStore
{
    public const string ProtectorPurpose = "Faranou.Vendor.DatabaseRecovery.ConnectionStrings.v1";
    public const string StoreDirectoryConfigKey = "DatabaseRecovery:StoreDirectory";
    public const string ProtectedFileName = "connection-settings.dat";
    public const string LocalAuditFileName = "recovery-events.audit";

    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly IDataProtector _protector;
    private readonly IConfiguration _configuration;
    private readonly string? _webRootPath;
    private readonly string? _contentRootPath;
    private readonly ILogger<DatabaseRecoveryStore> _logger;
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    public DatabaseRecoveryStore(
        IDataProtectionProvider dataProtectionProvider,
        IConfiguration configuration,
        string? webRootPath = null,
        string? contentRootPath = null,
        ILogger<DatabaseRecoveryStore>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(dataProtectionProvider);
        ArgumentNullException.ThrowIfNull(configuration);
        _protector = dataProtectionProvider.CreateProtector(ProtectorPurpose);
        _configuration = configuration;
        _webRootPath = webRootPath;
        _contentRootPath = contentRootPath;
        _logger = logger ?? NullLogger<DatabaseRecoveryStore>.Instance;
    }

    /// <summary>Test-only seam invoked after File.Move but before read-back verification.</summary>
    internal Func<string, CancellationToken, Task>? AfterWriteBeforeVerifyForTests { get; set; }

    /// <summary>
    /// Resolves the store directory: explicit <c>DatabaseRecovery:StoreDirectory</c> (must be a fully qualified
    /// path) or the default <c>LocalApplicationData/Faranou/Vendor/DatabaseRecovery</c>. Never inside <c>wwwroot</c>.
    /// </summary>
    public static string ResolveStoreDirectory(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var configured = configuration[StoreDirectoryConfigKey];
        string fullPath;
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!Path.IsPathFullyQualified(configured))
            {
                throw new DatabaseRecoveryStoreException(
                    "config_invalid",
                    "مسیر DatabaseRecovery:StoreDirectory باید یک مسیر کامل (Fully Qualified) باشد.");
            }

            fullPath = Path.GetFullPath(configured);
        }
        else
        {
            var localData = Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            if (string.IsNullOrWhiteSpace(localData))
            {
                localData = Path.Combine(Path.GetTempPath(), "FaranouLocal");
            }

            fullPath = Path.GetFullPath(Path.Combine(localData, "Faranou", "Vendor", "DatabaseRecovery"));
        }

        return fullPath;
    }

    public async Task SaveRuntimeConnectionAsync(
        string runtimeConnection,
        string? migrationConnection,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeConnection);

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            var existing = await ReadEnvelopeCoreAsync(cancellationToken);
            // Never carry a migration connection over to a DIFFERENT server/database.
            var keepMigration = !string.IsNullOrWhiteSpace(migrationConnection) &&
                                TargetsSameDatabase(runtimeConnection, migrationConnection)
                ? migrationConnection
                : existing?.MigrationConnection is { Length: > 0 } oldMig &&
                  TargetsSameDatabase(runtimeConnection, oldMig)
                    ? oldMig
                    : null;

            var envelope = new DatabaseRecoveryEnvelope(1, runtimeConnection, keepMigration, DateTimeOffset.UtcNow);
            await WriteEnvelopeCoreAsync(envelope, cancellationToken);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task SaveMigrationConnectionAsync(string migrationConnection, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationConnection);

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            var existing = await ReadEnvelopeCoreAsync(cancellationToken);
            var envelope = new DatabaseRecoveryEnvelope(
                1,
                existing?.RuntimeConnection,
                migrationConnection,
                DateTimeOffset.UtcNow);
            await WriteEnvelopeCoreAsync(envelope, cancellationToken);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<DatabaseRecoveryEnvelope?> LoadAsync(CancellationToken cancellationToken)
    {
        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            return await ReadEnvelopeCoreAsync(cancellationToken);
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task AppendLocalAuditAsync(LocalRecoveryAuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var directory = ResolveDirectoryChecked();

        await _ioLock.WaitAsync(cancellationToken);
        try
        {
            var line = JsonSerializer.Serialize(entry, JsonOptions) + Environment.NewLine;
            var bytes = Encoding.UTF8.GetBytes(line);
            var path = Path.Combine(directory, LocalAuditFileName);

            var streamOptions = new FileStreamOptions
            {
                Mode = FileMode.Append,
                Access = FileAccess.Write,
                Share = FileShare.Read,
                BufferSize = 4096
            };
            if (!OperatingSystem.IsWindows())
            {
                streamOptions.UnixCreateMode = OwnerReadWrite;
            }

            await using (var stream = new FileStream(path, streamOptions))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, OwnerReadWrite);
            }
        }
        catch (DatabaseRecoveryStoreException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw StoreFailure(exception, "نوشتن رکورد محلی Audit بازیابی ناموفق بود؛ دسترسی حساب اجرای برنامه به پوشهٔ بازیابی را بررسی کنید.");
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private string ResolveDirectoryChecked()
    {
        var directory = ResolveStoreDirectory(_configuration);
        foreach (var excludedRoot in new[] { _webRootPath, _contentRootPath })
        {
            if (!string.IsNullOrWhiteSpace(excludedRoot))
            {
                var fullRoot = Path.GetFullPath(excludedRoot);
                if (IsPathUnder(directory, fullRoot))
                {
                    throw new DatabaseRecoveryStoreException(
                        "config_invalid",
                        "پوشهٔ ذخیره‌سازی بازیابی باید خارج از پوشهٔ وب (wwwroot) و پوشهٔ محتوای برنامه باشد.");
                }
            }
        }

        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                directory,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        DevelopmentSigningDirectories.CreateOwnerOnly(directory);
        return directory;
    }

    private async Task<DatabaseRecoveryEnvelope?> ReadEnvelopeCoreAsync(CancellationToken cancellationToken)
    {
        string directory;
        try
        {
            directory = ResolveDirectoryChecked();
        }
        catch (DatabaseRecoveryStoreException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw StoreFailure(exception, "پوشهٔ ذخیره‌سازی بازیابی قابل آماده‌سازی یا تأیید مجوز نیست (مجوز پوشه باید فقط برای مالک فعلی باشد).");
        }

        var path = Path.Combine(directory, ProtectedFileName);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var cipherBytes = await File.ReadAllBytesAsync(path, cancellationToken);
            var plainBytes = _protector.Unprotect(cipherBytes);
            var envelope = JsonSerializer.Deserialize<DatabaseRecoveryEnvelope>(plainBytes, JsonOptions);
            if (envelope is null || envelope.Version != 1 ||
                (string.IsNullOrWhiteSpace(envelope.RuntimeConnection) && string.IsNullOrWhiteSpace(envelope.MigrationConnection)))
            {
                throw new DatabaseRecoveryStoreException("file_system_error", "محتوای پروندهٔ بازیابی معتبر نیست.");
            }

            return envelope;
        }
        catch (DatabaseRecoveryStoreException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw StoreFailure(exception, "خواندن یا رمزگشایی پروندهٔ رمزنگاری‌شدهٔ بازیابی ناموفق بود؛ ممکن است کلید Data Protection تغییر کرده باشد.");
        }
    }

    private async Task WriteEnvelopeCoreAsync(DatabaseRecoveryEnvelope envelope, CancellationToken cancellationToken)
    {
        string directory;
        try
        {
            directory = ResolveDirectoryChecked();
        }
        catch (DatabaseRecoveryStoreException)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw StoreFailure(exception, "ساخت یا تأیید پوشهٔ خصوصی بازیابی ناموفق بود؛ مجوز پوشه باید فقط برای حساب فعلی (0700 روی Unix) باشد.");
        }

        var targetPath = Path.Combine(directory, ProtectedFileName);
        byte[]? previousBytes = null;
        try
        {
            if (File.Exists(targetPath))
            {
                previousBytes = await File.ReadAllBytesAsync(targetPath, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            throw StoreFailure(exception, "خواندن نسخهٔ قبلی پروندهٔ بازیابی پیش از به‌روزرسانی ناموفق بود.");
        }

        var plainBytes = JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
        var protectedBytes = _protector.Protect(plainBytes);

        try
        {
            await WriteAtomicOwnerOnlyAsync(targetPath, directory, protectedBytes, cancellationToken);
            if (AfterWriteBeforeVerifyForTests is not null)
            {
                await AfterWriteBeforeVerifyForTests(targetPath, cancellationToken);
            }

            var readBack = await File.ReadAllBytesAsync(targetPath, cancellationToken);
            var decryptedBack = _protector.Unprotect(readBack);
            if (!CryptographicOperations.FixedTimeEquals(plainBytes, decryptedBack))
            {
                throw new InvalidOperationException("protected-store-readback-mismatch");
            }

            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Best-effort restore of the exact previous bytes (or removal if this was the first write).
            try
            {
                if (previousBytes is not null)
                {
                    await WriteAtomicOwnerOnlyAsync(targetPath, directory, previousBytes, CancellationToken.None);
                }
                else if (File.Exists(targetPath))
                {
                    File.Delete(targetPath);
                }
            }
            catch (Exception rollbackException) when (rollbackException is not OperationCanceledException)
            {
                _logger.LogError(
                    "Rollback of protected recovery store failed ({ExceptionType}); nothing was overwritten further.",
                    rollbackException.GetType().FullName);
            }

            if (exception is DatabaseRecoveryStoreException storeEx)
            {
                throw storeEx;
            }

            throw StoreFailure(exception, "نوشتن یا راستی‌آزمایی اتمیک پروندهٔ رمزنگاری‌شدهٔ بازیابی ناموفق بود؛ نسخهٔ قبلی بازیابی شد.");
        }
    }

    private static async Task WriteAtomicOwnerOnlyAsync(
        string targetPath,
        string directory,
        byte[] bytes,
        CancellationToken cancellationToken)
    {
        var tempPath = Path.Combine(directory, $".recovery-{Guid.NewGuid():N}.tmp");
        try
        {
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                Options = FileOptions.WriteThrough
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = OwnerReadWrite;
            }

            await using (var stream = new FileStream(tempPath, options))
            {
                await stream.WriteAsync(bytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(tempPath, OwnerReadWrite);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(targetPath, OwnerReadWrite);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch (Exception cleanupException) when (cleanupException is not OperationCanceledException)
            {
                NullLogger.Instance.LogWarning(
                    "Temporary file cleanup of protected recovery store skipped ({ExceptionType}).",
                    cleanupException.GetType().FullName);
            }
        }
    }

    private static DatabaseRecoveryStoreException StoreFailure(Exception exception, string messageFa)
    {
        NullLogger.Instance.LogDebug(
            "Recovery store failure of type {ExceptionType}.",
            exception.GetType().FullName);
        return new DatabaseRecoveryStoreException("file_system_error", messageFa);
    }

    internal static bool TargetsSameDatabase(string firstConnectionString, string secondConnectionString)
    {
        try
        {
            var a = new SqlConnectionStringBuilder(firstConnectionString);
            var b = new SqlConnectionStringBuilder(secondConnectionString);
            return string.Equals(NormalizeDataSource(a.DataSource), NormalizeDataSource(b.DataSource), StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(a.InitialCatalog, b.InitialCatalog, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
        {
            return false;
        }
    }

    private static string NormalizeDataSource(string dataSource)
    {
        var trimmed = dataSource.Trim().TrimEnd('\\');
        if (trimmed.EndsWith("\\.", StringComparison.Ordinal)) return trimmed;
        if (trimmed.StartsWith(".\\", StringComparison.Ordinal)) return "localhost\\" + trimmed[2..];
        if (trimmed.StartsWith("(local)", StringComparison.OrdinalIgnoreCase))
            return "localhost" + trimmed["(local)".Length..];
        return trimmed;
    }

    private static bool IsPathUnder(string candidatePath, string directoryPath)
    {
        var candidateFull = Path.GetFullPath(candidatePath);
        var rootFull = Path.GetFullPath(directoryPath);
        var rootWithSeparator = rootFull.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) +
                                Path.DirectorySeparatorChar;
        return candidateFull.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase);
    }
}
