using System.Runtime.CompilerServices;

namespace Faranou.Vendor.Host.Tests;

/// <summary>
/// D-129: the schema-update guard answers data APIs with 503 whenever the database behind a host is not a
/// migrated Vendor database. Most host tests exercise authorization, routing or logging against a database that
/// is deliberately empty or not migrated, so by default they run with the guard off. The guard itself has its own
/// dedicated tests (<see cref="VendorSchemaUpdateTests"/>, <see cref="VendorSchemaGuardHostWiringTests"/>), which
/// choose their mode explicitly and never rely on this default.
/// </summary>
internal static class VendorTestHostDefaults
{
#pragma warning disable CA2255 // The test assembly needs one process-wide default before any host is built.
    [ModuleInitializer]
    internal static void DefaultSchemaUpdateModeToOff() =>
        Environment.SetEnvironmentVariable("FARANO_VENDOR_SchemaUpdate__Mode", "Off");
#pragma warning restore CA2255
}
