using System.Data;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;

namespace Faranou.Vendor.Host.Schema;

/// <summary>
/// What the SQL Server itself says about the database a connection is attached to. Two connection strings
/// that look different (alias, IP vs. name, another login) can reach the same database, and two that look
/// identical can reach different ones through a proxy, so text equality of connection strings proves nothing:
/// only the identity reported by the server on the opened connection is compared.
/// </summary>
/// <param name="ServerName"><c>SERVERPROPERTY('ServerName')</c>: the real server (and instance) name.</param>
/// <param name="DatabaseName"><c>DB_NAME()</c>: the database the session is currently in.</param>
/// <param name="BrokerGuid">
/// <c>sys.databases.service_broker_guid</c>: a per-database identifier generated at creation. It tells apart
/// two databases that merely share a name on different servers behind one alias.
/// </param>
public sealed record VendorDatabaseIdentity(string ServerName, string DatabaseName, string BrokerGuid)
{
    /// <summary>All three parts must be present; a partially readable identity proves nothing.</summary>
    public bool IsProven =>
        !string.IsNullOrWhiteSpace(ServerName) &&
        !string.IsNullOrWhiteSpace(DatabaseName) &&
        !string.IsNullOrWhiteSpace(BrokerGuid);
}

/// <summary>
/// The exact database a migration run would change, held open on one connection so that the identity check, the
/// state check and the DDL all happen on the same session (no window in which the target could differ from what
/// was checked). Disposing it closes the connection.
/// </summary>
public interface IVendorMigrationTarget : IAsyncDisposable
{
    /// <summary>Identity reported by the server for this connection; <c>null</c> when it cannot be proven.</summary>
    Task<VendorDatabaseIdentity?> ReadIdentityAsync(CancellationToken cancellationToken);

    /// <summary>Migration history and risk classification read on this very connection.</summary>
    Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken);

    /// <summary>DDL. Never cancelled once started so a schema is not left half applied.</summary>
    Task MigrateAsync();
}

/// <summary>EF Core implementation of <see cref="IVendorMigrationTarget"/> over one opened <see cref="DbContext"/>.</summary>
public sealed class EfVendorMigrationTarget(DbContext db, bool ownsContext) : IVendorMigrationTarget
{
    // A constant statement with no caller input. sys.databases lists the database the caller is in for every
    // login that can connect to it; if a login cannot read it the identity stays unproven and nothing is applied.
    // ثابت کامپایلی بدون هیچ ورودی؛ در یک literal واحد تا الگوی «الحاق رشته در SQL» رخ ندهد.
    private const string IdentitySql = """
        SELECT CONVERT(nvarchar(256), SERVERPROPERTY('ServerName')), DB_NAME(), CONVERT(nvarchar(36), (SELECT service_broker_guid FROM sys.databases WHERE database_id = DB_ID()))
        """;

    public static async Task<EfVendorMigrationTarget> OpenAsync(DbContext db, bool ownsContext, CancellationToken cancellationToken)
    {
        var target = new EfVendorMigrationTarget(db, ownsContext);
        try
        {
            await db.Database.OpenConnectionAsync(cancellationToken);
            return target;
        }
        catch
        {
            await target.DisposeAsync();
            throw;
        }
    }

    public Task<VendorDatabaseIdentity?> ReadIdentityAsync(CancellationToken cancellationToken) =>
        ReadIdentityAsync(db, cancellationToken);

    public Task<VendorSchemaStatus> ReadStatusAsync(CancellationToken cancellationToken) =>
        VendorMigrationInspector.ReadStatusAsync(db, cancellationToken);

    public Task MigrateAsync() => db.Database.MigrateAsync(CancellationToken.None);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await db.Database.CloseConnectionAsync();
        }
        finally
        {
            if (ownsContext)
            {
                await db.DisposeAsync();
            }
        }
    }

    /// <summary>Reads the identity on an already opened connection; any failure leaves it unproven.</summary>
    public static async Task<VendorDatabaseIdentity?> ReadIdentityAsync(DbContext db, CancellationToken cancellationToken)
    {
        try
        {
            var connection = db.Database.GetDbConnection();
            var openedHere = connection.State != ConnectionState.Open;
            if (openedHere)
            {
                await db.Database.OpenConnectionAsync(cancellationToken);
            }

            try
            {
                await using var command = connection.CreateCommand();
                command.CommandText = IdentitySql;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken))
                {
                    return null;
                }

                var identity = new VendorDatabaseIdentity(
                    reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                    reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2));
                return identity.IsProven ? identity : null;
            }
            finally
            {
                if (openedHere)
                {
                    await db.Database.CloseConnectionAsync();
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }
}

/// <summary>Reads the migration state of one <see cref="DbContext"/> and classifies the pending migrations.</summary>
public static class VendorMigrationInspector
{
    public static async Task<VendorSchemaStatus> ReadStatusAsync(DbContext db, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var known = db.Database.GetMigrations().ToArray();
        var applied = (await db.Database.GetAppliedMigrationsAsync(cancellationToken)).ToArray();
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToArray();
        var reviewRequired = pending.Length == 0 ? [] : FindReviewRequired(db, pending);
        return VendorSchemaEvaluator.Evaluate(known, applied, pending, reviewRequired);
    }

    /// <summary>
    /// Pending migrations that must never be applied by the application (automatically or from the panel):
    /// anything that can delete or rewrite existing data, any raw SQL (its effect cannot be inspected here) and
    /// any migration whose operations cannot be loaded. A DBA reviews and applies those manually.
    /// </summary>
    public static IReadOnlyList<string> FindReviewRequired(DbContext db, IEnumerable<string> pendingMigrationIds)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(pendingMigrationIds);

        var assembly = db.GetService<IMigrationsAssembly>();
        var provider = db.Database.ProviderName ?? string.Empty;
        var flagged = new List<string>();
        foreach (var id in pendingMigrationIds)
        {
            if (!assembly.Migrations.TryGetValue(id, out var typeInfo) || IsRisky(assembly, typeInfo, provider))
            {
                flagged.Add(id);
            }
        }

        return flagged;
    }

    private static bool IsRisky(IMigrationsAssembly assembly, TypeInfo typeInfo, string provider)
    {
        try
        {
            return assembly.CreateMigration(typeInfo, provider).UpOperations.Any(IsRisky);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return true;
        }
    }

    /// <summary>
    /// Allow-list: only operations that add structure or touch no existing data are applied by the application.
    /// Everything else (drops, alters, renames, sequence changes, raw SQL, data updates/deletes, and any operation
    /// type this list does not know, including custom ones) needs manual review. A new, unlisted EF operation type
    /// therefore fails closed instead of being applied unseen.
    /// </summary>
    public static bool IsRisky(MigrationOperation operation) => !IsKnownSafe(operation);

    private static bool IsKnownSafe(MigrationOperation operation) => operation switch
    {
        CreateTableOperation or CreateIndexOperation or DropIndexOperation or RenameIndexOperation => true,
        AddForeignKeyOperation or DropForeignKeyOperation => true,
        AddPrimaryKeyOperation or DropPrimaryKeyOperation => true,
        AddUniqueConstraintOperation or DropUniqueConstraintOperation => true,
        AddCheckConstraintOperation or DropCheckConstraintOperation => true,
        EnsureSchemaOperation or CreateSequenceOperation or InsertDataOperation => true,
        // A computed column's SQL text is opaque; a plain (nullable or defaulted) column is additive.
        AddColumnOperation add => string.IsNullOrWhiteSpace(add.ComputedColumnSql),
        _ => false,
    };
}
