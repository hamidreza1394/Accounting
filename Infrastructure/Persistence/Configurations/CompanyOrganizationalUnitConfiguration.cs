using Microsoft.EntityFrameworkCore;

namespace Data.Configurations;

internal sealed class CompanyOrganizationalUnitConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Domain.CompanyOrganizationalUnit>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Domain.CompanyOrganizationalUnit> builder)
    {
        builder.ToTable("CompanyOrganizationalUnits");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(50).IsUnicode(false).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
        builder.HasIndex(x => new { x.CompanyId, x.ParentUnitId });
        builder.HasAlternateKey(x => new { x.Id, x.CompanyId })
            .HasName("AK_CompanyOrganizationalUnits_Id_TenantId");
        builder.HasOne(x => x.Company).WithMany(x => x.OrganizationalUnits)
            .HasForeignKey(x => x.CompanyId)
            .HasConstraintName("FK_CompanyOrganizationalUnits_Companies_TenantId")
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne<Domain.Tenant>().WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne(x => x.ParentUnit).WithMany(x => x.ChildUnits)
            .HasForeignKey(x => new { x.ParentUnitId, x.CompanyId })
            .HasPrincipalKey(x => new { x.Id, x.CompanyId })
            .HasConstraintName("FK_CompanyOrganizationalUnits_CompanyOrganizationalUnits_ParentUnitId_TenantId")
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
    }
}
