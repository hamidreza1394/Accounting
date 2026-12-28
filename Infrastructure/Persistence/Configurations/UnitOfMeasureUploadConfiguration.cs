using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureUploadConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasureUpload>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasureUpload> builder)
	{
		builder.ToTable("UnitOfMeasureUploads", table => table.HasTrigger("TR_UnitOfMeasureUploads_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.HasOne<Domain.UnitOfMeasureVersion>().WithMany()
			.HasForeignKey(x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId, x.TenantId })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
