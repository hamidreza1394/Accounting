using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryAttributeTreeLevelConfiguration : IEntityTypeConfiguration<Domain.InventoryAttributeTreeLevel>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryAttributeTreeLevel> builder)
	{
		builder.ToTable("InventoryAttributeTreeLevels", table => table.HasTrigger("TR_InventoryAttributeTreeLevels_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(100).IsRequired();
	}
}
