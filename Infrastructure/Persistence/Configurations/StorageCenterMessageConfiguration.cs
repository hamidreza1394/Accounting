using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class StorageCenterMessageConfiguration : IEntityTypeConfiguration<Domain.StorageCenterMessage>
{
	public void Configure(EntityTypeBuilder<Domain.StorageCenterMessage> builder)
	{
		builder.ToTable("StorageCenterMessages");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Text).HasMaxLength(1000).IsRequired();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
