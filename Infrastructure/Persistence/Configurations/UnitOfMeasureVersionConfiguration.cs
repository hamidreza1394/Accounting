using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureVersionConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasureVersion>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasureVersion> builder)
	{
		builder.ToTable("UnitOfMeasureVersions", table => table.HasTrigger("TR_UnitOfMeasureVersions_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.HasAlternateKey(x => new { x.Id, x.CompanyId, x.TenantId });
		builder.Property(x => x.Name).HasMaxLength(100).IsRequired();
		builder.Property(x => x.NormalizedName).HasMaxLength(100).IsRequired();
		builder.Property(x => x.ShortName).HasMaxLength(20).IsRequired();
		builder.Property(x => x.StatusReason).HasMaxLength(500).IsRequired();
		builder.Property(x => x.RowVersion).IsRowVersion();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.UnitOfMeasureId }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.Code }).IsUnique().HasFilter("[IsRemoved] = 0");
		builder.HasIndex(x => new { x.CompanyId, x.FiscalPeriodId, x.NormalizedName }).IsUnique();
		builder.HasOne<Domain.UnitOfMeasure>().WithMany()
			.HasForeignKey(x => new { x.UnitOfMeasureId, x.CompanyId, x.TenantId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId, x.TenantId })
			.OnDelete(DeleteBehavior.Restrict);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
		// Composite, so a unit can never point at another company's fiscal period.
		builder.HasOne<Domain.FiscalPeriod>().WithMany()
			.HasForeignKey(x => new { x.FiscalPeriodId, x.CompanyId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId })
			.OnDelete(DeleteBehavior.Restrict);
	}
}
