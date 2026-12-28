using System.Runtime.CompilerServices;

namespace Template.Tests;

/// <summary>Every test host keeps uploaded files in a temporary folder, never in the machine's data folder.</summary>
internal static class TestFileStorageDefaults
{
	[ModuleInitializer]
	internal static void Set() => Environment.SetEnvironmentVariable(
		"FileStorage__RootPath",
		Path.Combine(Path.GetTempPath(), "faranou-test-files", Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture)));
}
