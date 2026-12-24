using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehouseItemConfiguration : IEntityTypeConfiguration<Domain.WarehouseItem>
{
	public void Configure(EntityTypeBuilder<Domain.WarehouseItem> builder)
	{
		builder.ToTable("WarehouseItems");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Location).HasMaxLength(100).IsRequired();
		builder.Property(x => x.MinQuantity).HasColumnType("decimal(18,3)");
		builder.Property(x => x.MaxQuantity).HasColumnType("decimal(18,3)");
		builder.HasIndex(x => new { x.WarehouseId, x.ProductId }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.ProductId });
		builder.HasOne<Domain.Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
