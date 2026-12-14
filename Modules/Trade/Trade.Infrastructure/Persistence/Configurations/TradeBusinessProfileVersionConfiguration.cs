using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Configurations;

internal sealed class TradeBusinessProfileVersionConfiguration : IEntityTypeConfiguration<TradeBusinessProfileVersionRow>
{
    public void Configure(EntityTypeBuilder<TradeBusinessProfileVersionRow> builder)
    {
        builder.ToTable("TradeBusinessProfileVersions", "trade", table =>
        {
            table.HasCheckConstraint(
                "CK_TradeBusinessProfileVersions_ProfileVersion_Positive", "[ProfileVersion] >= 1");
            table.HasCheckConstraint(
                "CK_TradeBusinessProfileVersions_Caps_Positive",
                "[MaxItemsPerCase] >= 1 AND [MaxItemsPerProforma] >= 1 AND " +
                "[MaxCurrentProformasPerCase] >= 1 AND [MaxCurrentOrderRegistrationsPerCase] >= 1");
        });

        builder.HasKey(version => version.Id);
        builder.HasAlternateKey(version => new { version.TenantId, version.CompanyId, version.Id });

        builder.Property(version => version.TenantId).IsRequired();
        builder.Property(version => version.CompanyId).IsRequired();
        builder.Property(version => version.CreatedAtUtc).HasColumnType("datetime2").IsRequired();
        builder.Property(version => version.RowVersion).IsRowVersion();

        // One row per published version; a concurrent publish of the same number loses here.
        builder.HasIndex(version => new { version.TenantId, version.CompanyId, version.ProfileVersion })
            .IsUnique()
            .HasDatabaseName("UX_TradeBusinessProfileVersions_Tenant_Company_Version");

        builder.HasMany(version => version.AllowedIncoterms)
            .WithOne()
            .HasForeignKey(incoterm => new { incoterm.TenantId, incoterm.CompanyId, incoterm.ProfileVersionId })
            .HasPrincipalKey(version => new { version.TenantId, version.CompanyId, version.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(version => version.AllowedIncoterms).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class TradeBusinessProfileIncotermConfiguration : IEntityTypeConfiguration<TradeBusinessProfileIncotermRow>
{
    public void Configure(EntityTypeBuilder<TradeBusinessProfileIncotermRow> builder)
    {
        builder.ToTable("TradeBusinessProfileIncoterms", "trade", table =>
        {
            // Canonical catalog codes are upper-case ASCII three-letter rules (ICC Incoterms 2020).
            table.HasCheckConstraint(
                "CK_TradeBusinessProfileIncoterms_Code_Canonical",
                "LEN([Code]) >= 1 AND [Code] COLLATE Latin1_General_BIN NOT LIKE '%[^A-Z]%'");
        });

        builder.HasKey(incoterm => incoterm.Id);

        builder.Property(incoterm => incoterm.TenantId).IsRequired();
        builder.Property(incoterm => incoterm.CompanyId).IsRequired();
        builder.Property(incoterm => incoterm.Code).HasMaxLength(3).IsUnicode(false).IsRequired();

        builder.HasIndex(incoterm => new { incoterm.TenantId, incoterm.CompanyId, incoterm.ProfileVersionId, incoterm.Code })
            .IsUnique()
            .HasDatabaseName("UX_TradeBusinessProfileIncoterms_Tenant_Company_Profile_Code");
    }
}
