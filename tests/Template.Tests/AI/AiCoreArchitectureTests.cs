using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace Template.Tests.AI;

public sealed class AiCoreArchitectureTests
{
	[Fact]
	public void AI_core_has_no_project_or_package_dependencies()
	{
		var document = XDocument.Load(CoreProjectPath());
		var references = document.Descendants().Where(element =>
			element.Name.LocalName is "ProjectReference" or "PackageReference").ToList();

		Assert.Empty(references);
	}

	[Fact]
	public void Server_to_core_direction_is_preserved()
	{
		var coreReferences = ReadReferences(CoreProjectPath());
		var serverReferences = ReadReferences(Path.Combine(RepositoryRoot(), "Server", "Server.csproj"));

		Assert.DoesNotContain(coreReferences, reference => reference.Contains("Server", StringComparison.OrdinalIgnoreCase));
		Assert.Contains(serverReferences, reference => reference.EndsWith("AI.Core.csproj", StringComparison.OrdinalIgnoreCase));
		Assert.DoesNotContain(coreReferences, reference => reference.Contains("EntityFramework", StringComparison.OrdinalIgnoreCase));
	}

	[Fact]
	public void Core_source_has_no_server_ef_or_vendor_sdk_using_directives()
	{
		var forbidden = new[]
		{
			"Server.", "Microsoft.EntityFrameworkCore", "Faranou.Domain", "Faranou.Modules.Trade",
			"OpenAI.", "Azure.AI.", "Anthropic.",
		};
		foreach (var source in Directory.EnumerateFiles(
			Path.Combine(RepositoryRoot(), "Modules", "AI", "AI.Core"), "*.cs", SearchOption.AllDirectories)
			.Where(path => !IsGenerated(path)))
		{
			var text = File.ReadAllText(source);
			foreach (Match match in Regex.Matches(text, @"(?m)^\s*using\s+([^;]+);"))
			{
				var imported = match.Groups[1].Value.Trim();
				Assert.DoesNotContain(forbidden, prefix => imported.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
			}
		}
	}

	[Fact]
	public void Publish_allowlist_contains_the_new_core_assembly()
	{
		var allowlist = File.ReadAllLines(Path.Combine(RepositoryRoot(), "scripts", "lib", "publish-assembly-allowlist.txt"));

		Assert.Contains("root: AI.Core.dll", allowlist);
		Assert.Contains("root: AI.Core.pdb", allowlist);
	}

	private static bool IsGenerated(string path) =>
		path.Replace('\\', '/').Split('/').Any(segment => segment is "bin" or "obj");

	private static IReadOnlyList<string> ReadReferences(string projectPath)
	{
		var document = XDocument.Load(projectPath);
		return document.Descendants()
			.Where(element => element.Name.LocalName == "ProjectReference")
			.Select(element => element.Attribute("Include")?.Value ?? string.Empty)
			.ToList();
	}

	private static string CoreProjectPath() =>
		Path.Combine(RepositoryRoot(), "Modules", "AI", "AI.Core", "AI.Core.csproj");

	private static string RepositoryRoot()
	{
		DirectoryInfo? start = new DirectoryInfo(AppContext.BaseDirectory);
		while (start is not null)
		{
			if (File.Exists(Path.Combine(start.FullName, "Template.sln")) &&
				File.Exists(Path.Combine(start.FullName, "Server", "Server.csproj")))
			{
				return start.FullName;
			}
			start = start.Parent;
		}
		throw new DirectoryNotFoundException("Repository root was not found.");
	}
}
