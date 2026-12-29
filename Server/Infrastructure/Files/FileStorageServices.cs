namespace Infrastructure.Files;

public static class FileStorageServices
{
	public static IServiceCollection AddFaranouFileStorage(this IServiceCollection services)
	{
		services.AddSingleton<IFileStore, DiskFileStore>();
		services.AddSingleton<FileService>();
		services.AddSingleton<FileTransferService>();
		services.AddSingleton<FileTransferRunner>();
		return services;
	}
}
