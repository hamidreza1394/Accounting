using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryRegionConfiguration : IEntityTypeConfiguration<Domain.InventoryRegion>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryRegion> builder)
	{
		builder.ToTable("InventoryRegions");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
		builder.Property(x => x.Code).HasMaxLength(20).IsRequired();
		builder.Property(x => x.SecondName).HasMaxLength(100).IsRequired();
		builder.Property(x => x.Abbreviation).HasMaxLength(20).IsRequired();
		builder.Property(x => x.PhonePrefix).HasMaxLength(10).IsRequired();
		builder.Property(x => x.AssetCode).HasMaxLength(50).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.ParentId });
		builder.HasAlternateKey(x => new { x.Id, x.CompanyId });
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.InventoryRegion>().WithMany()
			.HasForeignKey(x => new { x.ParentId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
