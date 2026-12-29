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
		// Kept: the composite index of the file key would otherwise replace this existing index.
		builder.HasIndex(x => x.TenantId);
		builder.HasOne<Domain.StoredFile>().WithMany()
			.HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoredFileId })
			.HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.Id })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
