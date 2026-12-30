using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehouseCenterPeriodAssignmentConfiguration : IEntityTypeConfiguration<Domain.WarehouseCenterPeriodAssignment>
{
	public void Configure(EntityTypeBuilder<Domain.WarehouseCenterPeriodAssignment> builder)
	{
		builder.ToTable("WarehouseCenterPeriodAssignments", table => table.HasTrigger("TR_WarehouseCenterPeriodAssignments_Guard"));
		builder.HasKey(x => x.Id);
		builder.HasAlternateKey(x => new { x.FiscalPeriodId, x.StorageCenterId, x.WarehouseId });
		builder.HasIndex(x => new { x.FiscalPeriodId, x.WarehouseId }).IsUnique();
		builder.HasOne<Domain.WarehousePeriodSettings>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.WarehouseId })
			.HasPrincipalKey(x => new { x.FiscalPeriodId, x.WarehouseId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.StorageCenterPeriodSettings>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.StorageCenterId })
			.HasPrincipalKey(x => new { x.FiscalPeriodId, x.StorageCenterId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
