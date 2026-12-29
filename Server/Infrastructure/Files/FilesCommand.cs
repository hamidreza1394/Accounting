namespace Infrastructure.Files;

/// <summary>
/// Operator commands for the files of this installation: <c>--files migrate --confirm-backup</c>, <c>--files check</c>,
/// <c>--files restore-content --confirm-backup</c>. They run instead of the web host, on the configured database.
/// </summary>
public static class FilesCommand
{
	public const string Argument = "--files";
	private const string Confirmation = "--confirm-backup";

	public static bool IsCommand(IEnumerable<string> args) => args.Contains(Argument, StringComparer.OrdinalIgnoreCase);

	public static async Task<int> RunAsync(string[] args, IServiceProvider services, TextWriter output, TextWriter error)
	{
		var index = Array.FindIndex(args, a => string.Equals(a, Argument, StringComparison.OrdinalIgnoreCase));
		var verb = index + 1 < args.Length ? args[index + 1].ToLowerInvariant() : string.Empty;
		var confirmed = args.Contains(Confirmation, StringComparer.OrdinalIgnoreCase);
		if (verb is not ("migrate" or "check" or "restore-content") || (verb != "check" && !confirmed))
		{
			error.WriteLine($"Usage: --files migrate {Confirmation} | --files check | --files restore-content {Confirmation}");
			error.WriteLine("Back up the database and the files folder before moving or restoring files.");
			return 2;
		}

		await using var scope = services.CreateAsyncScope();
		var database = scope.ServiceProvider.GetRequiredService<Data.DatabaseContext>();
		var transfer = scope.ServiceProvider.GetRequiredService<FileTransferService>();
		if (verb == "check")
		{
			var problems = await transfer.CheckAsync(database, CancellationToken.None);
			foreach (var problem in problems)
			{
				output.WriteLine($"{problem.FileId} company={problem.CompanyId} {problem.Problem}");
			}

			output.WriteLine($"Problems: {problems.Count}");
			return problems.Count == 0 ? 0 : 1;
		}

		var items = verb == "migrate"
			? await transfer.MigrateAsync(database, (item, _) => output.WriteLine($"{item.Status} {item.AttachmentId} company={item.CompanyId}"), CancellationToken.None)
			: await transfer.RestoreAsync(database, CancellationToken.None);
		var path = await transfer.WriteReportAsync(verb, items, CancellationToken.None);
		var failed = items.Count(x => x.Status == TransferStatus.Failed);
		var skipped = items.Count(x => x.Status == TransferStatus.Skipped);
		output.WriteLine($"Done: {items.Count - failed - skipped}, skipped: {skipped}, failed: {failed}. Report: {path}");
		return failed + skipped == 0 ? 0 : 1;
	}
}
