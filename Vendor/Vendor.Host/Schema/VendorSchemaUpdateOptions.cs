using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Faranou.Vendor.Host.Schema;

/// <summary>How the Vendor host reacts when the database is behind the compiled EF Core model.</summary>
public enum VendorSchemaUpdateMode
{
    /// <summary>Never applies migrations and never blocks requests (used by tests and read-only hosts).</summary>
    Off,

    /// <summary>Reports pending migrations and applies them only after an authorised administrator confirms.</summary>
    Confirm,

    /// <summary>Applies pending migrations automatically at startup, before the host accepts requests.</summary>
    Auto,
}

/// <summary>Resolved schema-update policy. The mode never comes from a request.</summary>
public sealed record VendorSchemaUpdateOptions(VendorSchemaUpdateMode Mode)
{
    public const string ModeKey = "SchemaUpdate:Mode";

    /// <summary>
    /// Optional connection string with DDL rights (ALTER/CREATE). The runtime login is deliberately
    /// least-privilege, so a separate migration login is the supported way to apply migrations.
    /// </summary>
    public const string MigrationConnectionKey = "ConnectionStrings:VendorMigrationDb";

    /// <summary>
    /// Default: Development, Production and Staging apply safe pending migrations automatically (owner
    /// decisions 2026-12-02 and 2026-12-05), every other environment (for example Testing) does nothing.
    /// <see cref="VendorSchemaUpdateMode.Confirm"/> is opt-in: sign-in itself depends on the schema, so it
    /// cannot be a default that waits for an administrator who may not be able to sign in.
    /// </summary>
    public static VendorSchemaUpdateOptions Resolve(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var configured = configuration[ModeKey];
        if (!string.IsNullOrWhiteSpace(configured))
        {
            if (!Enum.TryParse<VendorSchemaUpdateMode>(configured.Trim(), ignoreCase: true, out var parsed) ||
                !Enum.IsDefined(parsed))
            {
                // Fail closed: a typo must not silently turn automatic updates on or off.
                throw new InvalidOperationException(
                    "مقدار SchemaUpdate:Mode نامعتبر است؛ فقط Off، Confirm یا Auto مجاز است.");
            }

            return new VendorSchemaUpdateOptions(parsed);
        }

        if (environment.IsDevelopment() || environment.IsProduction() || environment.IsStaging())
            return new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Auto);
        return new VendorSchemaUpdateOptions(VendorSchemaUpdateMode.Off);
    }
}
