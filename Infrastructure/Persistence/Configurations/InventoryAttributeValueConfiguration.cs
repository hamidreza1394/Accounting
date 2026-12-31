using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryAttributeValueConfiguration : IEntityTypeConfiguration<Domain.InventoryAttributeValue>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryAttributeValue> builder)
	{
		builder.ToTable("InventoryAttributeValues", table => table.HasTrigger("TR_InventoryAttributeValues_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(100).IsRequired();
		builder.Property(x => x.Code).HasMaxLength(20).IsUnicode(false).IsRequired();
		builder.Property(x => x.LatinTitle).HasMaxLength(100).IsRequired();
		builder.Property(x => x.ExternalCode).HasMaxLength(50).IsRequired();
		builder.Property(x => x.Note).HasMaxLength(1000).IsRequired();
	}
}
