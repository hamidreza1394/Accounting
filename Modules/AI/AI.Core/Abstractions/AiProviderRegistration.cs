namespace Faranou.Modules.AI.Core.Abstractions;

/// <summary>
/// Metadata of a registered provider. <see cref="ProviderId"/> is the stable selection key;
/// <see cref="ModelId"/> comes from configuration and is never hard-coded in the core.
/// </summary>
public sealed record AiProviderRegistration(
    string ProviderId,
    string ModelId,
    AiProviderCapabilities Capabilities,
    int Priority = 0,
    bool Enabled = true);
