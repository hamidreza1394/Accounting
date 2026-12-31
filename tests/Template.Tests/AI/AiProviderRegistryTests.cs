using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Configuration;
using Faranou.Modules.AI.Core.Errors;
using Faranou.Modules.AI.Core.Registry;
using Xunit;

namespace Template.Tests.AI;

public sealed class AiProviderRegistryTests
{
	[Fact]
	public void Registry_resolves_the_highest_priority_model_of_a_provider()
	{
		var registry = new AiProviderRegistry();
		var low = new FakeAiProvider(modelId: "model-low");
		var high = new FakeAiProvider(modelId: "model-high");
		registry.Register(new AiProviderRegistration("fake", "model-low", low.Capabilities, Priority: 1), low);
		registry.Register(new AiProviderRegistration("fake", "model-high", high.Capabilities, Priority: 2), high);
		var resolver = new AiProviderResolver(registry, new AiCoreOptions());

		var resolved = resolver.Resolve(new AiProviderResolutionQuery("fake", RequiredCapabilities: AiProviderCapabilities.Chat));

		Assert.Same(high, resolved.Provider);
		Assert.Equal("model-high", resolved.Registration.ModelId);
	}

	[Fact]
	public void Duplicate_provider_model_pair_is_rejected()
	{
		var registry = new AiProviderRegistry();
		var provider = new FakeAiProvider();
		registry.Register(new AiProviderRegistration("fake", "fake-model", provider.Capabilities), provider);

		Assert.Throws<AiProviderRegistrationConflictException>(() =>
			registry.Register(new AiProviderRegistration("fake", "fake-model", provider.Capabilities), provider));
	}

	[Fact]
	public void Registration_cannot_inflate_provider_capabilities()
	{
		var registry = new AiProviderRegistry();
		var provider = new FakeAiProvider(capabilities: AiProviderCapabilities.Chat);

		Assert.Throws<AiProviderRegistrationInvalidException>(() => registry.Register(
			new AiProviderRegistration("fake", "fake-model", AiProviderCapabilities.Chat | AiProviderCapabilities.ToolCalling),
			provider));
	}

	[Fact]
	public void Disabled_provider_is_not_resolved()
	{
		var registry = new AiProviderRegistry();
		var provider = new FakeAiProvider();
		registry.Register(new AiProviderRegistration("fake", "fake-model", provider.Capabilities, Enabled: false), provider);
		var resolver = new AiProviderResolver(registry, new AiCoreOptions());

		Assert.Throws<AiProviderNotFoundException>(() => resolver.Resolve(new AiProviderResolutionQuery("fake")));
	}

	[Fact]
	public void Unsupported_capability_has_a_stable_typed_error()
	{
		var registry = new AiProviderRegistry();
		var provider = new FakeAiProvider(capabilities: AiProviderCapabilities.Chat);
		registry.Register(new AiProviderRegistration("fake", "fake-model", provider.Capabilities), provider);
		var resolver = new AiProviderResolver(registry, new AiCoreOptions());

		var error = Assert.Throws<AiProviderCapabilityUnsupportedException>(() => resolver.Resolve(
			new AiProviderResolutionQuery("fake", RequiredCapabilities: AiProviderCapabilities.ToolCalling)));

		Assert.Equal(AiErrorCodes.ProviderCapabilityUnsupported, error.ErrorCode);
	}

	[Fact]
	public void Empty_registry_fails_closed()
	{
		var resolver = new AiProviderResolver(new AiProviderRegistry(), new AiCoreOptions());

		Assert.Throws<AiProviderNotConfiguredException>(() => resolver.Resolve(new AiProviderResolutionQuery()));
	}
}
