using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasure>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasure> builder)
	{
		builder.ToTable("UnitsOfMeasure");
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
		builder.Property(x => x.NormalizedName).HasMaxLength(100).IsRequired();
		builder.Property(x => x.ShortName).HasMaxLength(20).IsRequired();
		builder.Property(x => x.StatusReason).HasMaxLength(500).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.Code }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.NormalizedName }).IsUnique();
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Company>().WithMany().HasForeignKey(x => x.CompanyId).OnDelete(DeleteBehavior.Restrict);
		// Composite, so a unit can never point at another company's fiscal period.
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
