using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class UnitOfMeasureNoteConfiguration : IEntityTypeConfiguration<Domain.UnitOfMeasureNote>
{
	public void Configure(EntityTypeBuilder<Domain.UnitOfMeasureNote> builder)
	{
		builder.ToTable("UnitOfMeasureNotes", table => table.HasTrigger("TR_UnitOfMeasureNotes_FiscalPeriodGuard"));
		builder.HasKey(x => x.Id);
		builder.Property(x => x.Id).ValueGeneratedNever();
		builder.Property(x => x.Title).HasMaxLength(200).IsRequired();
		builder.Property(x => x.Text).HasMaxLength(2000).IsRequired();
		builder.HasOne<Domain.UnitOfMeasureVersion>().WithMany()
			.HasForeignKey(x => new { x.UnitOfMeasureVersionId, x.CompanyId, x.TenantId })
			.HasPrincipalKey(x => new { x.Id, x.CompanyId, x.TenantId })
			.OnDelete(DeleteBehavior.Cascade);
		builder.HasOne<Domain.Tenant>().WithMany().HasForeignKey(x => x.TenantId).OnDelete(DeleteBehavior.Restrict);
	}
}
