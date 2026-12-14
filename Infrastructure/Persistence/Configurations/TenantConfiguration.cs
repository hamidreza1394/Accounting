using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class TenantConfiguration : IEntityTypeConfiguration<Domain.Tenant>
{
    public void Configure(EntityTypeBuilder<Domain.Tenant> builder)
    {
        builder.ToTable("Tenants");
        builder.HasKey(tenant => tenant.Id);

        builder.Property(tenant => tenant.Name)
            .HasMaxLength(200)
            .IsRequired();

        builder.Property(tenant => tenant.CustomerReference)
            .HasMaxLength(128)
            .IsUnicode(false);

        builder.Property(tenant => tenant.CanonicalHost)
            .HasMaxLength(253)
            .IsUnicode(false);

        builder.Property(tenant => tenant.CreatedAtUtc)
            .IsRequired();

        builder.Property(tenant => tenant.RowVersion)
            .IsRowVersion();

        builder.HasIndex(tenant => tenant.IsActive);

        builder.HasIndex(tenant => tenant.CustomerReference)
            .IsUnique()
            .HasFilter("[CustomerReference] IS NOT NULL");

        builder.HasIndex(tenant => tenant.CanonicalHost)
            .IsUnique()
            .HasFilter("[CanonicalHost] IS NOT NULL");
    }
}
