using Microsoft.EntityFrameworkCore;

namespace Data.Configurations;

internal sealed class FiscalPeriodConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Domain.FiscalPeriod>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Domain.FiscalPeriod> builder)
    {
        builder.ToTable("FiscalPeriods", table => table.HasTrigger("TR_FiscalPeriods_Guard"));
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Title).HasMaxLength(100).IsRequired();
        builder.Property(x => x.Status).IsRequired();
        builder.HasIndex(x => new { x.CompanyId, x.StartDate, x.EndDate }).IsUnique();
        builder.HasIndex(x => new { x.CompanyId, x.Status });
        // The principal of composite foreign keys that must stay inside one company, for
        // example ConsolidationRunCompanies (FiscalPeriodId, CompanyId) (D-033).
        builder.HasAlternateKey(x => new { x.Id, x.CompanyId })
            .HasName("AK_FiscalPeriods_Id_TenantId");
        builder.HasOne(x => x.Company).WithMany(x => x.FiscalPeriods)
            .HasForeignKey(x => x.CompanyId)
            .HasConstraintName("FK_FiscalPeriods_Companies_TenantId")
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne<Domain.Tenant>().WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
    }
}