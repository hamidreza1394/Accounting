using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehouseMessageConfiguration : IEntityTypeConfiguration<Domain.WarehouseMessage>
{
	public void Configure(EntityTypeBuilder<Domain.WarehouseMessage> builder)
	{
		builder.ToTable("WarehouseMessages");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Text).HasMaxLength(1000).IsRequired();
		builder.HasOne<Domain.Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
