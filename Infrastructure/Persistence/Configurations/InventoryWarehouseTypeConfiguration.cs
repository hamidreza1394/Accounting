using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryWarehouseTypeConfiguration : IEntityTypeConfiguration<Domain.InventoryWarehouseType>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryWarehouseType> builder)
	{
		builder.ToTable("InventoryWarehouseTypes");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
		builder.Property(x => x.NormalizedName).HasMaxLength(100).IsRequired();
		builder.HasIndex(x => new { x.CompanyId, x.NormalizedName }).IsUnique();
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
