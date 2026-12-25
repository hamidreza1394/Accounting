using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterAttachmentConfiguration : IEntityTypeConfiguration<Domain.StorageCenterAttachment>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenterAttachment> builder)
	{
		builder.ToTable("StorageCenterAttachments");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.FileName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Content).IsRequired();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
