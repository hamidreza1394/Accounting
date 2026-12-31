using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureMessageConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasureMessage>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasureMessage> builder)
	{
		builder.ToTable("UnitOfMeasureMessages", table => table.HasTrigger("TR_UnitOfMeasureMessages_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Text).HasMaxLength(1000).IsRequired();
		builder.HasOne<Domain.UnitOfMeasureVersion>().WithMany()
			.HasForeignKey(x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId, x.TenantId })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
