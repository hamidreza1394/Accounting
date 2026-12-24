using Faranou.Licensing.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Infrastructure.Licensing;

/// <summary>
/// DI registration for the shared customer runtime license evaluator.
/// Keeps Program.cs free of detailed registration noise while ensuring the
/// revocation-aware path is the only exposed runtime evaluation entry point.
/// </summary>
public static class CustomerLicenseRuntimeServiceCollectionExtensions
{
    public static IServiceCollection AddCustomerLicenseRuntimeEvaluator(
        this IServiceCollection services,
        IConfiguration? configuration = null)
    {
        // Shared runtime entry point: always re-validates the stored envelope through the
        // revocation-aware ICustomerLicenseEnvelopeValidator. No path may trust the DB row alone.
        services.AddScoped<ICustomerLicenseRuntimeEvaluator, CustomerLicenseRuntimeEvaluator>();

        // Payload v3 (Subject entitlement) switch: OFF by default. Without configuration the option keeps
        // its default (disabled), which keeps every v3 envelope rejected fail-closed.
        var optionsBuilder = services.AddOptions<SubjectEntitlementEnforcementOptions>();
        if (configuration is not null)
            optionsBuilder.Bind(configuration.GetSection(SubjectEntitlementEnforcementOptions.SectionName));

        // The envelope validator is built with ActivatorUtilities, which resolves this policy. The expected
        // deployment model comes only from host configuration (Licensing:DeploymentMode), never from the payload.
        // When host configuration is supplied, an absent Licensing:DeploymentMode is NOT treated as the implicit
        // Dedicated default: the expected model stays null and every v3 envelope fails closed with
        // deployment_model_mismatch until the deployment mode is configured explicitly.
        var deploymentModeConfigured = configuration is null ||
            !string.IsNullOrWhiteSpace(configuration[LicenseRuntimeGateOptions.DeploymentModeSectionName]);
        // Enabling v3 is validated at startup (gate enabled + explicit valid DeploymentMode), see the validator.
        optionsBuilder.ValidateOnStart();
        services.AddSingleton<IValidateOptions<SubjectEntitlementEnforcementOptions>>(serviceProvider =>
            new SubjectEntitlementEnforcementOptionsValidator(
                serviceProvider.GetRequiredService<IOptions<LicenseRuntimeGateOptions>>(),
                !string.IsNullOrWhiteSpace(configuration?[LicenseRuntimeGateOptions.DeploymentModeSectionName])));
        services.AddScoped(serviceProvider => new SubjectEntitlementEnforcementPolicy(
            SubjectEntitlementEnforcementOptions.IsEnabled(
                serviceProvider.GetService<IOptions<SubjectEntitlementEnforcementOptions>>()),
            deploymentModeConfigured
                ? serviceProvider.GetService<IOptions<LicenseRuntimeGateOptions>>()?.Value.NormalisedDeploymentMode
                : null)
        {
            HostDeploymentModel =
                serviceProvider.GetService<IOptions<LicenseRuntimeGateOptions>>()?.Value.NormalisedDeploymentMode
        });
        return services;
    }
}
