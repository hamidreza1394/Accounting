using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryGoodsFileConfiguration : IEntityTypeConfiguration<Domain.InventoryGoodsFile>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryGoodsFile> builder)
	{
		builder.ToTable("InventoryGoodsFiles");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.CombinationKey).HasMaxLength(400).IsRequired();
		builder.Property(x => x.FileName).HasMaxLength(200).IsRequired();
		builder.HasIndex(x => new { x.CompanyId, x.GoodsKey });
		builder.HasIndex(x => x.TenantId);
		builder.HasOne<Domain.StoredFile>().WithMany()
			.HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoredFileId })
			.HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.Id })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
