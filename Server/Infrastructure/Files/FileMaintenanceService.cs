using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Files;

/// <summary>
/// Once a day: starts the 30-day retention of files nothing points at (for example after a record and its
/// attachments were removed together), deletes files whose retention ended and are still unreferenced, and removes
/// old files that have no row.
/// </summary>
public sealed class FileMaintenanceService(
	IServiceScopeFactory scopes, IFileStore store, TimeProvider timeProvider, ILogger<FileMaintenanceService> logger)
	: BackgroundService
{
	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		var delay = TimeSpan.FromMinutes(10);
		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				await Task.Delay(delay, timeProvider, stoppingToken);
				delay = TimeSpan.FromHours(24);
				await using var scope = scopes.CreateAsyncScope();
				await RunAsync(scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>(), stoppingToken);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
			{
				return;
			}
			catch (Exception exception)
			{
				// A database that is not upgraded yet or a locked folder must not stop the host; tomorrow retries.
				logger.LogError(exception, "File maintenance failed.");
			}
		}
	}

	public async Task<int> RunAsync(Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		var now = timeProvider.GetUtcNow().UtcDateTime;
		var files = await database.StoredFiles.ToListAsync(cancellationToken);
		var referenced = await ReferencedAsync(database, cancellationToken);
		var expired = new List<Domain.StoredFile>();
		foreach (var file in files)
		{
			if (referenced.Contains(file.Id))
			{
				file.DeletedAtUtc = null;
				file.PurgeAfterUtc = null;
			}
			else if (file.PurgeAfterUtc is null)
			{
				file.DeletedAtUtc = now;
				file.PurgeAfterUtc = now + FileService.Retention;
			}
			else if (file.PurgeAfterUtc <= now)
			{
				expired.Add(file);
			}
		}

		// The rows go first: should a file then stay behind, it has no row and the sweep below removes it.
		database.StoredFiles.RemoveRange(expired);
		await database.SaveChangesAsync(cancellationToken);
		foreach (var file in expired)
		{
			store.Delete(file.RelativePath);
		}

		var known = (await database.StoredFiles.Select(x => x.RelativePath).ToListAsync(cancellationToken)).ToHashSet(StringComparer.Ordinal);
		// Same retention as a deleted file: a database restored from an older backup must not cost newer files at once.
		foreach (var (path, written) in store.Enumerate().ToList())
		{
			if (!known.Contains(path) && written <= now - FileService.Retention)
			{
				store.Delete(path);
			}
		}

		return expired.Count;
	}

	private static async Task<HashSet<Guid>> ReferencedAsync(Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		var ids = await database.StorageCenterAttachments.Where(x => x.StoredFileId != null).Select(x => x.StoredFileId!.Value)
			.Concat(database.WarehouseAttachments.Where(x => x.StoredFileId != null).Select(x => x.StoredFileId!.Value))
			.Concat(database.UnitOfMeasureAttachments.Where(x => x.StoredFileId != null).Select(x => x.StoredFileId!.Value))
			.Concat(database.CompanyEmployeePhotos.Where(x => x.StoredFileId != null).Select(x => x.StoredFileId!.Value))
			.Concat(database.InventoryGoodsFiles.Where(x => x.StoredFileId != null).Select(x => x.StoredFileId!.Value))
			.ToListAsync(cancellationToken);
		return [.. ids];
	}
}
