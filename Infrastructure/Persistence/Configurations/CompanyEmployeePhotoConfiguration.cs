using Microsoft.EntityFrameworkCore;

namespace Data.Configurations;

internal sealed class CompanyEmployeePhotoConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Domain.CompanyEmployeePhoto>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Domain.CompanyEmployeePhoto> builder)
    {
        builder.ToTable("CompanyEmployeePhotos");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.ContentType).HasMaxLength(30).IsUnicode(false).IsRequired();
        builder.Property(x => x.Content).IsRequired();
        // One photo per employee, and only for an employee of the SAME company: the unique index
        // plus the composite foreign key to the employee's (Id, CompanyId) alternate key.
        builder.HasIndex(x => new { x.EmployeeId, x.CompanyId }).IsUnique();
        builder.HasIndex(x => x.CompanyId);
        builder.HasOne<Domain.CompanyEmployee>().WithMany()
            .HasForeignKey(x => new { x.EmployeeId, x.CompanyId })
            .HasPrincipalKey(x => new { x.Id, x.CompanyId })
            .HasConstraintName("FK_CompanyEmployeePhotos_CompanyEmployees_EmployeeId_TenantId")
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        // Kept: the composite index of the file key would otherwise replace this existing index.
        builder.HasIndex(x => x.TenantId);
        builder.HasOne<Domain.StoredFile>().WithMany()
            .HasForeignKey(x => new { x.TenantId, x.CompanyId, x.StoredFileId })
            .HasPrincipalKey(x => new { x.TenantId, x.CompanyId, x.Id })
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne<Domain.Tenant>().WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
    }
}
