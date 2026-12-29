using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterPeriodSettingsConfiguration : IEntityTypeConfiguration<Domain.StorageCenterPeriodSettings>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenterPeriodSettings> builder)
	{
		builder.ToTable("StorageCenterPeriodSettings", table => table.HasTrigger("TR_StorageCenterPeriodSettings_Guard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Code).HasMaxLength(6).IsUnicode(false).IsRequired();
		builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
		builder.Property(x => x.NormalizedName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.StatusReason).HasMaxLength(500).IsRequired();
		builder.Property(x => x.RegionTitle).HasMaxLength(100).IsRequired();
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
		builder.HasAlternateKey(x => new { x.FiscalPeriodId, x.StorageCenterId });
		builder.HasIndex(x => new { x.FiscalPeriodId, x.Code }).IsUnique().HasFilter("[IsRemoved] = 0");
		builder.HasIndex(x => new { x.FiscalPeriodId, x.NormalizedName }).IsUnique().HasFilter("[IsRemoved] = 0");
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.StorageCenter>().WithMany()
			.HasForeignKey(x => new { x.StorageCenterId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.InventoryRegion>().WithMany()
			.HasForeignKey(x => new { x.RegionId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
