using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterDockWarehousePeriodLinkConfiguration : IEntityTypeConfiguration<Domain.StorageCenterDockWarehousePeriodLink>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenterDockWarehousePeriodLink> builder)
	{
		builder.ToTable("StorageCenterDockWarehousePeriodLinks", table => table.HasTrigger("TR_StorageCenterDockWarehousePeriodLinks_Guard"));
		builder.HasKey(x => x.Id);
		builder.HasIndex(x => new { x.FiscalPeriodId, x.DockId, x.WarehouseId }).IsUnique();
		builder.HasOne<Domain.StorageCenterDockPeriodSettings>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.DockId })
			.HasPrincipalKey(x => new { x.FiscalPeriodId, x.DockId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.WarehouseCenterPeriodAssignment>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.StorageCenterId, x.WarehouseId })
			.HasPrincipalKey(x => new { x.FiscalPeriodId, x.StorageCenterId, x.WarehouseId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
