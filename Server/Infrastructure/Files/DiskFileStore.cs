using System.Text;

namespace Infrastructure.Files;

/// <summary>
/// Files on the server's disk under <c>FileStorage:RootPath</c> as <c>{tenant}/{company}/{yyyy}/{MM}/{fileId}</c>
/// (UTC date). Nothing a user typed is part of a path, and every path is checked to stay inside the root.
/// </summary>
public sealed class DiskFileStore : IFileStore
{
	public const string RootSetting = "FileStorage:RootPath";
	private const string TemporaryFolder = ".tmp";
	private const string ReportsFolder = "reports";
	private readonly string _root;
	private readonly bool _insideApplication;

	public DiskFileStore(IConfiguration configuration)
	{
		var configured = configuration[RootSetting];
		if (string.IsNullOrWhiteSpace(configured))
		{
			// Beside the installation's other data (the folder the installer protects), else the ProgramData default.
			var data = configuration[Infrastructure.Licensing.InstallationBindingStore.DirectoryKey];
			configured = Path.Combine(string.IsNullOrWhiteSpace(data)
				? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Faranou", "Customer")
				: data, "Files");
		}

		_root = Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured));
		// An update replaces the installation folder, so files kept inside it would be left behind.
		// Links are followed, so an alias outside the folder that leads into it is refused too.
		_insideApplication = Infrastructure.DatabaseSetup.DatabaseSettingsLocation.IsInside(_root, AppContext.BaseDirectory);
	}

	public async Task<string> SaveAsync(Guid tenantId, Guid companyId, Guid fileId, DateTime utcNow,
		ReadOnlyMemory<byte> content, CancellationToken cancellationToken)
	{
		var relative = string.Create(System.Globalization.CultureInfo.InvariantCulture,
			$"{tenantId:N}/{companyId:N}/{utcNow:yyyy}/{utcNow:MM}/{fileId:N}");
		if (_insideApplication)
		{
			throw new FileStoreUnavailableException(new InvalidOperationException(
				$"{RootSetting} must be outside the installation folder."));
		}

		var target = Resolve(relative);
		var temporary = Path.Combine(_root, TemporaryFolder, $"{fileId:N}.{Guid.NewGuid():N}");
		try
		{
			ThrowIfLinked(temporary);
			ThrowIfLinked(target);
			Directory.CreateDirectory(Path.GetDirectoryName(temporary)!);
			Directory.CreateDirectory(Path.GetDirectoryName(target)!);
			await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
			{
				await stream.WriteAsync(content, cancellationToken);
				stream.Flush(flushToDisk: true);
			}

			// Never overwrites: a file id is written exactly once.
			File.Move(temporary, target, overwrite: false);
			return relative;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new FileStoreUnavailableException(exception);
		}
		finally
		{
			TryDelete(temporary);
		}
	}

	public async Task<byte[]?> ReadAsync(string relativePath, CancellationToken cancellationToken)
	{
		var path = Resolve(relativePath);
		try
		{
			ThrowIfLinked(path);
			return await File.ReadAllBytesAsync(path, cancellationToken);
		}
		catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
		{
			return null;
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			throw new FileStoreUnavailableException(exception);
		}
	}

	public void Delete(string relativePath)
	{
		var path = Resolve(relativePath);
		// What a link leads to is not a file of this store, so it is left alone.
		// Nothing under a refused root is removed: the files there may be the application's own.
		if (!_insideApplication && !IsLinked(path))
		{
			TryDelete(path);
		}
	}

	public IEnumerable<(string RelativePath, DateTime WrittenUtc)> Enumerate()
	{
		if (_insideApplication || !Directory.Exists(_root))
		{
			yield break;
		}

		foreach (var path in Directory.EnumerateFiles(_root, "*", new EnumerationOptions
		{
			RecurseSubdirectories = true,
			IgnoreInaccessible = false,
			// A link or junction inside the folder must never lead the sweep to files outside it.
			AttributesToSkip = FileAttributes.ReparsePoint,
		}))
		{
			var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
			if (!relative.StartsWith(ReportsFolder + "/", StringComparison.Ordinal))
			{
				yield return (relative, File.GetLastWriteTimeUtc(path));
			}
		}
	}

	public FileStoreStatus Status()
	{
		if (_insideApplication)
		{
			return new FileStoreStatus(_root, false, null);
		}

		try
		{
			Directory.CreateDirectory(_root);
			var probe = Path.Combine(_root, $".probe-{Guid.NewGuid():N}");
			File.WriteAllBytes(probe, [1]);
			File.Delete(probe);
			return new FileStoreStatus(_root, true, FreeSpace());
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			return new FileStoreStatus(_root, false, null);
		}
	}

	public async Task<string> WriteReportAsync(string name, string content, CancellationToken cancellationToken)
	{
		var path = Resolve($"{ReportsFolder}/{name}");
		ThrowIfLinked(path);
		Directory.CreateDirectory(Path.GetDirectoryName(path)!);
		await File.WriteAllTextAsync(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), cancellationToken);
		return path;
	}

	private long? FreeSpace()
	{
		try
		{
			return new DriveInfo(_root).AvailableFreeSpace;
		}
		catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
		{
			return null;
		}
	}

	private string Resolve(string relativePath)
	{
		if (string.IsNullOrWhiteSpace(relativePath) || Path.IsPathRooted(relativePath))
		{
			throw new InvalidOperationException("A stored file path must be relative.");
		}

		var full = Path.GetFullPath(Path.Combine(_root, relativePath));
		var prefix = Path.EndsInDirectorySeparator(_root) ? _root : _root + Path.DirectorySeparatorChar;
		return full.StartsWith(prefix, StringComparison.Ordinal)
			? full
			: throw new InvalidOperationException("A stored file path leaves the storage folder.");
	}

	/// <summary>
	/// Whether a part of the path below the root is a symbolic link or junction, which could lead outside the folder.
	/// The root itself may be one: the operator chose it.
	/// </summary>
	private bool IsLinked(string path)
	{
		var part = _root;
		foreach (var name in Path.GetRelativePath(_root, path).Split(Path.DirectorySeparatorChar))
		{
			part = Path.Combine(part, name);
			if (new FileInfo(part).LinkTarget is not null)
			{
				return true;
			}
		}

		return false;
	}

	private void ThrowIfLinked(string path)
	{
		if (IsLinked(path))
		{
			throw new IOException("A folder or file inside the storage folder is a link.");
		}
	}

	private static void TryDelete(string path)
	{
		try
		{
			File.Delete(path);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
		{
			// The sweep of files without a row removes it later.
		}
	}
}
