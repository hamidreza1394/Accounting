using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureAttachmentConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasureAttachment>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasureAttachment> builder)
	{
		builder.ToTable("UnitOfMeasureAttachments", table => table.HasTrigger("TR_UnitOfMeasureAttachments_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.FileName).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Content).IsRequired();
		builder.HasOne<Domain.UnitOfMeasureVersion>().WithMany()
			.HasForeignKey(x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId, x.TenantId })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
