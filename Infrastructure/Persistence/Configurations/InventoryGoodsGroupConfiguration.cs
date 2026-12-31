using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryGoodsGroupConfiguration : IEntityTypeConfiguration<Domain.InventoryGoodsGroup>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryGoodsGroup> builder)
	{
		builder.ToTable("InventoryGoodsGroups", table => table.HasTrigger("TR_InventoryGoodsGroups_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Code).HasMaxLength(6).IsRequired();
		builder.Property(x => x.CodeKey).HasMaxLength(32).IsRequired();
		builder.Property(x => x.Title).HasMaxLength(100).IsRequired();
		builder.Property(x => x.NormalizedTitle).HasMaxLength(100).IsRequired();
		builder.Property(x => x.LatinTitle).HasMaxLength(100).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.StableKey }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.ParentKey, x.CodeKey }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.ParentKey, x.NormalizedTitle }).IsUnique();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		// Composite, so a group can never point at another company's fiscal period.
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
