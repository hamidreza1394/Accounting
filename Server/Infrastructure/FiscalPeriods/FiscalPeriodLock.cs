using Domain;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.FiscalPeriods;

/// <summary>The period being written to is not open. Nothing was written.</summary>
public sealed class FiscalPeriodNotOpenException() : Exception("The fiscal period is not open.");

/// <summary>
/// The transaction locks that order writes of period data against creating and closing fiscal periods.
/// </summary>
/// <remarks>
/// <para>
/// One order everywhere, taken at the start of a transaction and before any row is read or written:
/// the company lock, then the period lock(s) by ascending start date. A writer takes both shared; creating
/// or closing a period takes the company lock exclusively, so no writer of the company is inside a
/// transaction while it works, and then the affected periods exclusively.
/// </para>
/// <para>
/// These are the only places that wait. The database triggers never wait: the trigger of a period table asks
/// for the shared period lock with a zero timeout, and the trigger of <c>FiscalPeriods</c> only checks that the
/// exclusive lock is already held. So a row lock is never held while waiting for one of these locks, and the
/// two kinds of lock cannot form a cycle.
/// </para>
/// <para>Without SQL Server (the in-memory test provider) there are no locks; the status check still runs.</para>
/// </remarks>
public static class FiscalPeriodLock
{
	public const int TimeoutMilliseconds = 15000;

	/// <summary>SQL error numbers raised here and by the triggers of the migration.</summary>
	public const int BusyError = 51411;
	public const int LostError = 51412;
	public const int NotOpenError = 51410;
	public const int StatusWithoutLockError = 51413;
	public const int MovedPeriodError = 51414;

	public static string PeriodResource(Guid periodId) => $"faranou:fiscal-period:{periodId:D}".ToLowerInvariant();

	public static string CompanyResource(Guid companyId) => $"faranou:fiscal-company:{companyId:D}".ToLowerInvariant();

	/// <summary>
	/// Called by every transaction that writes data of a period, as its first statement. Holds both locks until
	/// the transaction ends and throws when the period is no longer open.
	/// </summary>
	public static async Task EnterWriteAsync(
		Data.DatabaseContext database, Guid companyId, Guid periodId, CancellationToken cancellationToken)
	{
		await AcquireAsync(database, CompanyResource(companyId), exclusive: false, cancellationToken);
		await AcquireAsync(database, PeriodResource(periodId), exclusive: false, cancellationToken);

		// Read after the locks: whoever closed the period has committed, and nobody can close it until we end.
		var open = await database.FiscalPeriods.AsNoTracking().AnyAsync(
			x => x.Id == periodId && x.CompanyId == companyId && x.Status == FiscalPeriodStatus.Open, cancellationToken);
		if (!open)
		{
			throw new FiscalPeriodNotOpenException();
		}
	}

	public static Task LockCompanyAsync(Data.DatabaseContext database, Guid companyId, CancellationToken cancellationToken) =>
		AcquireAsync(database, CompanyResource(companyId), exclusive: true, cancellationToken);

	/// <summary>The caller holds <see cref="LockCompanyAsync" /> and passes periods by ascending start date.</summary>
	public static async Task LockPeriodsAsync(
		Data.DatabaseContext database, IEnumerable<Guid> periodIds, CancellationToken cancellationToken)
	{
		foreach (var periodId in periodIds)
		{
			await AcquireAsync(database, PeriodResource(periodId), exclusive: true, cancellationToken);
		}
	}

	private static async Task AcquireAsync(
		Data.DatabaseContext database, string resource, bool exclusive, CancellationToken cancellationToken)
	{
		if (!database.Database.IsSqlServer())
		{
			return;
		}

		if (database.Database.CurrentTransaction is null)
		{
			throw new InvalidOperationException("A fiscal period lock needs an open transaction.");
		}

		var mode = exclusive ? "Exclusive" : "Shared";
		await database.Database.ExecuteSqlAsync(
			$"DECLARE @r int; EXEC @r = sp_getapplock @Resource = {resource}, @LockMode = {mode}, @LockOwner = 'Transaction', @LockTimeout = {TimeoutMilliseconds}; IF @r = -1 THROW 51411, 'The fiscal period is busy.', 1; IF @r < -1 THROW 51412, 'The fiscal period lock was lost to a deadlock.', 1;",
			cancellationToken);
	}
}
