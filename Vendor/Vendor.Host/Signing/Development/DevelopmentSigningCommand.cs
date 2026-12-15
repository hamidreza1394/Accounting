using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Faranou.Vendor.Host.Signing.Development;

/// <summary>
/// Operator command for the Development signing token: <c>--development-signing status</c> prints the
/// public keys, <c>--development-signing rotate [license|provisioning|offline-revocation ...]</c> adds a new
/// versioned key (earlier keys stay valid for verification). Prints only public data; never a PIN or key.
/// Development only: it refuses to run against any other environment name.
/// </summary>
public static class DevelopmentSigningCommand
{
    public const string CommandName = "--development-signing";

    public static bool IsRequested(IReadOnlyList<string> args) =>
        args.Count > 0 && string.Equals(args[0], CommandName, StringComparison.OrdinalIgnoreCase);

    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        IConfiguration configuration,
        string environmentName,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (!string.Equals(environmentName, "Development", StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("The Development signing command only runs with ASPNETCORE_ENVIRONMENT=Development.");
            return 2;
        }

        var action = args.Count > 1 ? args[1] : string.Empty;
        if (action is not ("status" or "rotate"))
        {
            error.WriteLine($"Usage: {CommandName} status | rotate [{string.Join('|', DevelopmentSigningBootstrap.Purposes)}]");
            return 2;
        }

        var options = configuration.GetSection(DevelopmentSigningOptions.SectionName).Get<DevelopmentSigningOptions>()
                      ?? new DevelopmentSigningOptions();
        options.Enabled = true;
        var paths = DevelopmentSigningPaths.Resolve(options);
        using var loggerFactory = LoggerFactory.Create(builder => builder.AddSimpleConsole());
        var bootstrap = new DevelopmentSigningBootstrap(
            options,
            paths,
            DevelopmentSigningSecretStores.Create(paths),
            new NoSoftHsmInstaller(loggerFactory.CreateLogger<NoSoftHsmInstaller>()),
            new DevelopmentSigningStatus(TimeProvider.System),
            loggerFactory.CreateLogger<DevelopmentSigningBootstrap>());

        var purposes = args.Skip(2).ToArray();
        var result = action == "rotate"
            ? await bootstrap.RotateAsync(purposes.Length == 0 ? DevelopmentSigningBootstrap.Purposes.ToArray() : purposes, cancellationToken)
            : await bootstrap.EnsureAsync(allowInstall: false, cancellationToken);

        if (!result.Succeeded)
        {
            error.WriteLine($"{result.Failure?.Code}: {result.Failure?.MessageFa}");
            return 1;
        }

        output.WriteLine(JsonSerializer.Serialize(
            new { schemaVersion = 1, keys = result.PublicKeys },
            new JsonSerializerOptions { WriteIndented = true }));
        if (action == "rotate")
        {
            output.WriteLine("Restart Vendor so the new public keys are published into the trust stores. Earlier keys stay trusted.");
        }

        return 0;
    }
}
