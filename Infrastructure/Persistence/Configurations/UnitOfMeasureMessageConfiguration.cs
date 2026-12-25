using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureMessageConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasureMessage>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasureMessage> builder)
	{
		builder.ToTable("UnitOfMeasureMessages");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Text).HasMaxLength(1000).IsRequired();
		builder.HasOne<Domain.UnitOfMeasure>().WithMany().HasForeignKey(x => x.UnitOfMeasureId).OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
