using System.Data;
using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Infrastructure.Licensing;

/// <summary>
/// SQL Server persistence of accounting scopes (D-141 A2): implements the <see cref="IAccountingScopeStore"/>
/// port over the <c>AccountingScopes</c> table. Idempotency follows the port contract exactly: the unique index
/// on ScopeReference makes two concurrent binds resolve to one row, and the loser of that race observes
/// AlreadyBound or Conflict — never an exception. Nothing here decides license truth: the caller feeds a
/// <see cref="ValidatedScopeLicense"/> through the provisioner, whose inputs only ever come from the runtime
/// evaluator (lesson #929).
/// <para>
/// Durable binds additionally depend on the CURRENT state of the named <c>InstallationIdentity</c> (open PR #1015
/// review finding): the identity state is re-read at the write boundary inside the same transaction that inserts
/// the scope row, with UPDLOCK/HOLDLOCK row locks so a concurrent retirement or reactivation-required transition
/// serializes with the bind. No gap remains between the identity check and the stored binding.
/// </para>
/// </summary>
public sealed class AccountingScopeStore(Data.DatabaseContext database) : IAccountingScopeStore
{
        // A deadlock victim (SQL error 1205) is transient: the guarded bind is retried a bounded number of times
        // before the failure is left to the caller's existing recovery path (post-commit provisioning is retried
        // by the next import/amendment, and every attempt re-reads the CURRENT identity state). Bounded, immediate
        // and deterministic — no random backoff, no unbounded loop.
        private const int MaximumBindAttempts = 3;

        public async Task<StoredAccountingScope?> FindByReferenceAsync(
                string scopeReference, CancellationToken cancellationToken = default)
        {
                if (string.IsNullOrWhiteSpace(scopeReference))
                        return null;

                var row = await database.AccountingScopes.AsNoTracking()
                        .SingleOrDefaultAsync(item => item.ScopeReference == scopeReference, cancellationToken)
                        .ConfigureAwait(false);

                return row is null
                        ? null
                        : new StoredAccountingScope(
                                new AccountingScopeBinding(row.ScopeReference, row.SubjectReference, row.Kind),
                                row.InstallationId,
                                row.TenantId);
        }

