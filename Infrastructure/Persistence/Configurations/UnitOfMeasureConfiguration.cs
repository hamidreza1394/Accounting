using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasure>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasure> builder)
	{
		builder.ToTable("UnitsOfMeasure");
		builder.HasKey(x => x.Id);
		// Versions point here with company and tenant, so a version can never belong to another owner than its unit.
		builder.HasAlternateKey(x => new { x.Id, x.CompanyId, x.TenantId });
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
	}
}
