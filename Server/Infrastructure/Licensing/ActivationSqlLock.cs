using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Infrastructure.Licensing;

/// <summary>
/// The session-owned SQL application lock that serializes first activation and identity recovery across processes,
/// and holds them apart from the user-creating paths.
/// The caller keeps the connection open for as long as it holds the lock.
/// </summary>
public static class ActivationSqlLock
{
    private const string Resource = "faranou:licensing:first-activation";
    public const string BusyMessage = "فعال‌سازی سامانه در حال انجام است؛ چند لحظه بعد دوباره تلاش کنید.";
    private const int TimeoutMilliseconds = 5_000;

    /// <summary>
    /// Taken by every path that can claim a user name or e-mail outside activation: shared among themselves, excluded
    /// while an activation or recovery runs, so its administrator check stays true until its last write. Returns null
    /// when an activation is running; a no-op without SQL Server.
    /// </summary>
    public static async Task<IAsyncDisposable?> TryHoldOffActivationAsync(
        Data.DatabaseContext database, ILogger logger, CancellationToken cancellationToken)
    {
        var hold = new Hold(database, logger);
        if (!database.Database.IsSqlServer())
            return hold;

        await database.Database.OpenConnectionAsync(cancellationToken);
        hold.ConnectionOpened = true;
        hold.Locked = await TryAcquireAsync(database, cancellationToken, "Shared");
        if (hold.Locked)
            return hold;

        await hold.DisposeAsync();
        return null;
    }

    private sealed class Hold(Data.DatabaseContext database, ILogger logger) : IAsyncDisposable
    {
        public bool ConnectionOpened { get; set; }
        public bool Locked { get; set; }

        public async ValueTask DisposeAsync()
        {
            if (Locked)
                await ReleaseQuietlyAsync(database, logger);
            if (ConnectionOpened)
                await database.Database.CloseConnectionAsync();
        }
    }

    public static async Task<bool> TryAcquireAsync(
        Data.DatabaseContext database, CancellationToken cancellationToken, string mode = "Exclusive")
    {
        var result = new SqlParameter("@result", SqlDbType.Int) { Direction = ParameterDirection.Output };
        await database.Database.ExecuteSqlRawAsync(
            "EXEC @result = sp_getapplock @Resource = @resource, @LockMode = @mode, " +
            "@LockOwner = 'Session', @LockTimeout = @timeout;",
            new object[]
            {
                result,
                new SqlParameter("@resource", Resource),
                new SqlParameter("@mode", mode),
                new SqlParameter("@timeout", TimeoutMilliseconds)
            },
            cancellationToken);
        return result.Value is int code && code >= 0;
    }

    public static async Task ReleaseQuietlyAsync(Data.DatabaseContext database, ILogger logger)
    {
        try
        {
            await database.Database.ExecuteSqlRawAsync(
                "EXEC sp_releaseapplock @Resource = @resource, @LockOwner = 'Session';",
                new SqlParameter("@resource", Resource));
        }
        catch (Exception exception) when (exception is DbUpdateException or InvalidOperationException or SqlException)
        {
            // The lock dies with the connection when it is closed right after; never mask the result.
            logger.LogWarning("Could not release the activation lock explicitly. ExceptionType={ExceptionType}.",
                exception.GetType().FullName);
        }
    }
}
