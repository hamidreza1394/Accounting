using Infrastructure.Licensing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using Xunit;

namespace Template.Tests.Integration;

/// <summary>
/// Unit tests of the one-time local activation bootstrap credential (D-173), independent of SQL
/// Server: file creation, permission enforcement, the durable consumption latch and the fail-closed
/// behaviour of an unusable directory. The HTTP surface tests build on these guarantees.
/// </summary>
public sealed class FirstActivationBootstrapTokenTests
{
    private const string TokenFileName = "activation-bootstrap-token.txt";

    [Fact]
    public void CreatesARestrictedFileAndAcceptsOnlyItsContent()
    {
        using var directory = new TemporaryDirectory();
        var token = Create(directory.Path);

        Assert.True(token.TryEnsure());
        var path = Assert.IsType<string>(token.FilePath);
        Assert.True(File.Exists(path));
        var value = File.ReadAllText(path).Trim();
        Assert.True(value.Length >= 32);
        Assert.True(token.Matches(value));
        Assert.False(token.Matches(value[..^1]));
        Assert.False(token.Matches(value + "0"));
        Assert.False(token.Matches(null));
        Assert.False(token.Matches(string.Empty));
        AssertNoWiderUnixPermissions(path);
    }

    [Fact]
    public void ReusesTheStoredCredentialAfterARestart()
    {
        using var directory = new TemporaryDirectory();
        Assert.True(Create(directory.Path).TryEnsure());
        var value = File.ReadAllText(Path.Combine(directory.Path, TokenFileName)).Trim();

        // A restarted host resolves a new instance against the same directory: the operator's file
        // must keep working, and no second credential may be minted.
        var restarted = Create(directory.Path);
        Assert.True(restarted.TryEnsure());
        Assert.True(restarted.Matches(value));
    }

