using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryPrintTemplateConfiguration : IEntityTypeConfiguration<Domain.InventoryPrintTemplate>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryPrintTemplate> builder)
	{
		builder.ToTable("InventoryPrintTemplates");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Kind).IsRequired().HasMaxLength(32);
		builder.Property(x => x.Content).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.TenantId, x.Kind }).IsUnique();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
	}
}
