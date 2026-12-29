using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehousePeriodSettingsConfiguration : IEntityTypeConfiguration<Domain.WarehousePeriodSettings>
{
	public void Configure(EntityTypeBuilder<Domain.WarehousePeriodSettings> builder)
	{
		builder.ToTable("WarehousePeriodSettings", table => table.HasTrigger("TR_WarehousePeriodSettings_Guard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Code).HasMaxLength(6).IsUnicode(false).IsRequired();
		builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
		builder.Property(x => x.NormalizedName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.StatusReason).HasMaxLength(500).IsRequired();
		builder.Property(x => x.CustomTypeTitle).HasMaxLength(100).IsRequired();
		builder.Property(x => x.TafsiliCode).HasMaxLength(20).IsUnicode(false).IsRequired();
		builder.Property(x => x.TafsiliTitle).HasMaxLength(200).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasAlternateKey(x => new { x.FiscalPeriodId, x.WarehouseId });
		builder.HasIndex(x => new { x.FiscalPeriodId, x.Code }).IsUnique().HasFilter("[IsRemoved] = 0");
		builder.HasIndex(x => new { x.FiscalPeriodId, x.NormalizedName }).IsUnique().HasFilter("[IsRemoved] = 0");
		builder.HasOne<Domain.Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.InventoryWarehouseType>().WithMany().HasForeignKey(x => x.CustomTypeId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
