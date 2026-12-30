namespace Infrastructure.Files;

/// <summary>Where the bytes of stored files live. Disk today; an object store can implement the same contract.</summary>
public interface IFileStore
{
	/// <summary>Writes a new file and returns its relative path. Nothing is left behind when it fails.</summary>
	Task<string> SaveAsync(Guid tenantId, Guid companyId, Guid fileId, DateTime utcNow, ReadOnlyMemory<byte> content,
		CancellationToken cancellationToken);

	/// <summary>The bytes, or null when the file is not there.</summary>
	Task<byte[]?> ReadAsync(string relativePath, CancellationToken cancellationToken);

	void Delete(string relativePath);

	/// <summary>Every stored file with the time it was last written, for the sweep of files that have no row.</summary>
	IEnumerable<(string RelativePath, DateTime WrittenUtc)> Enumerate();

	FileStoreStatus Status();

	/// <summary>Stores a text report next to the files and returns its full path.</summary>
	Task<string> WriteReportAsync(string name, string content, CancellationToken cancellationToken);
}

public sealed record FileStoreStatus(string Location, bool Available, long? FreeBytes);

public sealed class FileStoreUnavailableException(Exception inner)
	: IOException("The file store is not available.", inner);
