using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehouseItemPeriodSettingsConfiguration : IEntityTypeConfiguration<Domain.WarehouseItemPeriodSettings>
{
	public void Configure(EntityTypeBuilder<Domain.WarehouseItemPeriodSettings> builder)
	{
		builder.ToTable("WarehouseItemPeriodSettings", table => table.HasTrigger("TR_WarehouseItemPeriodSettings_Guard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Location).HasMaxLength(100).IsRequired();
		builder.Property(x => x.MinQuantity).HasColumnType("decimal(18,3)");
		builder.Property(x => x.MaxQuantity).HasColumnType("decimal(18,3)");
		builder.HasIndex(x => new { x.FiscalPeriodId, x.WarehouseId, x.ProductId }).IsUnique();
		builder.HasOne<Domain.WarehousePeriodSettings>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.WarehouseId })
			.HasPrincipalKey(x => new { x.FiscalPeriodId, x.WarehouseId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
