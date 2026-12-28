using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StoredFileConfiguration : IEntityTypeConfiguration<Domain.StoredFile>
{
	public void Configure(EntityTypeBuilder<Domain.StoredFile> builder)
	{
		builder.ToTable("StoredFiles");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.RelativePath).HasMaxLength(200).IsRequired();
		builder.Property(x => x.OriginalName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.ContentType).HasMaxLength(100).IsRequired();
		builder.Property(x => x.Sha256).HasMaxLength(64).IsUnicode(false).IsRequired();
		// The target of every attachment's composite foreign key: a row can only point at a file of its own tenant and company.
		builder.HasAlternateKey(x => new { x.TenantId, x.CompanyId, x.Id });
		builder.HasIndex(x => x.PurgeAfterUtc);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
