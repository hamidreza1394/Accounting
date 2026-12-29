using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterDockPeriodSettingsConfiguration : IEntityTypeConfiguration<Domain.StorageCenterDockPeriodSettings>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenterDockPeriodSettings> builder)
	{
		builder.ToTable("StorageCenterDockPeriodSettings", table => table.HasTrigger("TR_StorageCenterDockPeriodSettings_Guard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		// A key, so that the warehouse links of a year can hang on the dock of that year.
		builder.HasAlternateKey(x => new { x.FiscalPeriodId, x.DockId });
		builder.HasIndex(x => new { x.FiscalPeriodId, x.StorageCenterId }).IsUnique().HasFilter("[IsDefault] = 1 AND [IsRemoved] = 0");
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.StorageCenterDock>().WithMany().HasForeignKey(x => x.DockId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.StorageCenterPeriodSettings>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.StorageCenterId })
			.HasPrincipalKey(x => new { x.FiscalPeriodId, x.StorageCenterId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
