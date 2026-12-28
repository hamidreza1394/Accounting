namespace Infrastructure.Files;

public sealed record TransferState(bool Running, int Total, int Moved, int Skipped, int Failed, string? ReportPath,
	IReadOnlyList<TransferItem> Problems, string? Error, Guid? RunId);

/// <summary>Runs one transfer at a time in the background for the administration page.</summary>
public sealed class FileTransferRunner(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<FileTransferRunner> logger)
{
	private const int ShownProblems = 200;
	private readonly Lock _gate = new();
	private CancellationTokenSource? _stop;
	private Guid? _run;
	private int _total, _moved, _skipped, _failed;
	private string? _report, _error;
	private readonly List<TransferItem> _problems = [];

	public TransferState State
	{
		get
		{
			lock (_gate)
			{
				return new TransferState(_stop is not null, _total, _moved, _skipped, _failed, _report, [.. _problems], _error, _run);
			}
		}
	}

	/// <summary>False when a transfer is already running.</summary>
	public bool Start()
	{
		CancellationTokenSource stop;
		lock (_gate)
		{
			if (_stop is not null)
			{
				return false;
			}

			stop = _stop = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping);
			(_total, _moved, _skipped, _failed, _report, _error) = (0, 0, 0, 0, null, null);
			_run = Guid.NewGuid();
			_problems.Clear();
		}

		_ = Task.Run(() => RunAsync(stop.Token));
		return true;
	}

	/// <summary>Stops the run the administrator was looking at, never a later one.</summary>
	public bool Stop(Guid runId)
	{
		lock (_gate)
		{
			if (_stop is null || _run != runId)
			{
				return false;
			}

			_stop.Cancel();
			return true;
		}
	}

	private async Task RunAsync(CancellationToken cancellationToken)
	{
		var all = new List<TransferItem>();
		try
		{
			await using var scope = scopes.CreateAsyncScope();
			var transfer = scope.ServiceProvider.GetRequiredService<FileTransferService>();
			await transfer.MigrateAsync(scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>(), (item, total) =>
			{
				all.Add(item);
				lock (_gate)
				{
					_total = total;
					if (item.Status == TransferStatus.Moved) _moved++;
					else
					{
						if (item.Status == TransferStatus.Skipped) _skipped++;
						else _failed++;
						if (_problems.Count < ShownProblems) _problems.Add(item);
					}
				}
			}, cancellationToken);
		}
		catch (OperationCanceledException)
		{
			// Stopped by the administrator; what was moved stays moved.
		}
		catch (Exception exception)
		{
			logger.LogError(exception, "The file transfer stopped on an error.");
			lock (_gate) _error = "انتقال با خطا متوقف شد؛ جزئیات در گزارش سرور ثبت شده است.";
		}

		try
		{
			await using var scope = scopes.CreateAsyncScope();
			var path = await scope.ServiceProvider.GetRequiredService<FileTransferService>()
				.WriteReportAsync("transfer", all, CancellationToken.None);
			lock (_gate) _report = path;
		}
		catch (Exception exception)
		{
			logger.LogError(exception, "The transfer report could not be written.");
			lock (_gate) _error ??= "گزارش تک‌تک فایل‌ها ذخیره نشد؛ پوشهٔ فایل‌ها را بررسی کنید.";
		}

		lock (_gate)
		{
			_stop?.Dispose();
			_stop = null;
		}
	}
}
