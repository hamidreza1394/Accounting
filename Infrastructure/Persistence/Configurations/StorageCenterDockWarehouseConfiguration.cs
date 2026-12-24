using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterDockWarehouseConfiguration : IEntityTypeConfiguration<Domain.StorageCenterDockWarehouse>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenterDockWarehouse> builder)
	{
		builder.ToTable("StorageCenterDockWarehouses");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.HasIndex(x => new { x.DockId, x.WarehouseId }).IsUnique();
		builder.HasOne<Domain.Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
