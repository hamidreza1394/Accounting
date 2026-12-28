using System.Text;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Files;

public enum TransferStatus
{
	Moved,
	Skipped,
	Failed,
}

public sealed record TransferItem(string Kind, Guid AttachmentId, Guid CompanyId, string Name, TransferStatus Status, string Reason);

/// <summary>
/// Copies the files that are still inside the database to the file store, one at a time and repeatably. The
/// database column is never cleared. <see cref="RestoreAsync"/> is the way back before returning to an older build.
/// </summary>
public sealed class FileTransferService(FileService files, IFileStore store, TimeProvider timeProvider, ILogger<FileTransferService> logger)
{
	public const string CenterKind = "پیوست مرکز نگهداری";
	public const string WarehouseKind = "پیوست انبار";
	public const string UnitKind = "پیوست واحد سنجش";
	public const string PhotoKind = "عکس کارکنان";

	private sealed record Pending(string Kind, Guid Id, Guid CompanyId, Guid? TenantId, string Name);

	public async Task<int> CountPendingAsync(Data.DatabaseContext database, CancellationToken cancellationToken) =>
		await database.StorageCenterAttachments.CountAsync(x => x.StoredFileId == null, cancellationToken)
		+ await database.WarehouseAttachments.CountAsync(x => x.StoredFileId == null, cancellationToken)
		+ await database.UnitOfMeasureAttachments.CountAsync(x => x.StoredFileId == null, cancellationToken)
		+ await database.CompanyEmployeePhotos.CountAsync(x => x.StoredFileId == null, cancellationToken);

	public async Task<IReadOnlyList<TransferItem>> MigrateAsync(Data.DatabaseContext database, Action<TransferItem, int> report,
		CancellationToken cancellationToken)
	{
		var pending = await PendingAsync(database, cancellationToken);
		var closed = await database.UnitOfMeasureAttachments.Where(x => x.StoredFileId == null)
			.Join(database.UnitOfMeasureVersions, a => a.UnitOfMeasureVersionId, v => v.Id, (a, v) => new { a.Id, v.FiscalPeriodId })
			.Join(database.FiscalPeriods.Where(p => p.Status != Domain.FiscalPeriodStatus.Open), a => a.FiscalPeriodId, p => p.Id, (a, p) => a.Id)
			.ToListAsync(cancellationToken);
		var closedIds = closed.ToHashSet();
		var results = new List<TransferItem>(pending.Count);
		foreach (var row in pending)
		{
			if (cancellationToken.IsCancellationRequested)
			{
				break;
			}

			var (status, reason) = row.Kind == UnitKind && closedIds.Contains(row.Id)
				? (TransferStatus.Skipped, "دورهٔ مالی بسته است؛ فایل در دیتابیس می‌ماند و از همان‌جا خوانده می‌شود.")
				: await MoveAsync(database, row, cancellationToken);
			database.ChangeTracker.Clear();
			var item = new TransferItem(row.Kind, row.Id, row.CompanyId, row.Name, status, reason);
			results.Add(item);
			report(item, pending.Count);
		}

		return results;
	}

	public async Task<string> WriteReportAsync(string operation, IEnumerable<TransferItem> items, CancellationToken cancellationToken)
	{
		var text = new StringBuilder("kind,attachmentId,companyId,name,status,reason\r\n");
		foreach (var item in items)
		{
			text.AppendJoin(',', Cell(item.Kind), item.AttachmentId, item.CompanyId, Cell(item.Name), item.Status, Cell(item.Reason))
				.Append("\r\n");
		}

		var stamp = timeProvider.GetUtcNow().UtcDateTime.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
		return await store.WriteReportAsync($"{operation}-{stamp}-{Guid.NewGuid().ToString("N")[..8]}.csv", text.ToString(), cancellationToken);
	}

