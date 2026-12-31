using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class InventoryListLayoutConfiguration : IEntityTypeConfiguration<Domain.InventoryListLayout>
{
	public void Configure(EntityTypeBuilder<Domain.InventoryListLayout> builder)
	{
		builder.ToTable("InventoryListLayouts");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.FormKey).IsRequired().HasMaxLength(32);
		builder.Property(x => x.Content).IsRequired().HasMaxLength(4000);
		builder.HasIndex(x => new { x.CompanyId, x.TenantId, x.UserId, x.FormKey }).IsUnique();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.User>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
	}
}
