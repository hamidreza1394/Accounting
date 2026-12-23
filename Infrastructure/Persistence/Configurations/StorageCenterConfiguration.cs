using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterConfiguration : IEntityTypeConfiguration<Domain.StorageCenter>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenter> builder)
	{
		builder.ToTable("StorageCenters");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Code).HasMaxLength(6).IsUnicode(false).IsRequired();
		builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
		builder.Property(x => x.NormalizedName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.StatusReason).HasMaxLength(500).IsRequired();
		builder.Property(x => x.KeeperName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Phone).HasMaxLength(14).IsUnicode(false).IsRequired();
		builder.Property(x => x.PostalCode).HasMaxLength(10).IsUnicode(false).IsRequired();
		builder.Property(x => x.Address).HasMaxLength(1000).IsRequired();
		builder.Property(x => x.TafsiliCode).HasMaxLength(20).IsUnicode(false).IsRequired();
		builder.Property(x => x.TafsiliTitle).HasMaxLength(200).IsRequired();
		builder.Property(x => x.TafsiliSecondTitle).HasMaxLength(200).IsRequired();
		builder.Property(x => x.TafsiliClassification).HasMaxLength(20).IsRequired();
		builder.Property(x => x.TafsiliParentCode).HasMaxLength(20).IsUnicode(false).IsRequired();
		builder.Property(x => x.TafsiliCurrency).HasMaxLength(3).IsUnicode(false).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.NormalizedName }).IsUnique();
		builder.HasAlternateKey(x => new { x.Id, x.CompanyId });
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.InventoryRegion>().WithMany()
			.HasForeignKey(x => new { x.RegionId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasMany(x => x.Docks).WithOne(x => x.Center)
			.HasForeignKey(x => new { x.CenterId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasMany(x => x.Notes).WithOne(x => x.Center)
			.HasForeignKey(x => new { x.CenterId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasMany(x => x.Messages).WithOne(x => x.Center)
			.HasForeignKey(x => new { x.CenterId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasMany(x => x.Attachments).WithOne(x => x.Center)
			.HasForeignKey(x => new { x.CenterId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Cascade);
	}
}