	/// <summary>Writes the bytes of files that only exist in the store back into the database column.</summary>
	public async Task<IReadOnlyList<TransferItem>> RestoreAsync(Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		var rows = new List<(string Kind, Guid Id, Guid CompanyId, Guid TenantId, Guid FileId, string Name)>();
		rows.AddRange((await database.StorageCenterAttachments.AsNoTracking().Where(x => x.StoredFileId != null && x.Content.Length == 0)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId, x.StoredFileId, x.FileName }).ToListAsync(cancellationToken))
			.Select(x => (CenterKind, x.Id, x.CompanyId, x.TenantId, x.StoredFileId!.Value, x.FileName)));
		rows.AddRange((await database.WarehouseAttachments.AsNoTracking().Where(x => x.StoredFileId != null && x.Content.Length == 0)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId, x.StoredFileId, x.FileName }).ToListAsync(cancellationToken))
			.Select(x => (WarehouseKind, x.Id, x.CompanyId, x.TenantId, x.StoredFileId!.Value, x.FileName)));
		rows.AddRange((await database.UnitOfMeasureAttachments.AsNoTracking().Where(x => x.StoredFileId != null && x.Content.Length == 0)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId, x.StoredFileId, x.FileName }).ToListAsync(cancellationToken))
			.Select(x => (UnitKind, x.Id, x.CompanyId, x.TenantId, x.StoredFileId!.Value, x.FileName)));
		rows.AddRange((await database.CompanyEmployeePhotos.AsNoTracking().Where(x => x.StoredFileId != null)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId, x.StoredFileId }).ToListAsync(cancellationToken))
			.Select(x => (PhotoKind, x.Id, x.CompanyId, x.TenantId ?? Guid.Empty, x.StoredFileId!.Value, "photo")));

		var results = new List<TransferItem>(rows.Count);
		foreach (var row in rows)
		{
			var (status, reason) = (TransferStatus.Failed, "فایل روی هارد پیدا نشد یا تغییر کرده است.");
			if (await files.ReadAsync(database, row.TenantId, row.CompanyId, row.FileId, cancellationToken) is { } content)
			{
				try
				{
					var changed = row.Kind switch
					{
						CenterKind => await database.StorageCenterAttachments.Where(x => x.Id == row.Id)
							.ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, content), cancellationToken),
						WarehouseKind => await database.WarehouseAttachments.Where(x => x.Id == row.Id)
							.ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, content), cancellationToken),
						UnitKind => await database.UnitOfMeasureAttachments.Where(x => x.Id == row.Id)
							.ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, content), cancellationToken),
						// The older build replaces a photo by writing Content only, so the pointer to the disk copy
						// must go with it; otherwise a later upgrade would serve the old picture again.
						_ => await database.CompanyEmployeePhotos.Where(x => x.Id == row.Id)
							.ExecuteUpdateAsync(s => s.SetProperty(x => x.Content, content).SetProperty(x => x.StoredFileId, (Guid?)null), cancellationToken),
					};
					(status, reason) = changed == 1 ? (TransferStatus.Moved, "") : (TransferStatus.Skipped, "رکورد دیگر وجود ندارد.");
				}
				catch (Exception exception) when (exception is Microsoft.Data.SqlClient.SqlException or DbUpdateException)
				{
					logger.LogError(exception, "Restoring attachment {AttachmentId} failed.", row.Id);
					reason = "دیتابیس تغییر را نپذیرفت (برای نمونه دورهٔ مالی بسته است).";
				}
			}

			results.Add(new TransferItem(row.Kind, row.Id, row.CompanyId, row.Name, status, reason));
		}

		return results;
	}

	/// <summary>Reads every stored file and compares it with its recorded hash. Changes nothing.</summary>
	public async Task<IReadOnlyList<(Guid FileId, Guid CompanyId, string Name, string Problem)>> CheckAsync(
		Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		var problems = new List<(Guid, Guid, string, string)>();
		foreach (var file in await database.StoredFiles.AsNoTracking().ToListAsync(cancellationToken))
		{
			var content = await store.ReadAsync(file.RelativePath, cancellationToken);
			if (content is null || FileService.Hash(content) != file.Sha256)
			{
				problems.Add((file.Id, file.CompanyId, file.OriginalName, content is null ? "گمشده" : "تغییرکرده"));
			}
		}

		return problems;
	}

	private async Task<List<Pending>> PendingAsync(Data.DatabaseContext database, CancellationToken cancellationToken)
	{
		var rows = new List<Pending>();
		rows.AddRange((await database.StorageCenterAttachments.AsNoTracking().Where(x => x.StoredFileId == null)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId, x.FileName }).ToListAsync(cancellationToken))
			.Select(x => new Pending(CenterKind, x.Id, x.CompanyId, x.TenantId, x.FileName)));
		rows.AddRange((await database.WarehouseAttachments.AsNoTracking().Where(x => x.StoredFileId == null)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId, x.FileName }).ToListAsync(cancellationToken))
			.Select(x => new Pending(WarehouseKind, x.Id, x.CompanyId, x.TenantId, x.FileName)));
		rows.AddRange((await database.UnitOfMeasureAttachments.AsNoTracking().Where(x => x.StoredFileId == null)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId, x.FileName }).ToListAsync(cancellationToken))
			.Select(x => new Pending(UnitKind, x.Id, x.CompanyId, x.TenantId, x.FileName)));
		rows.AddRange((await database.CompanyEmployeePhotos.AsNoTracking().Where(x => x.StoredFileId == null)
			.Select(x => new { x.Id, x.CompanyId, x.TenantId }).ToListAsync(cancellationToken))
			.Select(x => new Pending(PhotoKind, x.Id, x.CompanyId, x.TenantId, "photo")));
		return rows;
	}

	private async Task<(TransferStatus, string)> MoveAsync(Data.DatabaseContext database, Pending row, CancellationToken cancellationToken)
	{
		if (row.TenantId is not { } tenantId || tenantId == Guid.Empty)
		{
			return (TransferStatus.Skipped, "مالکیت (Tenant) رکورد هنوز تعیین نشده است.");
		}

		try
		{
			var content = row.Kind switch
			{
				CenterKind => await database.StorageCenterAttachments.Where(x => x.Id == row.Id).Select(x => x.Content).SingleOrDefaultAsync(cancellationToken),
				WarehouseKind => await database.WarehouseAttachments.Where(x => x.Id == row.Id).Select(x => x.Content).SingleOrDefaultAsync(cancellationToken),
				UnitKind => await database.UnitOfMeasureAttachments.Where(x => x.Id == row.Id).Select(x => x.Content).SingleOrDefaultAsync(cancellationToken),
				_ => await database.CompanyEmployeePhotos.Where(x => x.Id == row.Id).Select(x => x.Content).SingleOrDefaultAsync(cancellationToken),
			};
			if (content is null || content.Length == 0)
			{
				return (TransferStatus.Skipped, "رکورد یا محتوای آن وجود ندارد.");
			}

			await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
			// Existing files are copied byte for byte: the content rules apply to new uploads, not to kept records.
			using var staged = await files.StageAsync(database, tenantId, row.CompanyId, Guid.Empty, row.Name,
				FileContentRules.Detect(content), content, timeProvider.GetUtcNow().UtcDateTime, cancellationToken);
			var written = await store.ReadAsync(staged.File.RelativePath, cancellationToken);
			if (written is null || FileService.Hash(written) != staged.File.Sha256)
			{
				return (TransferStatus.Failed, "نسخهٔ نوشته‌شده روی هارد با دیتابیس یکی نیست.");
			}

			await database.SaveChangesAsync(cancellationToken);
			var id = staged.File.Id;
			// Only a row that is still not moved is claimed, so two runs cannot both take it.
			var claimed = row.Kind switch
			{
				CenterKind => await database.StorageCenterAttachments.Where(x => x.Id == row.Id && x.StoredFileId == null)
					.ExecuteUpdateAsync(s => s.SetProperty(x => x.StoredFileId, id), cancellationToken),
				WarehouseKind => await database.WarehouseAttachments.Where(x => x.Id == row.Id && x.StoredFileId == null)
					.ExecuteUpdateAsync(s => s.SetProperty(x => x.StoredFileId, id), cancellationToken),
				UnitKind => await database.UnitOfMeasureAttachments.Where(x => x.Id == row.Id && x.StoredFileId == null)
					.ExecuteUpdateAsync(s => s.SetProperty(x => x.StoredFileId, id), cancellationToken),
				_ => await database.CompanyEmployeePhotos.Where(x => x.Id == row.Id && x.StoredFileId == null)
					.ExecuteUpdateAsync(s => s.SetProperty(x => x.StoredFileId, id), cancellationToken),
			};
			if (claimed != 1)
			{
				return (TransferStatus.Skipped, "رکورد هم‌زمان تغییر کرده است.");
			}

			staged.Keep();
			await transaction.CommitAsync(cancellationToken);
			return (TransferStatus.Moved, "");
		}
		catch (Exception exception) when (exception is IOException or DbUpdateException or Microsoft.Data.SqlClient.SqlException)
		{
			logger.LogError(exception, "Moving attachment {AttachmentId} failed.", row.Id);
			return (TransferStatus.Failed, exception is IOException ? "پوشهٔ فایل‌ها در دسترس نیست." : "دیتابیس تغییر را نپذیرفت.");
		}
	}

	private static string Cell(string value) =>
		// A leading =, +, - or @ would run as a formula when the report is opened in a spreadsheet.
		"\"" + (value.Length > 0 && "=+-@".Contains(value[0]) ? "'" + value : value).Replace("\"", "\"\"") + "\"";
}
