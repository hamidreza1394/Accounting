using System.Text.Json;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

// Issue #814 / follow-up: Visual Studio startup, console ergonomics, and connection-resolution
// precedence for the one-time bootstrap-admin command.
public sealed class VendorLocalStartupConfigurationTests
{
    [Fact]
    public void VisualStudioLaunchProfileUsesTheApplicationRoot()
    {
        var repositoryRoot = FindRepositoryRoot();
        var settingsPath = Path.Combine(
            repositoryRoot,
            "Vendor",
            "Vendor.Host",
            "Properties",
            "launchSettings.json");

        using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));
        var launchUrl = document.RootElement
            .GetProperty("profiles")
            .GetProperty("Vendor.Host")
            .GetProperty("launchUrl")
            .GetString();

        Assert.Equal("/", launchUrl);
    }

    [Fact]
    public void VendorConsolePromptsAndMessagesContainAsciiOnly()
    {
        var repositoryRoot = FindRepositoryRoot();
        var sourceFiles = new[]
        {
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Program.cs"),
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Bootstrap", "VendorBootstrapCommand.cs")
        };

        var consoleLines = sourceFiles
            .SelectMany(File.ReadAllLines)
            .Where(line =>
                line.Contains("Console.Write", StringComparison.Ordinal) ||
                line.Contains("Console.Error.Write", StringComparison.Ordinal) ||
                line.Contains("prompt.ReadLine(", StringComparison.Ordinal) ||
                line.Contains("prompt.ReadPassword(", StringComparison.Ordinal) ||
                line.Contains("prompt.WriteLine(", StringComparison.Ordinal) ||
                line.Contains("prompt.WriteSensitiveLine(", StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(consoleLines);
        Assert.All(consoleLines, line =>
            Assert.All(line, character => Assert.True(character <= 0x7F, $"Non-ASCII console text found: {line}")));
    }

    [Fact]
    public void FirstAdminGuidanceLetsTheOperatorEnterTheBootstrapSecretOnWindowsPowerShell()
    {
        var repositoryRoot = FindRepositoryRoot();
        var commandSource = File.ReadAllText(
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Bootstrap", "VendorBootstrapCommand.cs"));
        const string secretPrompt = "Enter the one-time bootstrap secret:";
        Assert.Contains(secretPrompt, commandSource, StringComparison.Ordinal);

        var cliReadmeText = File.ReadAllText(Path.Combine(repositoryRoot, "Vendor", "README.md"));
        // Headless CLI maintenance documentation keeps Windows PowerShell 5.1-compatible secret entry.
        Assert.Contains("Read-Host", cliReadmeText, StringComparison.Ordinal);
        Assert.Contains("-AsSecureString", cliReadmeText, StringComparison.Ordinal);
        Assert.Contains(secretPrompt, cliReadmeText, StringComparison.Ordinal);
        Assert.Contains("Remove-Item Env:FARANO_VENDOR_Bootstrap__Secret", cliReadmeText, StringComparison.Ordinal);
        Assert.DoesNotContain("RandomNumberGenerator]::GetBytes(", cliReadmeText, StringComparison.Ordinal);

        // User-facing web screens use graphical first-admin onboarding and never expose PowerShell snippets.
        var webUiFiles = new[]
        {
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Development", "StaticFiles", "index.html"),
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Web", "src", "App.tsx")
        };

        Assert.All(webUiFiles, path =>
        {
            var text = File.ReadAllText(path);
            Assert.DoesNotContain("Read-Host", text, StringComparison.Ordinal);
            Assert.DoesNotContain("bootstrap-admin", text, StringComparison.Ordinal);
            Assert.Contains("راه‌اندازی اولیه فرانو", text, StringComparison.Ordinal);
        });
    }

    /// <summary>
    /// Behavioral contract for bootstrap-admin connection resolution (Program.cs):
    /// 1. Explicit ConnectionStrings:VendorDb wins and Credential Manager is not consulted.
    /// 2. When configuration is blank, the saved per-user Credential Manager value is used.
    /// 3. When neither source exists the process exits with code 2 before any persistence work.
    /// No connection string or credential material may appear in the exit message.
    /// </summary>
    [Fact]
    public void BootstrapAdminConnectionResolutionPrecedenceIsDocumentedInProgram()
    {
        var repositoryRoot = FindRepositoryRoot();
        var programSource = File.ReadAllText(
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Program.cs"));

        // Explicit configuration path must be checked first.
        Assert.Contains(
            "string.IsNullOrWhiteSpace(builder.Configuration[\"ConnectionStrings:VendorDb\"])",
            programSource,
            StringComparison.Ordinal);

        // Credential Manager is only a fallback when configuration is blank.
        Assert.Contains("VendorDevelopmentDatabaseSetup.ReadSavedConnection()", programSource, StringComparison.Ordinal);

        // Clear failure when neither source exists: exit code 2 and a non-sensitive message.
        Assert.Contains("Environment.ExitCode = 2", programSource, StringComparison.Ordinal);
        Assert.Contains(
            "Vendor database connection is not configured. Run the local database setup first or set FARANO_VENDOR_ConnectionStrings__VendorDb.",
            programSource,
            StringComparison.Ordinal);

        // The error path must not embed or log any connection string / password material.
        Assert.DoesNotContain("Connection String", programSource, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Password=", programSource, StringComparison.Ordinal);
    }

    [Fact]
    public void BootstrapAdminRefusesNonInteractiveAndArgumentSecrets()
    {
        var repositoryRoot = FindRepositoryRoot();
        var programSource = File.ReadAllText(
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Program.cs"));

        Assert.Contains("bootstrap-admin accepts no command-line arguments; enter all secrets interactively.", programSource, StringComparison.Ordinal);
        Assert.Contains("bootstrap-admin requires an interactive terminal; redirected input/output is refused.", programSource, StringComparison.Ordinal);
        Assert.Contains("Environment.ExitCode = 2", programSource, StringComparison.Ordinal);
    }

    /// <summary>
    /// Issue #768 phase 1: a Development start without a Vendor database connection must
    /// fail with actionable guidance (Windows setup form vs. environment/User Secrets),
    /// never with a generic persistence error and never with connection material.
    /// </summary>
    [Fact]
    public void DevelopmentMissingConnectionDiagnosticsAreActionableAndNonSensitive()
    {
        var repositoryRoot = FindRepositoryRoot();
        var programSource = File.ReadAllText(
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Program.cs"));

        Assert.Contains("Vendor database connection is not configured for Development.", programSource, StringComparison.Ordinal);
        Assert.Contains("The Development database setup form requires Windows.", programSource, StringComparison.Ordinal);
        Assert.Contains("Visual Studio Vendor.Host profile (DevelopmentSetup:Enabled=true)", programSource, StringComparison.Ordinal);

        // The environment variable name and the User Secrets key are different shapes; both are named
        // explicitly so an operator does not paste the environment name into `dotnet user-secrets`.
        Assert.Contains("environment variable FARANO_VENDOR_ConnectionStrings__VendorDb", programSource, StringComparison.Ordinal);
        Assert.Contains("User Secrets key ConnectionStrings:VendorDb", programSource, StringComparison.Ordinal);
        Assert.Contains("builder.Environment.IsDevelopment()", programSource, StringComparison.Ordinal);

        // The diagnostics must not embed or log any connection string / password material.
        Assert.DoesNotContain("Password=", programSource, StringComparison.Ordinal);
    }

    [Fact]
    public void VendorHostDeclaresUserSecretsIdForLocalDevelopment()
    {
        var repositoryRoot = FindRepositoryRoot();
        var projectSource = File.ReadAllText(
            Path.Combine(repositoryRoot, "Vendor", "Vendor.Host", "Vendor.Host.csproj"));

        Assert.Contains("<UserSecretsId>", projectSource, StringComparison.Ordinal);
    }

    [Fact]
    public void VisualStudioLaunchProfileBindsHttpsLocalhost()
    {
        var repositoryRoot = FindRepositoryRoot();
        var settingsPath = Path.Combine(
            repositoryRoot,
            "Vendor",
            "Vendor.Host",
            "Properties",
            "launchSettings.json");

        using var document = JsonDocument.Parse(File.ReadAllText(settingsPath));
        var profile = document.RootElement
            .GetProperty("profiles")
            .GetProperty("Vendor.Host");
        var applicationUrl = profile.GetProperty("applicationUrl").GetString();
        var environment = profile.GetProperty("environmentVariables");

        Assert.Equal("https://localhost:5001", applicationUrl);
        Assert.Equal("Development", environment.GetProperty("ASPNETCORE_ENVIRONMENT").GetString());
        Assert.Equal("true", environment.GetProperty("FARANO_VENDOR_DevelopmentSetup__Enabled").GetString());
    }

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Vendor.sln")) &&
                Directory.Exists(Path.Combine(directory.FullName, "Vendor", "Vendor.Host")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the repository root from the test output directory.");
    }
}