    [Fact]
    public void DoesNotTrustAFileAnotherIdentityCouldReadAndIssuesAFreshCredential()
    {
        if (OperatingSystem.IsWindows()) return;
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, TokenFileName);
        var stale = new string('a', 40);
        File.WriteAllText(path, stale);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.OtherRead);
        Assert.True((File.GetUnixFileMode(path) & UnixFileMode.OtherRead) != 0);

        var token = Create(directory.Path);

        // A file another local identity could read was never a credential: fixing its permissions
        // must not make its value acceptable. A fresh credential is issued through the secure
        // creation path, and the stale value is refused.
        Assert.True(token.TryEnsure());
        Assert.True(File.Exists(path));
        AssertNoWiderUnixPermissions(path);
        var fresh = File.ReadAllText(path).Trim();
        Assert.NotEqual(stale, fresh);
        Assert.True(token.Matches(fresh));
        Assert.False(token.Matches(stale));
    }

    [Fact]
    public void DoesNotTrustATamperedExistingFile()
    {
        if (OperatingSystem.IsWindows()) return;
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, TokenFileName);
        // A value planted while the file was unprotected: plausible in shape, not a credential.
        var planted = new string('z', 40);
        File.WriteAllText(path, planted);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite |
            UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.OtherRead | UnixFileMode.OtherWrite);

        var token = Create(directory.Path);

        Assert.True(token.TryEnsure());
        Assert.True(File.Exists(path));
        AssertNoWiderUnixPermissions(path);
        var fresh = File.ReadAllText(path).Trim();
        Assert.NotEqual(planted, fresh);
        Assert.True(token.Matches(fresh));
        Assert.False(token.Matches(planted));
    }

    [Fact]
    public void AFailedConsumptionMarkerKeepsTheTokenSoARestartCanRecordIt()
    {
        using var directory = new TemporaryDirectory();
        var tokenPath = Path.Combine(directory.Path, TokenFileName);
        var markerPath = Path.Combine(directory.Path, TokenFileName + ".consumed");
        var token = Create(directory.Path);
        Assert.True(token.TryEnsure());
        var value = File.ReadAllText(tokenPath).Trim();

        // The durable latch cannot be written (a directory occupies the marker path): the token
        // file must stay, otherwise a restart would find neither marker nor token and mint a fresh
        // credential, resurrecting the one-time guarantee's failure mode.
        Directory.CreateDirectory(markerPath);
        token.Consume();
        Assert.True(token.IsConsumed);
        Assert.False(token.Matches(value));
        Assert.True(File.Exists(tokenPath));

        // A restarted host re-reads the SAME credential — no fresh one is minted — and records the
        // consumption on the next attempt, after the blocker is gone.
        Directory.Delete(markerPath);
        var restarted = Create(directory.Path);
        Assert.True(restarted.TryEnsure());
        Assert.True(restarted.Matches(value));
        Assert.False(restarted.IsConsumed);
        restarted.Consume();
        Assert.True(File.Exists(markerPath));
        Assert.False(File.Exists(tokenPath));
        Assert.False(restarted.TryEnsure());
    }

    [Fact]
    public void AFailedConsumptionMarkerOnAnUnwritableDirectoryKeepsTheToken()
    {
        if (OperatingSystem.IsWindows()) return;
        using var directory = new TemporaryDirectory();
        var tokenPath = Path.Combine(directory.Path, TokenFileName);
        var token = Create(directory.Path);
        Assert.True(token.TryEnsure());
        var value = File.ReadAllText(tokenPath).Trim();

        // Access error on the marker write (the directory loses write access): the token file is
        // kept so the consumption can be recorded after the permission is restored.
        File.SetUnixFileMode(directory.Path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        try
        {
            token.Consume();
            Assert.True(token.IsConsumed);
            Assert.True(File.Exists(tokenPath));

            File.SetUnixFileMode(directory.Path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var restarted = Create(directory.Path);
            Assert.True(restarted.TryEnsure());
            Assert.True(restarted.Matches(value));
            restarted.Consume();
            Assert.True(File.Exists(Path.Combine(directory.Path, TokenFileName + ".consumed")));
            Assert.False(File.Exists(tokenPath));
        }
        finally
        {
            File.SetUnixFileMode(directory.Path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void ConsumedCredentialIsDeadAcrossRestartsAndIsNeverReissued()
    {
        using var directory = new TemporaryDirectory();
        var token = Create(directory.Path);
        Assert.True(token.TryEnsure());
        var value = File.ReadAllText(Path.Combine(directory.Path, TokenFileName)).Trim();

        token.Consume();

        Assert.True(token.IsConsumed);
        Assert.False(token.Matches(value));
        Assert.False(token.TryEnsure());
        Assert.False(File.Exists(Path.Combine(directory.Path, TokenFileName)));
        Assert.True(File.Exists(Path.Combine(directory.Path, TokenFileName + ".consumed")));
        // Re-issuing here would resurrect a credential that was already spent.
        Assert.False(File.Exists(Path.Combine(directory.Path, TokenFileName)));

        var restarted = Create(directory.Path);
        Assert.False(restarted.TryEnsure());
        Assert.False(restarted.Matches(value));
        Assert.False(File.Exists(Path.Combine(directory.Path, TokenFileName)));
    }

    [Fact]
    public void ATombstonedTokenFileIsRefusedInsteadOfReissued()
    {
        // The state a platform leaves behind when it refuses the deletion of a consumed file: the
        // secret is overwritten in place. The next start must refuse, not mint a new credential.
        using var directory = new TemporaryDirectory();
        var path = Path.Combine(directory.Path, TokenFileName);
        File.WriteAllText(path, "consumed");

        var token = Create(directory.Path);

        Assert.False(token.TryEnsure());
        Assert.True(token.IsConsumed);
        Assert.Equal("consumed", File.ReadAllText(path).Trim());
    }

    [Fact]
    public void AConsumptionMarkerWithoutATokenFileAlsoRefuses()
    {
        using var directory = new TemporaryDirectory();
        File.WriteAllText(Path.Combine(directory.Path, TokenFileName + ".consumed"), "consumed");

        var token = Create(directory.Path);

        Assert.False(token.TryEnsure());
        Assert.False(File.Exists(Path.Combine(directory.Path, TokenFileName)));
    }

    [Fact]
    public void UnusableDirectoryFailsClosedWithoutThrowing()
    {
        using var directory = new TemporaryDirectory();
        // A FILE where the token directory must be created: no credential can be written, and the
        // failure must stay a refusal (the host keeps running).
        var blocker = Path.Combine(directory.Path, "blocker");
        File.WriteAllText(blocker, "x");
        var token = Create(Path.Combine(blocker, "tokens"));

        Assert.False(token.TryEnsure());
        Assert.False(token.Matches(new string('a', 32)));
    }

    [Fact]
    public void InvalidConfiguredPathNeverThrows()
    {
        var token = Create("invalid\u0000directory");

        Assert.Null(Record.Exception(() => _ = token.FilePath));
        Assert.False(token.TryEnsure());
    }

    [Fact]
    public void DefaultDirectoryFollowsTheLicensingDataDirectory()
    {
        using var directory = new TemporaryDirectory();
        var token = Create(null, directory.Path);

        Assert.Equal(Path.Combine(Path.GetFullPath(directory.Path), TokenFileName), token.FilePath);
        Assert.True(token.TryEnsure());
        Assert.True(File.Exists(Path.Combine(directory.Path, TokenFileName)));
    }

    [Fact]
    public void ExplicitDirectoryWinsOverTheDataDirectory()
    {
        using var data = new TemporaryDirectory();
        using var explicitDirectory = new TemporaryDirectory();
        var token = Create(explicitDirectory.Path, data.Path);

        Assert.Equal(Path.Combine(Path.GetFullPath(explicitDirectory.Path), TokenFileName), token.FilePath);
        Assert.True(token.TryEnsure());
        Assert.False(File.Exists(Path.Combine(data.Path, TokenFileName)));
    }

    [Fact]
    public void ConcurrentFirstCallsSettleOnOneCredential()
    {
        using var directory = new TemporaryDirectory();
        var token = Create(directory.Path);
        var results = new bool[16];

        Parallel.For(0, results.Length, index => results[index] = token.TryEnsure());

        Assert.All(results, Assert.True);
        var value = File.ReadAllText(Path.Combine(directory.Path, TokenFileName)).Trim();
        Assert.True(token.Matches(value));
        Assert.Single(Directory.GetFiles(directory.Path, TokenFileName));
    }

    [Fact]
    public void ReopeningTheWindowClearsTheConsumptionLatch()
    {
        using var directory = new TemporaryDirectory();
        var token = Create(directory.Path);
        Assert.True(token.TryEnsure());
        var first = File.ReadAllText(Path.Combine(directory.Path, TokenFileName)).Trim();
        token.Consume();
        Assert.False(token.TryEnsure());

        // A deliberately reopened bootstrap window (fresh installation state) is the only path that
        // may clear the latch; it then issues a different credential.
        token.ResetForReopenedBootstrapWindow();
        Assert.False(token.IsConsumed);
        Assert.True(token.TryEnsure());
        var second = File.ReadAllText(Path.Combine(directory.Path, TokenFileName)).Trim();
        Assert.NotEqual(first, second);
        Assert.False(token.Matches(first));
        Assert.True(token.Matches(second));
    }

    private static FirstActivationBootstrapToken Create(string? bootstrapTokenDirectory, string? dataDirectory = null)
    {
        var settings = new Dictionary<string, string?>();
        if (bootstrapTokenDirectory is not null)
            settings[FirstActivationOptions.SectionName + ":BootstrapTokenDirectory"] = bootstrapTokenDirectory;
        if (dataDirectory is not null)
            settings[InstallationBindingStore.DirectoryKey] = dataDirectory;
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        return new FirstActivationBootstrapToken(
            Options.Create(new FirstActivationOptions { BootstrapTokenDirectory = bootstrapTokenDirectory }),
            configuration);
    }

    private static void AssertNoWiderUnixPermissions(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        var mode = File.GetUnixFileMode(path);
        Assert.Equal(UnixFileMode.None, mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite |
            UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite,
            mode & (UnixFileMode.UserRead | UnixFileMode.UserWrite));
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(),
                "faranou-bootstrap-token-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
