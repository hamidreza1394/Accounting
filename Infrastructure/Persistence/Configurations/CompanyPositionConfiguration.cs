using Microsoft.EntityFrameworkCore;

namespace Data.Configurations;

internal sealed class CompanyPositionConfiguration : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Domain.CompanyPosition>
{
    public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Domain.CompanyPosition> builder)
    {
        builder.ToTable("CompanyPositions");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.Code).HasMaxLength(50).IsUnicode(false).IsRequired();
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Description).HasMaxLength(1000);
        builder.Property(x => x.RowVersion).IsRowVersion();
        builder.HasIndex(x => new { x.CompanyId, x.Code }).IsUnique();
        builder.HasAlternateKey(x => new { x.Id, x.CompanyId })
            .HasName("AK_CompanyPositions_Id_TenantId");
        builder.HasOne(x => x.Company).WithMany(x => x.Positions)
            .HasForeignKey(x => x.CompanyId)
            .HasConstraintName("FK_CompanyPositions_Companies_TenantId")
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
        builder.HasOne<Domain.Tenant>().WithMany()
            .HasForeignKey(x => x.TenantId)
            .OnDelete(Microsoft.EntityFrameworkCore.DeleteBehavior.Restrict);
    }
}
