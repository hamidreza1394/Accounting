using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryGoodsItemConfiguration : IEntityTypeConfiguration<Domain.InventoryGoodsItem>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryGoodsItem> builder)
	{
		builder.ToTable("InventoryGoodsItems", table => table.HasTrigger("TR_InventoryGoodsItems_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Serial).HasMaxLength(10).IsRequired();
		builder.Property(x => x.SerialKey).HasMaxLength(32).IsRequired();
		builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
		builder.Property(x => x.NormalizedTitle).HasMaxLength(200).IsRequired();
		builder.Property(x => x.LatinTitle).HasMaxLength(200).IsRequired();
		builder.Property(x => x.ExternalCode).HasMaxLength(40).IsRequired();
		builder.Property(x => x.TechnicalNumber).HasMaxLength(50).IsRequired();
		builder.Property(x => x.TaxTitle).HasMaxLength(300).IsRequired();
		builder.Property(x => x.TechnicalSpec).HasMaxLength(500).IsRequired();
		builder.Property(x => x.OtherSpec).HasMaxLength(500).IsRequired();
		builder.Property(x => x.Length).HasColumnType("decimal(18,4)");
		builder.Property(x => x.Width).HasColumnType("decimal(18,4)");
		builder.Property(x => x.Height).HasColumnType("decimal(18,4)");
		builder.Property(x => x.Weight).HasColumnType("decimal(18,4)");
		builder.Property(x => x.Extra1).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Extra2).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Description).HasMaxLength(2000).IsRequired();
		builder.Property(x => x.Variants).IsRequired();
		builder.Property(x => x.Stock).IsRequired();
		builder.Property(x => x.StatusReason).HasMaxLength(500).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.StableKey }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.GroupKey, x.SerialKey }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.NormalizedTitle });
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		// Composite, so an item can never point at another company's fiscal period.
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
