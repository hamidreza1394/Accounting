using Faranou.Modules.Trade.Domain.Common;
using Faranou.Modules.Trade.Domain.Proformas;
using Faranou.Modules.Trade.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Faranou.Modules.Trade.Infrastructure.Persistence.Configurations;

internal sealed class ProformaConfiguration : IEntityTypeConfiguration<ProformaRow>
{
    private const int TradeDocumentNumberMaxLength = TradeDocumentNumber.MaxLength;

    public void Configure(EntityTypeBuilder<ProformaRow> builder)
    {
        builder.ToTable("Proformas", "trade", table =>
        {
            // The lifecycle vocabulary is the owner's A-3 decision and nothing else: Draft or Finalized.
            table.HasCheckConstraint("CK_Proformas_Status", "[Status] BETWEEN 1 AND 2");
        });

        builder.HasKey(proforma => proforma.Id);
        builder.HasAlternateKey(proforma => new { proforma.TenantId, proforma.CompanyId, proforma.Id });

        builder.Property(proforma => proforma.TenantId).IsRequired();
        builder.Property(proforma => proforma.CompanyId).IsRequired();
        builder.Property(proforma => proforma.ProformaNumberDisplay).HasMaxLength(TradeDocumentNumberMaxLength).IsRequired();
        builder.Property(proforma => proforma.ProformaNumberNormalized).HasMaxLength(TradeDocumentNumberMaxLength).IsRequired();
        builder.Property(proforma => proforma.Status).IsRequired();
        builder.Property(proforma => proforma.CreatedAtUtc).HasColumnType("datetime2").IsRequired();
        builder.Property(proforma => proforma.UpdatedAtUtc).HasColumnType("datetime2");
        builder.Property(proforma => proforma.RowVersion).IsRowVersion();

        // The Proforma number is unique inside the company, in the application-normalized form (D-086 section 3).
        builder.HasIndex(proforma => new { proforma.TenantId, proforma.CompanyId, proforma.ProformaNumberNormalized })
            .IsUnique()
            .HasDatabaseName("UX_Proformas_Tenant_Company_Number");

        // The case link is part of the ownership-bearing composite key, so a Proforma can never point into
        // another company's case (TRADE_S3_EXECUTION_DESIGN section 1.1).
        builder.HasOne<ImportCaseRow>()
            .WithMany()
            .HasForeignKey(proforma => new { proforma.TenantId, proforma.CompanyId, proforma.ImportCaseId })
            .HasPrincipalKey(importCase => new { importCase.TenantId, importCase.CompanyId, importCase.Id })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasMany(proforma => proforma.Revisions)
            .WithOne()
            .HasForeignKey(revision => new { revision.TenantId, revision.CompanyId, revision.ProformaId })
            .HasPrincipalKey(proforma => new { proforma.TenantId, proforma.CompanyId, proforma.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(proforma => proforma.Revisions).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ProformaRevisionConfiguration : IEntityTypeConfiguration<ProformaRevisionRow>
{
    public void Configure(EntityTypeBuilder<ProformaRevisionRow> builder)
    {
        builder.ToTable("ProformaRevisions", "trade", table =>
        {
            table.HasCheckConstraint("CK_ProformaRevisions_RevisionNumber_Positive", "[RevisionNumber] >= 1");
            table.HasCheckConstraint("CK_ProformaRevisions_ValidUntil_NotDefault", "[ValidUntil] > '0001-01-01'");
            // Finalization is all-or-nothing: a finalized Revision always carries its actor and time.
            table.HasCheckConstraint(
                "CK_ProformaRevisions_Finalization_Coherence",
                "([IsFinalized] = 1 AND [FinalizedByUserId] IS NOT NULL AND [FinalizedAtUtc] IS NOT NULL) OR " +
                "([IsFinalized] = 0 AND [FinalizedByUserId] IS NULL AND [FinalizedAtUtc] IS NULL)");
        });

        builder.HasKey(revision => revision.Id);
        // Assigned by the application: a child added to a tracked Proforma must be inserted, not updated.
        builder.Property(revision => revision.Id).ValueGeneratedNever();
        // The order registration links to the exact Revision through this ownership-bearing key (P-5).
        builder.HasAlternateKey(revision => new { revision.TenantId, revision.CompanyId, revision.ProformaId, revision.Id });

        builder.Property(revision => revision.TenantId).IsRequired();
        builder.Property(revision => revision.CompanyId).IsRequired();
        builder.Property(revision => revision.ValidUntil).HasColumnType("date").IsRequired();
        builder.Property(revision => revision.CurrencyCode).HasMaxLength(3).IsUnicode(false).IsRequired();
        builder.Property(revision => revision.IncotermCode).HasMaxLength(3).IsUnicode(false);
        builder.Property(revision => revision.FinalAmount).HasColumnType("decimal(28, 10)").IsRequired();
        builder.Property(revision => revision.Reason).HasMaxLength(Proforma.MaxReasonLength);
        builder.Property(revision => revision.IsFinalized).IsRequired();
        builder.Property(revision => revision.CreatedAtUtc).HasColumnType("datetime2").IsRequired();
        builder.Property(revision => revision.FinalizedAtUtc).HasColumnType("datetime2");

        builder.HasIndex(revision => new { revision.TenantId, revision.CompanyId, revision.ProformaId, revision.RevisionNumber })
            .IsUnique()
            .HasDatabaseName("UX_ProformaRevisions_Tenant_Company_Proforma_Number");

        builder.HasMany(revision => revision.Lines)
            .WithOne()
            .HasForeignKey(line => new { line.TenantId, line.CompanyId, line.ProformaId, line.RevisionId })
            .HasPrincipalKey(revision => new { revision.TenantId, revision.CompanyId, revision.ProformaId, revision.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(revision => revision.Lines).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(revision => revision.Stages)
            .WithOne()
            .HasForeignKey(stage => new { stage.TenantId, stage.CompanyId, stage.ProformaId, stage.RevisionId })
            .HasPrincipalKey(revision => new { revision.TenantId, revision.CompanyId, revision.ProformaId, revision.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(revision => revision.Stages).UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasMany(revision => revision.ValidityChanges)
            .WithOne()
            .HasForeignKey(change => new { change.TenantId, change.CompanyId, change.ProformaId, change.RevisionId })
            .HasPrincipalKey(revision => new { revision.TenantId, revision.CompanyId, revision.ProformaId, revision.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Navigation(revision => revision.ValidityChanges).UsePropertyAccessMode(PropertyAccessMode.Field);
    }
}

internal sealed class ProformaRevisionLineConfiguration : IEntityTypeConfiguration<ProformaRevisionLineRow>
{
    public void Configure(EntityTypeBuilder<ProformaRevisionLineRow> builder)
    {
        builder.ToTable("ProformaRevisionLines", "trade", table =>
        {
            table.HasCheckConstraint("CK_ProformaRevisionLines_LineNumber_Positive", "[LineNumber] >= 1");
            table.HasCheckConstraint("CK_ProformaRevisionLines_Quantity_Positive", "[TradeQuantity] > 0 AND [BaseQuantity] > 0 AND [ConversionFactor] > 0");
            table.HasCheckConstraint("CK_ProformaRevisionLines_UnitPrice_Positive", "[UnitPrice] > 0");
        });

        builder.HasKey(line => line.Id);
        // Assigned by the application: a child added to a tracked Proforma must be inserted, not updated.
        builder.Property(line => line.Id).ValueGeneratedNever();

        builder.Property(line => line.TenantId).IsRequired();
        builder.Property(line => line.CompanyId).IsRequired();
        builder.Property(line => line.ProductId).IsRequired();
        builder.Property(line => line.ProductName).HasMaxLength(Proforma.MaxProductNameLength).IsRequired();
        builder.Property(line => line.ProductHsCode).HasMaxLength(Proforma.MaxHsCodeLength).IsUnicode(false);
        builder.Property(line => line.TradeUnitCode).HasMaxLength(16).IsUnicode(false).IsRequired();
        builder.Property(line => line.BaseUnitCode).HasMaxLength(16).IsUnicode(false).IsRequired();
        builder.Property(line => line.TradeQuantity).HasColumnType("decimal(28, 10)").IsRequired();
        builder.Property(line => line.ConversionFactor).HasColumnType("decimal(28, 10)").IsRequired();
        builder.Property(line => line.BaseQuantity).HasColumnType("decimal(28, 10)").IsRequired();
        builder.Property(line => line.RoundingDecimals).IsRequired();
        builder.Property(line => line.RoundingMode).IsRequired();
        builder.Property(line => line.UnitPrice).HasColumnType("decimal(28, 10)").IsRequired();

        builder.HasIndex(line => new { line.TenantId, line.CompanyId, line.RevisionId, line.LineNumber })
            .IsUnique()
            .HasDatabaseName("UX_ProformaRevisionLines_Tenant_Company_Revision_Line");
    }
}

internal sealed class ProformaRevisionPaymentStageConfiguration : IEntityTypeConfiguration<ProformaRevisionPaymentStageRow>
{
    public void Configure(EntityTypeBuilder<ProformaRevisionPaymentStageRow> builder)
    {
        builder.ToTable("ProformaRevisionPaymentStages", "trade", table =>
        {
            table.HasCheckConstraint("CK_ProformaRevisionPaymentStages_StageNumber_Positive", "[StageNumber] >= 1");
            table.HasCheckConstraint("CK_ProformaRevisionPaymentStages_Amount_Positive", "[Amount] > 0");
        });

        builder.HasKey(stage => stage.Id);
        // Assigned by the application: a child added to a tracked Proforma must be inserted, not updated.
        builder.Property(stage => stage.Id).ValueGeneratedNever();

        builder.Property(stage => stage.TenantId).IsRequired();
        builder.Property(stage => stage.CompanyId).IsRequired();
        builder.Property(stage => stage.MethodCode).HasMaxLength(16).IsUnicode(false).IsRequired();
        builder.Property(stage => stage.Percent).HasColumnType("decimal(28, 10)");
        builder.Property(stage => stage.Amount).HasColumnType("decimal(28, 10)").IsRequired();

        builder.HasIndex(stage => new { stage.TenantId, stage.CompanyId, stage.RevisionId, stage.StageNumber })
            .IsUnique()
            .HasDatabaseName("UX_ProformaRevisionPaymentStages_Tenant_Company_Revision_Stage");
    }
}

internal sealed class ProformaValidityChangeConfiguration : IEntityTypeConfiguration<ProformaValidityChangeRow>
{
    public void Configure(EntityTypeBuilder<ProformaValidityChangeRow> builder)
    {
        builder.ToTable("ProformaValidityChanges", "trade", table =>
            table.HasCheckConstraint("CK_ProformaValidityChanges_DateChanged", "[PreviousValidUntil] <> [NewValidUntil]"));

        builder.HasKey(change => change.Id);
        builder.Property(change => change.Id).ValueGeneratedNever();
        builder.Property(change => change.TenantId).IsRequired();
        builder.Property(change => change.CompanyId).IsRequired();
        builder.Property(change => change.PreviousValidUntil).HasColumnType("date").IsRequired();
        builder.Property(change => change.NewValidUntil).HasColumnType("date").IsRequired();
        builder.Property(change => change.Reason).HasMaxLength(Proforma.MaxReasonLength).IsRequired();
        builder.Property(change => change.ChangedAtUtc).HasColumnType("datetime2").IsRequired();
        builder.Property(change => change.Sequence).IsRequired();
        builder.HasIndex(change => new { change.TenantId, change.CompanyId, change.ProformaId, change.Sequence })
            .IsUnique()
            .HasDatabaseName("UX_ProformaValidityChanges_Tenant_Company_Proforma_Sequence");
    }
}
