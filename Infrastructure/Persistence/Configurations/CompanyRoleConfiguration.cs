using Microsoft.EntityFrameworkCore;

namespace Data.Configurations;

internal sealed class CompanyRoleConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Domain.CompanyRole>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Domain.CompanyRole> builder)
    {
        builder.ToTable("CompanyRoles");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(80).IsUnicode(false).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(120).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
        builder.HasAlternateKey(x => new { x.Id, x.CompanyId })
            .HasName("AK_CompanyRoles_Id_TenantId");
        builder.HasOne(x => x.Company).WithMany(x => x.Roles)
            .HasForeignKey(x => x.CompanyId)
            .HasConstraintName("FK_CompanyRoles_Companies_TenantId")
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne<Domain.Tenant>().WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
    }
}