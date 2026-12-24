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
}
