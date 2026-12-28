using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryCodingSettingsConfiguration : IEntityTypeConfiguration<Domain.InventoryCodingSettings>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryCodingSettings> builder)
	{
		builder.ToTable("InventoryCodingSettings", table => table.HasTrigger("TR_InventoryCodingSettings_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Separator).HasMaxLength(1).IsUnicode(false).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId }).IsUnique();
		builder.HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.Id });
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
		// Composite, so settings can never point at another company's fiscal period.
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasMany(x => x.Layers).WithOne(x => x.Settings)
			.HasForeignKey(x => new { x.TenantId, x.CompanyId, x.SettingsId })
			.HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.Id })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasMany(x => x.Attributes).WithOne(x => x.Settings)
			.HasForeignKey(x => new { x.TenantId, x.CompanyId, x.SettingsId })
			.HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.Id })
			.OnDelete(DeleteBehavior.Cascade);
	}
}
