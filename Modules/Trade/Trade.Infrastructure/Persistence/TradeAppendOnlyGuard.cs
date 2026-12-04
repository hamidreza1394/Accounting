using Microsoft.EntityFrameworkCore;

namespace Faranou.Modules.Trade.Infrastructure.Persistence;

/// <summary>
/// Fail-closed guard for the append-only Trade tables: if a save marks a row of an append-only
/// entity as modified or deleted, the save is refused before it reaches the database. The stores
/// expose no update or delete path for these tables; the guard protects the invariant against
/// future code that would silently touch them through the shared <see cref="TradeDbContext" />.
/// </summary>
internal static class TradeAppendOnlyGuard
{
    public static void EnsureInsertOnly<TEntity>(TradeDbContext database, string tableName)
        where TEntity : class
    {
        var violating = database.ChangeTracker.Entries<TEntity>()
            .Where(entry => entry.State is EntityState.Modified or EntityState.Deleted)
            .ToList();
        if (violating.Count > 0)
        {
            throw new InvalidOperationException(
                $"Trade {tableName} rows are append-only; {violating.Count} row(s) were marked as modified or deleted.");
        }
    }
}
