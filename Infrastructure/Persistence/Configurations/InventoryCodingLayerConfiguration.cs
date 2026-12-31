using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryCodingLayerConfiguration : IEntityTypeConfiguration<Domain.InventoryCodingLayer>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryCodingLayer> builder)
	{
		builder.ToTable("InventoryCodingLayers", table => table.HasTrigger("TR_InventoryCodingLayers_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(100).IsRequired();
	}
}
