extern alias CustomerServer;

using Faranou.Vendor.Host.Authorization;
using Faranou.Vendor.Host.Signing;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// The Vendor provisioning resolver must understand a Vendor-signed payload v3 (Subject -> Company -> Module): the company
/// reference and the module subset are decided from the verified signed payload, never from the operator, and the existing
/// company-reference gate stays the only switch (it is passed in directly here; configuration can still never open it
/// because <c>VendorProvisioningCompanyReferenceGate.CustomerConsumerReady</c> is false).
/// </summary>
public sealed partial class VendorV3SubjectEntitlementTests
{
    private static VendorProvisioningLicenseResolver ProvisioningResolver(VendorWorld world, bool gateOpen) => new(
        world.Db,
        new LicenseSigningTrustStore(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Licensing:TrustedSigningKeys:" + ImportKid + ":PublicKeySubjectPublicKeyInfoBase64"] =
                Convert.ToBase64String(world.Keys.License.ExportSubjectPublicKeyInfo())
        }).Build()),
        TimeProvider.System,
        new VendorProvisioningCompanyReferenceGate(gateOpen));

    [Fact]
    public async Task ProvisioningResolver_V3License_ResolvesTheSignedCompanyAndModules_AndNeverMoreThanSigned()
    {
        await using var world = await OpenVendorWorldAsync();
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        var company = world.Material.CompanyReference;

        var ok = await ProvisioningResolver(world, gateOpen: true)
            .ResolveLatestAsync(world.License.Id, world.Customer, world.Installation, null, company, ct);
        Assert.True(ok.Succeeded, ok.ErrorCode);
        Assert.Equal(company, ok.CompanyReference);
        Assert.Equal(["finance"], ok.Subsystems!);
        Assert.Equal(world.Material.License.Payload.Sequence, ok.Sequence);

        var narrowed = await ProvisioningResolver(world, gateOpen: true)
            .ResolveLatestAsync(world.License.Id, world.Customer, world.Installation, ["finance"], company, ct);
        Assert.True(narrowed.Succeeded, narrowed.ErrorCode);

        foreach (var (label, subsystems, reference, expected) in new (string, string[]?, string?, string)[]
                 {
                     ("module never bought", ["sales"], company, "provisioning_subsystem_not_entitled"),
                     ("company the license does not allocate", null, "company-not-entitled", "provisioning_company_reference_not_entitled"),
                     ("no company selector", null, null, "provisioning_company_reference_required")
                 })
        {
            var refused = await ProvisioningResolver(world, gateOpen: true)
                .ResolveLatestAsync(world.License.Id, world.Customer, world.Installation, subsystems, reference, ct);
            Assert.False(refused.Succeeded, label);
            Assert.Equal(expected, refused.ErrorCode);
        }
    }

    [Fact]
    public async Task ProvisioningResolver_V3License_StaysRefused_WhileTheCompanyReferenceGateIsClosed()
    {
        await using var world = await OpenVendorWorldAsync();
        if (world is null) return;
        var ct = TestContext.Current.CancellationToken;
        Assert.False(VendorProvisioningCompanyReferenceGate.CustomerConsumerReady);

        var closed = await ProvisioningResolver(world, gateOpen: false).ResolveLatestAsync(
            world.License.Id, world.Customer, world.Installation, null, world.Material.CompanyReference, ct);
        Assert.False(closed.Succeeded);
        Assert.Equal("provisioning_company_reference_mapping_required", closed.ErrorCode);

        // Configuration alone cannot open it either: the code interlock is still false.
        var fromConfiguration = VendorProvisioningCompanyReferenceGate.FromConfiguration(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [VendorProvisioningCompanyReferenceGate.ConfigurationKey] = "true"
            }).Build());
        Assert.False(fromConfiguration.IsEnabled);
    }
}
