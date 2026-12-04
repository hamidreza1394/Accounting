using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.ImportCases;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Configurations;

internal sealed class ImportCaseConfiguration : IEntityTypeConfiguration<ImportCaseRow>
{
    private const int TradeDocumentNumberMaxLength = TradeDocumentNumber.MaxLength;

    public void Configure(EntityTypeBuilder<ImportCaseRow> builder)
    {
        builder.ToTable("ImportCases", "trade", table =>
        {
            // The lock always carries its time (ImportCase.LockItemsForOrderRegistration).
            table.HasCheckConstraint(
                "CK_ImportCases_Lock_TimePresence",
                "([ItemsLockedByOrderRegistrationId] IS NOT NULL AND [ItemsLockedAtUtc] IS NOT NULL) OR " +
                "([ItemsLockedByOrderRegistrationId] IS NULL AND [ItemsLockedAtUtc] IS NULL)");
            // A replacement case records its reason and its evidence reference (D-123 item 10).
            table.HasCheckConstraint(
                "CK_ImportCases_Replacement_Coherence",
                "([ReplacesImportCaseId] IS NOT NULL AND [ReplacementReason] IS NOT NULL AND " +
                "[ReplacementEvidenceReference] IS NOT NULL) OR [ReplacesImportCaseId] IS NULL");
        });

        builder.HasKey(importCase => importCase.Id);
        builder.HasAlternateKey(importCase => new { importCase.TenantId, importCase.CompanyId, importCase.Id });

        builder.Property(importCase => importCase.TenantId).IsRequired();
        builder.Property(importCase => importCase.CompanyId).IsRequired();
        builder.Property(importCase => importCase.CaseNumberDisplay).HasMaxLength(TradeDocumentNumberMaxLength).IsRequired();
        builder.Property(importCase => importCase.CaseNumberNormalized).HasMaxLength(TradeDocumentNumberMaxLength).IsRequired();
        builder.Property(importCase => importCase.ReplacementReason).HasMaxLength(ImportCase.MaxReasonLength);
        builder.Property(importCase => importCase.ReplacementEvidenceReference).HasMaxLength(ImportCase.MaxEvidenceReferenceLength);
        builder.Property(importCase => importCase.CreatedAtUtc).HasColumnType("datetime2").IsRequired();
        builder.Property(importCase => importCase.ItemsLockedAtUtc).HasColumnType("datetime2");
        builder.Property(importCase => importCase.UpdatedAtUtc).HasColumnType("datetime2");
        builder.Property(importCase => importCase.RowVersion).IsRowVersion();

        // The case number is unique inside the company, in the application-normalized form (D-086 section 3);
        // cases are never deleted, so the index needs no active filter.
        builder.HasIndex(importCase => new { importCase.TenantId, importCase.CompanyId, importCase.CaseNumberNormalized })
            .IsUnique()
            .HasDatabaseName("UX_ImportCases_Tenant_Company_Number");

        // Children connect through the composite foreign key including the ownership of the root
        // (TRADE_S3_EXECUTION_DESIGN section 1.1), so a child row can never point into another company.
        builder.HasMany(importCase => importCase.Items)
            .WithOne()
            .HasForeignKey(item => new { item.TenantId, item.CompanyId, item.CaseId })
            .HasPrincipalKey(importCase => new { importCase.TenantId, importCase.CompanyId, importCase.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(importCase => importCase.Items).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(importCase => importCase.ItemChanges)
            .WithOne()
            .HasForeignKey(change => new { change.TenantId, change.CompanyId, change.CaseId })
            .HasPrincipalKey(importCase => new { importCase.TenantId, importCase.CompanyId, importCase.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(importCase => importCase.ItemChanges).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ImportCaseItemConfiguration : IEntityTypeConfiguration<ImportCaseItemRow>
{
    public void Configure(EntityTypeBuilder<ImportCaseItemRow> builder)
    {
        builder.ToTable("ImportCaseItems", "trade", table =>
            table.HasCheckConstraint("CK_ImportCaseItems_LineNumber_Positive", "[LineNumber] >= 1"));

        builder.HasKey(item => item.Id);

        builder.Property(item => item.TenantId).IsRequired();
        builder.Property(item => item.CompanyId).IsRequired();
        builder.Property(item => item.ProductCode).HasMaxLength(ImportCaseProduct.MaxCodeLength).IsRequired();
        builder.Property(item => item.ProductName).HasMaxLength(ImportCaseProduct.MaxNameLength).IsRequired();
        builder.Property(item => item.ProductHsCode).HasMaxLength(ImportCaseProduct.MaxHsCodeLength).IsUnicode(false);

        builder.HasIndex(item => new { item.TenantId, item.CompanyId, item.CaseId, item.LineNumber })
            .IsUnique()
            .HasDatabaseName("UX_ImportCaseItems_Tenant_Company_Case_Line");
    }
}

internal sealed class ImportCaseItemChangeConfiguration : IEntityTypeConfiguration<ImportCaseItemChangeRow>
{
    public void Configure(EntityTypeBuilder<ImportCaseItemChangeRow> builder)
    {
        builder.ToTable("ImportCaseItemChanges", "trade", table =>
            table.HasCheckConstraint(
                "CK_ImportCaseItemChanges_Sequence_Positive", "[Sequence] >= 1 AND [LineNumber] >= 1"));

        builder.HasKey(change => change.Id);

        builder.Property(change => change.TenantId).IsRequired();
        builder.Property(change => change.CompanyId).IsRequired();
        builder.Property(change => change.Reason).HasMaxLength(ImportCase.MaxReasonLength);
        builder.Property(change => change.PreviousProductCode).HasMaxLength(ImportCaseProduct.MaxCodeLength);
        builder.Property(change => change.PreviousProductName).HasMaxLength(ImportCaseProduct.MaxNameLength);
        builder.Property(change => change.PreviousProductHsCode).HasMaxLength(ImportCaseProduct.MaxHsCodeLength).IsUnicode(false);
        builder.Property(change => change.NewProductCode).HasMaxLength(ImportCaseProduct.MaxCodeLength);
        builder.Property(change => change.NewProductName).HasMaxLength(ImportCaseProduct.MaxNameLength);
        builder.Property(change => change.NewProductHsCode).HasMaxLength(ImportCaseProduct.MaxHsCodeLength).IsUnicode(false);
        builder.Property(change => change.OccurredAtUtc).HasColumnType("datetime2").IsRequired();

        builder.HasIndex(change => new { change.TenantId, change.CompanyId, change.CaseId, change.Sequence })
            .IsUnique()
            .HasDatabaseName("UX_ImportCaseItemChanges_Tenant_Company_Case_Sequence");
    }
}
