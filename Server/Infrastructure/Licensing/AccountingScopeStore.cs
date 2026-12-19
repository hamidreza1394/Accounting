using Domain;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Licensing;

/// <summary>
/// SQL Server persistence of accounting scopes (D-141 A2): implements the <see cref="IAccountingScopeStore"/>
/// port over the <c>AccountingScopes</c> table. Idempotency follows the port contract exactly: the unique index
/// on ScopeReference makes two concurrent binds resolve to one row, and the loser of that race observes
/// AlreadyBound or Conflict — never an exception. Nothing here decides license truth: the caller feeds a
/// <see cref="ValidatedScopeLicense"/> through the provisioner, whose inputs only ever come from the runtime
/// evaluator (lesson #929).
/// </summary>
public sealed class AccountingScopeStore(Data.DatabaseContext database) : IAccountingScopeStore
{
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
                // existing row answers AlreadyBound or Conflict without a write. The unique index on
                // ScopeReference remains the race backstop for two concurrent binds (see below).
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
}
