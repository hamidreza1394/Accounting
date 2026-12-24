using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class WarehouseConfiguration : IEntityTypeConfiguration<Domain.Warehouse>
{
	public void Configure(EntityTypeBuilder<Domain.Warehouse> builder)
	{
		builder.ToTable("Warehouses");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Code).HasMaxLength(6).IsUnicode(false).IsRequired();
		builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
		builder.Property(x => x.NormalizedName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.StatusReason).HasMaxLength(500).IsRequired();
		builder.Property(x => x.Gln).HasMaxLength(13).IsUnicode(false).IsRequired();
		builder.Property(x => x.ExternalCode).HasMaxLength(50).IsRequired();
		builder.Property(x => x.TafsiliCode).HasMaxLength(20).IsUnicode(false).IsRequired();
		builder.Property(x => x.TafsiliTitle).HasMaxLength(200).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.NormalizedName }).IsUnique();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
		// Restrict: a center with a linked warehouse is never deleted.
		builder.HasOne<Domain.StorageCenter>().WithMany()
			.HasForeignKey(x => new { x.StorageCenterId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
