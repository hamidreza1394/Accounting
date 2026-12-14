using Microsoft.EntityFrameworkCore;

namespace Data.Configurations;

internal sealed class UserCompanyMembershipConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Domain.UserCompanyMembership>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Domain.UserCompanyMembership> builder)
    {
        builder.ToTable("UserCompanyMemberships");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.RowVersion).IsRowVersion();
        // Tenant-safe alternate key so other company-scoped tables (e.g. CompanyEmployees,
        // D-072) can reference one membership with a composite (Id, CompanyId) foreign key.
        builder.HasAlternateKey(x => new { x.Id, x.CompanyId })
            .HasName("AK_UserCompanyMemberships_Id_TenantId");
        builder.HasIndex(x => new { x.UserId, x.CompanyId }).IsUnique();
        builder.HasIndex(x => new { x.CompanyId, x.IsActive });
        builder.HasOne(x => x.Company).WithMany(x => x.Memberships)
            .HasForeignKey(x => x.CompanyId)
            .HasConstraintName("FK_UserCompanyMemberships_Companies_TenantId")
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne<Domain.Tenant>().WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne(x => x.Role).WithMany(x => x.Memberships)
            .HasForeignKey(x => new { x.RoleId, x.CompanyId })
            .HasPrincipalKey(x => new { x.Id, x.CompanyId })
            .HasConstraintName("FK_UserCompanyMemberships_CompanyRoles_RoleId_TenantId")
            // CompanyId is non-nullable, so make the nullable RoleId semantics explicit for this composite FK.
            .IsRequired(false)
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
    }
}