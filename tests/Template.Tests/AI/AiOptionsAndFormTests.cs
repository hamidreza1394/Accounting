using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Host;
using Xunit;

namespace Template.Tests.AI;

public sealed class AiOptionsAndFormTests
{
	[Fact]
	public void Secure_options_accept_a_credential_reference_without_a_secret_value()
	{
		var options = ValidOptions();

		Assert.Empty(AiOptionsValidator.Validate(options));
		Assert.DoesNotContain("provider.example", options.Providers[0].ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain("test-reference", options.Providers[0].ToString(), StringComparison.Ordinal);
		Assert.DoesNotContain("api.example", options.ExternalApiConnections[0].ToString(), StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("http://api.example/v1")]
	[InlineData("https://127.0.0.1/v1")]
	[InlineData("https://10.0.0.1/v1")]
	[InlineData("https://169.254.169.254/v1")]
	[InlineData("https://[::1]/v1")]
	[InlineData("https://[::ffff:127.0.0.1]/v1")]
	[InlineData("https://[::127.0.0.1]/v1")]
	[InlineData("https://[fc00::1]/v1")]
	[InlineData("https://[fe80::1]/v1")]
	[InlineData("https://localhost/v1")]
	[InlineData("https://user:password@api.example/v1")]
	[InlineData("https://api.example/v1?api_key=not-allowed")]
	public void External_endpoints_reject_open_http_private_networks_and_embedded_secrets(string endpoint)
	{
		var valid = AiEndpointValidator.TryValidateExternalEndpoint(endpoint, out _);

		Assert.False(valid);
	}

	[Fact]
	public async Task Form_context_is_versioned_typed_and_read_only_from_the_host()
	{
		var host = new FakeHostConnector
		{
			FormContext = new AiFormContext(
				"form-test", "1.0",
				[new AiFieldDefinition("title", "Title", AiFieldType.String, true)],
				new Dictionary<string, JsonElement> { ["title"] = AiTestData.Json("\"Draft\"") },
				IsReadOnly: true),
		};

		var context = await HostConnectorGuard.ResolveFormContextAsync(host, "form-test", "1.0", CancellationToken.None);

		Assert.Equal("form-test", context.FormId);
		Assert.Equal("1.0", context.FormVersion);
		Assert.True(context.IsReadOnly);
		Assert.Equal("Draft", context.CurrentValues["title"].GetString());
	}

	[Fact]
	public async Task Form_guard_rejects_unknown_values_and_version_mismatch()
	{
		var host = new FakeHostConnector
		{
			FormContext = new AiFormContext(
				"form-test", "1.0",
				[new AiFieldDefinition("title", "Title", AiFieldType.String, true)],
				new Dictionary<string, JsonElement> { ["companyId"] = AiTestData.Json("\"other\"") },
				IsReadOnly: false),
		};

		await Assert.ThrowsAsync<AiHostContextUnavailableException>(() =>
			HostConnectorGuard.ResolveFormContextAsync(host, "form-test", "1.0", CancellationToken.None));

		host.FormContext = host.FormContext! with { CurrentValues = new Dictionary<string, JsonElement>() };
		await Assert.ThrowsAsync<AiHostContextUnavailableException>(() =>
			HostConnectorGuard.ResolveFormContextAsync(host, "form-test", "2.0", CancellationToken.None));
	}

	private static AiCoreOptions ValidOptions() => new()
	{
		Providers =
		[
			new AiProviderOptions
			{
				ProviderId = "fake",
				ModelId = "fake-model",
				BaseUrl = "https://provider.example/v1",
				CredentialReference = "test-reference",
			},
		],
		ExternalApiConnections =
		[
			new AiExternalApiConnectionOptions
			{
				ConnectionId = "external-test",
				BaseUrl = "https://api.example/v1",
				ApiVersion = "v1",
				AllowedOperations = ["read"],
				CredentialReference = "test-reference",
			},
		],
		DefaultProviderId = "fake",
		DefaultModelId = "fake-model",
	};
}
