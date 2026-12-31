using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryGoodsLookupConfiguration : IEntityTypeConfiguration<Domain.InventoryGoodsLookup>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryGoodsLookup> builder)
	{
		builder.ToTable("InventoryGoodsLookups");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(100).IsRequired();
		builder.Property(x => x.NormalizedTitle).HasMaxLength(100).IsRequired();
		builder.Property(x => x.Definition).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.Kind, x.NormalizedTitle }).IsUnique();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
	}
}
