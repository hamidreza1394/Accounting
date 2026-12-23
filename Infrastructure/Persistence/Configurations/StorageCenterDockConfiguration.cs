using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterDockConfiguration : IEntityTypeConfiguration<Domain.StorageCenterDock>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenterDock> builder)
	{
		builder.ToTable("StorageCenterDocks");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
		builder.HasMany(x => x.Warehouses).WithOne(x => x.Dock)
			.HasForeignKey(x => x.DockId)
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
