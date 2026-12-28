using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Files;

/// <summary>The one place that connects a <see cref="Domain.StoredFile"/> row with its bytes.</summary>
public sealed class FileService(IFileStore store, ILogger<FileService> logger)
{
	public static readonly TimeSpan Retention = TimeSpan.FromDays(30);

	/// <summary>
	/// Writes the bytes and adds the row to the context. The caller saves; unless <see cref="StagedFile.Keep"/> is
	/// called, disposing removes the written file, so a failed save leaves nothing behind.
	/// </summary>
	public async Task<StagedFile> StageAsync(Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid userId,
		string name, string contentType, byte[] content, DateTime utcNow, CancellationToken cancellationToken)
	{
		var id = Guid.NewGuid();
		var path = await store.SaveAsync(tenantId, companyId, id, utcNow, content, cancellationToken);
		var file = new Domain.StoredFile
		{
			TenantId = tenantId,
			CompanyId = companyId,
			RelativePath = path,
			OriginalName = name,
			ContentType = contentType,
			Size = content.Length,
			Sha256 = Hash(content),
			CreatedAtUtc = utcNow,
			CreatedByUserId = userId,
		};
		file.SetId(id);
		database.StoredFiles.Add(file);
		return new StagedFile(file, store);
	}

	/// <summary>The bytes of a file of this tenant and company, or null when it is missing or no longer intact.</summary>
	public async Task<byte[]?> ReadAsync(Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid fileId,
		CancellationToken cancellationToken)
	{
		var file = await database.StoredFiles.AsNoTracking()
			.SingleOrDefaultAsync(x => x.TenantId == tenantId && x.CompanyId == companyId && x.Id == fileId, cancellationToken);
		if (file is null)
		{
			return null;
		}

		try
		{
			var content = await store.ReadAsync(file.RelativePath, cancellationToken);
			if (content is not null && Hash(content) == file.Sha256)
			{
				return content;
			}

			logger.LogError("Stored file {FileId} is {Problem}.", file.Id, content is null ? "missing" : "changed");
			return null;
		}
		catch (FileStoreUnavailableException exception)
		{
			logger.LogError(exception, "The file store could not be read.");
			return null;
		}
	}

	/// <summary>Starts the retention of a file whose attachment is being removed in the same save.</summary>
	public static async Task ReleaseAsync(Data.DatabaseContext database, Guid tenantId, Guid companyId, Guid? fileId,
		DateTime utcNow, CancellationToken cancellationToken)
	{
		if (fileId is not { } id)
		{
			return;
		}

		var file = await database.StoredFiles.SingleOrDefaultAsync(
			x => x.TenantId == tenantId && x.CompanyId == companyId && x.Id == id, cancellationToken);
		if (file is not null)
		{
			file.DeletedAtUtc = utcNow;
			file.PurgeAfterUtc = utcNow + Retention;
		}
	}

	public static string Hash(ReadOnlySpan<byte> content) => System.Convert.ToHexStringLower(SHA256.HashData(content));
}

public sealed class StagedFile(Domain.StoredFile file, IFileStore store) : IDisposable
{
	private bool _kept;

	public Domain.StoredFile File { get; } = file;

	/// <summary>Call once the row is saved and only the commit is left: from here the file must survive.</summary>
	public void Keep() => _kept = true;

	public void Dispose()
	{
		if (!_kept)
		{
			store.Delete(File.RelativePath);
		}
	}
}