        public async Task<ScopeBindResult> TryBindAsync(
                StoredAccountingScope scope, CancellationToken cancellationToken = default)
        {
                ArgumentNullException.ThrowIfNull(scope);

                // Idempotent pre-check (the provisioner holds no lock between its read and this call): an
                // existing row answers AlreadyBound or Conflict without a write — creating nothing cannot
                // violate the current-identity invariant below, so this fast path intentionally does not
                // re-check the identity. The unique index on ScopeReference remains the race backstop for
                // two concurrent binds that both observe an empty keyspace here (see below).
                var existing = await FindByReferenceAsync(scope.Binding.ScopeReference, cancellationToken)
                        .ConfigureAwait(false);
                if (existing is not null)
                {
                        if (!string.Equals(existing.InstallationId, scope.InstallationId, StringComparison.Ordinal))
                                return ScopeBindResult.Conflict();

                        var decision = ScopeBindingGuard.EvaluateBinding(
                                existing.Binding, scope.Binding, existing.TenantId, scope.TenantId);
                        return decision.Allowed && decision.AlreadyBound
                                ? ScopeBindResult.AlreadyBound()
                                : ScopeBindResult.Conflict();
                }

                if (!database.Database.IsRelational())
                {
                        // Non-relational stores (the InMemory provider of the tests) have no concurrent writers
                        // to lock against: the same refusal decision runs, just without SQL locking. The
                        // durability of the atomicity guarantee is exercised on real SQL Server (see the
                        // SqlServer_ regression tests).
                        if (!await IsIdentityCurrentAsync(scope.InstallationId, cancellationToken).ConfigureAwait(false))
                                return ScopeBindResult.IdentityNotCurrent();

                        return await InsertWithReconciliationAsync(scope, cancellationToken).ConfigureAwait(false);
                }

                for (var attempt = 1; ; attempt++)
                {
                        await using var transaction = await database.Database
                                .BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken)
                                .ConfigureAwait(false);
                        try
                        {
                                // The identity verdict and the scope insert commit as ONE atomic step: the
                                // guarded identity read (UPDLOCK + HOLDLOCK) locks the identity row until this
                                // transaction ends, so a concurrent retirement either committed before this
                                // read (refusal) or cannot commit before the binding is durable.
                                if (!await IsIdentityCurrentAsync(scope.InstallationId, cancellationToken)
                                        .ConfigureAwait(false))
                                {
                                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                                        return ScopeBindResult.IdentityNotCurrent();
                                }

                                var result = await InsertWithReconciliationAsync(scope, cancellationToken)
                                        .ConfigureAwait(false);
                                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                                return result;
                        }
                        catch (DbUpdateException exception) when (
                                IsDeadlock(exception) && attempt < MaximumBindAttempts)
                        {
                                // SQL Server already rolled the victim transaction back and released its locks;
                                // release the EF transaction object quietly and retry with a fresh read.
                                await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                        }
                        catch
                        {
                                // Any other failure (or the last-attempt deadlock) propagates to the caller:
                                // provisioning is best-effort by contract and is retried by the next import.
                                await RollbackQuietlyAsync(transaction).ConfigureAwait(false);
                                throw;
                        }
                }
        }

        /// <summary>
        /// Reads the InstallationIdentity rows of the binding's installation and answers whether one of them is
        /// currently <see cref="Domain.InstallationIdentity.StateCurrent"/>. On SQL Server the read takes
        /// UPDLOCK + HOLDLOCK row locks inside the caller's transaction, so the verdict stays true until the
        /// transaction ends: a concurrent retirement (an UPDATE of the same row) blocks on the U lock, and
        /// HOLDLOCK keeps re-enrollment from inserting a fresh current identity for the same InstallationId
        /// before the commit. Retirement and enrollment coordinate through exactly these row locks.
        /// </summary>
        private async Task<bool> IsIdentityCurrentAsync(
                string installationId, CancellationToken cancellationToken)
        {
                List<Domain.InstallationIdentity> identities;
                if (database.Database.IsSqlServer())
                {
                        identities = await database.InstallationIdentities
                                .FromSqlRaw(
                                        "SELECT * FROM [InstallationIdentities] WITH (UPDLOCK, HOLDLOCK, ROWLOCK) WHERE [InstallationId] = {0}",
                                        installationId)
                                .AsNoTracking()
                                .ToListAsync(cancellationToken)
                                .ConfigureAwait(false);
                }
                else
                {
                        identities = await database.InstallationIdentities
                                .AsNoTracking()
                                .Where(item => item.InstallationId == installationId)
                                .ToListAsync(cancellationToken)
                                .ConfigureAwait(false);
                }

                return identities.Any(item =>
                        string.Equals(item.State, Domain.InstallationIdentity.StateCurrent, StringComparison.Ordinal));
        }

        private async Task<ScopeBindResult> InsertWithReconciliationAsync(
                StoredAccountingScope scope, CancellationToken cancellationToken)
        {
                var row = new Domain.AccountingScope
                {
                        ScopeReference = scope.Binding.ScopeReference,
                        SubjectReference = scope.Binding.SubjectReference,
                        Kind = scope.Binding.Kind,
                        InstallationId = scope.InstallationId,
                        TenantId = scope.TenantId,
                        CreatedAtUtc = DateTime.UtcNow,
                };
                database.AccountingScopes.Add(row);
                try
                {
                        await database.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                        return ScopeBindResult.Created();
                }
                catch (DbUpdateException exception) when (IsUniqueScopeReferenceViolation(exception))
                {
                        // Another install/bind won the race for this reference. Re-read the winner and answer with the
                        // same verdicts a serialized caller would have seen: identical binding (and installation) is
                        // AlreadyBound, everything else is a conflict. No exception escapes to the caller.
                        database.Entry(row).State = EntityState.Detached;
                        var winner = await FindByReferenceAsync(scope.Binding.ScopeReference, cancellationToken)
                                .ConfigureAwait(false);
                        if (winner is null ||
                                !string.Equals(winner.InstallationId, scope.InstallationId, StringComparison.Ordinal))
                        {
                                return ScopeBindResult.Conflict();
                        }

                        var decision = ScopeBindingGuard.EvaluateBinding(
                                winner.Binding, scope.Binding, winner.TenantId, scope.TenantId);
                        return decision.Allowed && decision.AlreadyBound
                                ? ScopeBindResult.AlreadyBound()
                                : ScopeBindResult.Conflict();
                }
        }

        private static bool IsUniqueScopeReferenceViolation(DbUpdateException exception) =>
                exception.InnerException is SqlException sql && sql.Number is 2601 or 2627;

        private static bool IsDeadlock(DbUpdateException exception) =>
                exception.InnerException is SqlException sql && sql.Number is 1205;

        private static async Task RollbackQuietlyAsync(IDbContextTransaction transaction)
        {
                try
                {
                        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                        // Preserve the original persistence error; the transaction object is disposed by the caller.
                }
        }
}
