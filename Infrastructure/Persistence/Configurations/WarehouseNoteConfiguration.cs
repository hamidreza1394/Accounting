using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehouseNoteConfiguration : IEntityTypeConfiguration<Domain.WarehouseNote>
{
	public void Configure(EntityTypeBuilder<Domain.WarehouseNote> builder)
	{
		builder.ToTable("WarehouseNotes");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Text).HasMaxLength(2000).IsRequired();
		builder.HasOne<Domain.Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
