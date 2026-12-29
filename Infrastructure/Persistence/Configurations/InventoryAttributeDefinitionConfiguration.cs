using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryAttributeDefinitionConfiguration : IEntityTypeConfiguration<Domain.InventoryAttributeDefinition>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryAttributeDefinition> builder)
	{
		builder.ToTable("InventoryItemAttributes", table => table.HasTrigger("TR_InventoryItemAttributes_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(100).IsRequired();
		builder.HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.Id });
		builder.HasMany(x => x.Values).WithOne(x => x.Definition)
			.HasForeignKey(x => new { x.TenantId, x.CompanyId, x.AttributeId })
			.HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.Id })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasMany(x => x.Levels).WithOne(x => x.Definition)
			.HasForeignKey(x => new { x.TenantId, x.CompanyId, x.AttributeId })
			.HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.Id })
			.OnDelete(DeleteBehavior.Cascade);
	}
}
