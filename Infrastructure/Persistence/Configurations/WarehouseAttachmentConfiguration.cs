using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehouseAttachmentConfiguration : IEntityTypeConfiguration<Domain.WarehouseAttachment>
{
	public void Configure(EntityTypeBuilder<Domain.WarehouseAttachment> builder)
	{
		builder.ToTable("WarehouseAttachments");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.FileName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Content).IsRequired();
		builder.HasOne<Domain.Warehouse>().WithMany().HasForeignKey(x => x.WarehouseId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
