using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class CompanyModuleActivationConfiguration
	: IEntityTypeConfiguration<Domain.CompanyModuleActivation>
{
	public void Configure(EntityTypeBuilder<Domain.CompanyModuleActivation> builder)
	{
		builder.ToTable("CompanyModuleActivations");
		builder.HasKey(x => x.Id);

		builder.Property(x => x.CompanyId).IsRequired();
		builder.Property(x => x.SubsystemCode)
			.HasMaxLength(64)
			.IsUnicode(false)
			.IsRequired();
		builder.Property(x => x.IsEnabled).IsRequired();
		builder.Property(x => x.Source)
			.HasMaxLength(32)
			.IsUnicode(false)
			.IsRequired();
		builder.Property(x => x.CreatedAtUtc).IsRequired();
		builder.Property(x => x.UpdatedAtUtc).IsRequired();
		builder.Property(x => x.ChangeReason)
			.HasMaxLength(500);
		builder.Property(x => x.RowVersion).IsRowVersion();

		builder.HasIndex(x => new { x.CompanyId, x.SubsystemCode }).IsUnique();
		builder.HasIndex(x => new { x.CompanyId, x.IsEnabled });

		builder.HasOne(x => x.Company)
			.WithMany(x => x.ModuleActivations)
			.HasForeignKey(x => x.CompanyId)
			.OnDelete(DeleteBehavior.Restrict);

		builder.HasOne<Domain.Tenant>()
			.WithMany()
			.HasForeignKey(x => x.TenantId)
			.OnDelete(DeleteBehavior.Restrict);
	}
}
