using Infrastructure.Licensing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Template.Tests.Integration;

public sealed class InstallationBindingStoreTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("faranou-binding-store-").FullName;
    private static readonly InstallationBinding Binding =
        new(1, "installation-bound-0001", "bound-customer", Guid.NewGuid());

    private string Primary => Path.Combine(_directory, InstallationBindingStore.FileName);
    private string Backup => Primary + InstallationBindingStore.BackupSuffix;

    private InstallationBindingStore Store() => new(new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?> { [InstallationBindingStore.DirectoryKey] = _directory })
        .Build());

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public void AbsentFilesMeanNoIdentity() => Assert.Null(Store().Current);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADamagedOrDeletedFile_IsReadFromItsBackup(bool damaged)
    {
        Store().Save(Binding);
        if (damaged)
            File.WriteAllText(Primary, "{ half");
        else
            File.Delete(Primary);

        Assert.Equal(Binding, Store().Current);
    }

    [Fact]
    public void ABackupThatCannotBeWritten_DoesNotUndoTheSave()
    {
        // A directory squatting on the backup path makes only the copy fail; the primary write is the save.
        Directory.CreateDirectory(Backup);
        var store = Store();

        store.Save(Binding);

        Assert.Equal(Binding, store.Current);
        Assert.Equal(Binding, Store().Current);
        Assert.True(File.Exists(Primary));
    }

    [Fact]
    public void AnUnreadableFile_FailsClosed_AndTheFailureIsNotCached()
    {
        Store().Save(Binding);
        var good = File.ReadAllBytes(Primary);
        File.WriteAllText(Primary, "{ half");
        File.WriteAllText(Backup, "");
        var store = Store();

        Assert.Throws<InstallationBindingUnavailableException>(() => store.Current);

        File.WriteAllBytes(Primary, good);
        Assert.Equal(Binding, store.Current);
    }

    private static readonly InstallationBinding Newer = Binding with { InstallationId = "installation-bound-0002" };

    // A directory on the temporary path of a file makes writing exactly that file fail.
    private void BlockWriting(string path) => Directory.CreateDirectory(path + ".tmp");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFailedBackupRewrite_LeavesNoOlderIdentityBehind(bool damagedPrimary)
    {
        Store().Save(Binding);
        if (damagedPrimary)
            File.WriteAllText(Primary, "{ half");
        BlockWriting(Backup);

        InstallationBinding? committed = null;
        Store().Save(Newer, saved => committed = saved);

        Assert.Equal(Newer, committed);
        Assert.Equal(Newer, Store().Current);
        Assert.False(File.Exists(Backup));
        File.Delete(Primary);
        Assert.Null(Store().Current);
    }

    [Fact]
    public void WhenThePrimaryCannotBeReplaced_TheOnlyValidCopyIsKept()
    {
        Store().Save(Binding);
        File.WriteAllText(Primary, "{ half");
        BlockWriting(Primary);

        var committed = false;
        Assert.ThrowsAny<Exception>(() => Store().Save(Newer, _ => committed = true));
        Assert.False(committed);

        Assert.Equal(Binding, Store().Current);
    }
}
