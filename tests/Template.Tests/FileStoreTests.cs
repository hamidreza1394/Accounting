using Infrastructure.Files;
using Microsoft.Extensions.Configuration;
using SkiaSharp;
using Xunit;

namespace Template.Tests;

public sealed class FileStoreTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"faranou-store-{Guid.NewGuid():N}");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DiskFileStore Store(string? path = null) => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [DiskFileStore.RootSetting] = path ?? root }).Build());

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AFileIsKeptByTenantCompanyAndUtcMonth_AndNeverOverwritten()
    {
        var store = Store();
        var (tenant, company, id) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var when = new DateTime(2026, 3, 31, 23, 0, 0, DateTimeKind.Utc);

        var path = await store.SaveAsync(tenant, company, id, when, new byte[] { 1 }, Token);

        Assert.Equal($"{tenant:N}/{company:N}/2026/03/{id:N}", path);
        await Assert.ThrowsAsync<FileStoreUnavailableException>(() => store.SaveAsync(tenant, company, id, when, new byte[] { 2 }, Token));
        Assert.Equal(new byte[] { 1 }, await store.ReadAsync(path, Token));
        Assert.Equal(path, Assert.Single(store.Enumerate()).RelativePath);
    }

    [Fact]
    public async Task AFolderInsideTheInstallationIsRefused_BecauseAnUpdateWouldLeaveItBehind()
    {
        var inside = Path.Combine(AppContext.BaseDirectory, "stored-files");
        var store = Store(inside);

        Assert.False(store.Status().Available);
        await Assert.ThrowsAsync<FileStoreUnavailableException>(() =>
            store.SaveAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, new byte[] { 1 }, Token));
        Assert.False(Directory.Exists(inside));
    }

    [Fact]
    public async Task ARefusedFolderInsideTheInstallationIsNeverSweptOrDeletedFrom()
    {
        var inside = Path.Combine(AppContext.BaseDirectory, "kept-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(inside);
        var kept = Path.Combine(inside, "application-file");
        await File.WriteAllBytesAsync(kept, [1], Token);
        try
        {
            var store = Store(inside);

            Assert.Empty(store.Enumerate());
            store.Delete("application-file");

            Assert.True(File.Exists(kept));
        }
        finally
        {
            Directory.Delete(inside, recursive: true);
        }
    }

    [Fact]
    public void ALinkThatLeadsIntoTheInstallationIsRefused()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "Creating a link needs extra rights on Windows.");
        var target = Path.Combine(AppContext.BaseDirectory, "linked-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(target);
        Directory.CreateDirectory(root);
        var alias = Path.Combine(root, "alias");
        try
        {
            Directory.CreateSymbolicLink(alias, target);

            Assert.False(Store(alias).Status().Available);
        }
        finally
        {
            Directory.Delete(alias);
            Directory.Delete(target);
        }
    }

    [Fact]
    public async Task ALinkedFolderInsideTheRootIsNeverReadWrittenOrDeletedThrough()
    {
        Assert.SkipUnless(!OperatingSystem.IsWindows(), "Creating a link needs extra rights on Windows.");
        var outside = root + "-outside";
        Directory.CreateDirectory(outside);
        Directory.CreateDirectory(root);
        var victim = Path.Combine(outside, "victim");
        await File.WriteAllBytesAsync(victim, [7], Token);
        Guid tenant = Guid.NewGuid(), company = Guid.NewGuid();
        var links = new[] { Path.Combine(root, tenant.ToString("N")), Path.Combine(root, ".tmp") };
        try
        {
            Directory.CreateSymbolicLink(links[0], outside);
            var store = Store();
            var linked = $"{tenant:N}/victim";

            await Assert.ThrowsAsync<FileStoreUnavailableException>(() => store.ReadAsync(linked, Token));
            store.Delete(linked);
            Assert.True(File.Exists(victim));
            await Assert.ThrowsAsync<FileStoreUnavailableException>(() =>
                store.SaveAsync(tenant, company, Guid.NewGuid(), DateTime.UtcNow, new byte[] { 1 }, Token));

            Directory.CreateSymbolicLink(links[1], outside);
            await Assert.ThrowsAsync<FileStoreUnavailableException>(() =>
                store.SaveAsync(Guid.NewGuid(), company, Guid.NewGuid(), DateTime.UtcNow, new byte[] { 1 }, Token));
            Assert.Equal([victim], Directory.GetFiles(outside, "*", SearchOption.AllDirectories));
        }
        finally
        {
            foreach (var link in links.Where(x => new FileInfo(x).LinkTarget is not null))
            {
                Directory.Delete(link);
            }

            Directory.Delete(outside, recursive: true);
        }
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("a/../../outside")]
    [InlineData("/etc/hostname")]
    [InlineData("")]
    public async Task APathOutsideTheRootIsRefused(string path)
    {
        var store = Store();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.ReadAsync(path, Token));
        Assert.Throws<InvalidOperationException>(() => store.Delete(path));
    }

    [Fact]
    public async Task AFolderThatCannotBeUsedIsReported_AndNothingIsSaved()
    {
        Directory.CreateDirectory(root);
        var blocker = Path.Combine(root, "file");
        await File.WriteAllBytesAsync(blocker, [1], Token);
        var store = Store(Path.Combine(blocker, "inside"));

        Assert.False(store.Status().Available);
        await Assert.ThrowsAsync<FileStoreUnavailableException>(() =>
            store.SaveAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), DateTime.UtcNow, new byte[] { 1 }, Token));
    }

    [Theory]
    [InlineData("run.EXE", new byte[] { 1 })]
    [InlineData("run.exe. ", new byte[] { 1 })]
    [InlineData("letter.txt", new byte[] { 0x7F, 0x45, 0x4C, 0x46 })]
    [InlineData("note", new byte[] { 0x23, 0x21, 0x2F })]
    [InlineData("photo.jpg", new byte[] { 1, 2, 3 })]
    [InlineData("broken.png", new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1 })]
    public void ProgramsAndDisguisedOrBrokenFilesAreRefused(string name, byte[] content) =>
        Assert.NotNull(FileContentRules.Reject(name, content));

    [Fact]
    public void AnEmptyArchiveAndTextBeginningWithMzAreAccepted_AProgramHeaderIsNot()
    {
        byte[] emptyZip = [0x50, 0x4B, 0x05, 0x06, .. new byte[18]];
        Assert.Null(FileContentRules.Reject("empty.zip", emptyZip));
        Assert.Null(FileContentRules.Reject("rates.csv", "MZN,amount\r\nMZN,100\r\n"u8.ToArray()));
        Assert.NotNull(FileContentRules.Reject("note.txt", [0x4D, 0x5A, 0x90, 0x00, 3, 0, 0, 0]));
    }

    [Fact]
    public void AnEmployeePhotoIsTurnedUpright_AsItsCameraMarkedIt()
    {
        using var bitmap = new SKBitmap(40, 20);
        // Red on the left, blue on the right: after a clockwise turn red is on top.
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            using var paint = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, 20, 20, paint);
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, 90);
        var jpeg = data.ToArray();
        // An EXIF segment with orientation 6 (turn 90 degrees clockwise), placed right after the start of image.
        byte[] exif =
        [
            0xFF, 0xE1, 0x00, 0x22, (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            (byte)'M', (byte)'M', 0, 0x2A, 0, 0, 0, 8,
            0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0,
        ];

        var photo = EmployeePhotoCompressor.Compress([.. jpeg[..2], .. exif, .. jpeg[2..]]);

        Assert.NotNull(photo);
        using var upright = SKBitmap.Decode(photo.Value.Content);
        Assert.Equal((20, 40), (upright.Width, upright.Height));
        var (top, bottom) = (upright.GetPixel(10, 5), upright.GetPixel(10, 35));
        Assert.True(top.Red > 200 && top.Blue < 60);
        Assert.True(bottom.Blue > 200 && bottom.Red < 60);
    }

    [Fact]
    public void AnImageIsAcceptedUpToTheSideLimit()
    {
        static byte[] Png(int width)
        {
            using var bitmap = new SKBitmap(width, 1);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        Assert.Null(FileContentRules.Reject("a.png", Png(FileContentRules.MaxImageSide)));
        Assert.NotNull(FileContentRules.Reject("a.png", Png(FileContentRules.MaxImageSide + 1)));
        Assert.Null(FileContentRules.Reject("a.txt", new byte[] { 1 }));
    }
}
