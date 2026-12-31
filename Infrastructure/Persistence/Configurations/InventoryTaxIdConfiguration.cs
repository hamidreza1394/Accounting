using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryTaxIdConfiguration : IEntityTypeConfiguration<Domain.InventoryTaxId>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryTaxId> builder)
	{
		builder.ToTable("InventoryTaxIds");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Code).IsRequired().HasMaxLength(13).IsUnicode(false);
		builder.Property(x => x.Title).IsRequired().HasMaxLength(300);
		builder.Property(x => x.VatRate).HasColumnType("decimal(5,2)");
		builder.Property(x => x.StatusReason).IsRequired().HasMaxLength(500);
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.TenantId, x.Code }).IsUnique();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
	}
}
