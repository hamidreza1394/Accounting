using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class VendorOperationalCommandInboxConfiguration
    : IEntityTypeConfiguration<Domain.VendorOperationalCommandInbox>
{
    public void Configure(EntityTypeBuilder<Domain.VendorOperationalCommandInbox> builder)
    {
        builder.ToTable("VendorOperationalCommandInbox");
        builder.HasKey(item => item.Id);

        builder.Property(item => item.CommandId).IsRequired();
        // The signed identifiers are stored as Unicode so the stored value can never differ from
        // the signed value: a non-Unicode column silently replaces characters outside the code
        // page (for example a Persian customer reference) with '?'. The binary collation that makes
        // the comparison ordinal is applied by the reviewed SQL of the migration
        // AddVendorOperationalCommandInbox, the same pattern as CompanySetupRecord (vendor review
        // L-2); the guards of scripts/generate_migrations.py do not model UseCollation, so a later
        // migration that alters one of these columns has to restate the collation.
        builder.Property(item => item.InstallationId)
            .HasMaxLength(128)
            .IsRequired();
        builder.Property(item => item.CustomerReference)
            .HasMaxLength(128)
            .IsRequired();
        builder.Property(item => item.CompanyReference)
            .HasMaxLength(128);
        builder.Property(item => item.Sequence).IsRequired();
        builder.Property(item => item.Nonce)
            .HasMaxLength(128)
            .IsRequired();
        builder.Property(item => item.Action)
            .HasMaxLength(16)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(item => item.ReasonCode)
            .HasMaxLength(64)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(item => item.ReasonNote)
            .HasMaxLength(500);
        builder.Property(item => item.ReferenceDocument)
            .HasMaxLength(200);
        builder.Property(item => item.LicenseId)
            .HasMaxLength(128);
        builder.Property(item => item.VendorKeyId)
            .HasMaxLength(128)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(item => item.IssuedAtUtc).IsRequired();
        builder.Property(item => item.ExpiresAtUtc).IsRequired();
        builder.Property(item => item.PayloadSha256)
            .HasMaxLength(64)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(item => item.State)
            .HasMaxLength(24)
            .IsUnicode(false)
            .IsRequired();
        builder.Property(item => item.ReceivedAtUtc).IsRequired();
        builder.Property(item => item.AppliedAtUtc);
        builder.Property(item => item.ProcessingStartedAtUtc);
        builder.Property(item => item.ProcessingCompletedAtUtc);
        builder.Property(item => item.ProcessingMilliseconds);
        builder.Property(item => item.ExecutionErrorCode)
            .HasMaxLength(64)
            .IsUnicode(false);
        builder.Property(item => item.AcknowledgementId);
        builder.Property(item => item.AcknowledgementSigningKeyId)
            .HasMaxLength(128)
            .IsUnicode(false);
        builder.Property(item => item.AcknowledgementResult)
            .HasMaxLength(32)
            .IsUnicode(false);
        builder.Property(item => item.AcknowledgementEnvelopeJson);
        builder.Property(item => item.RowVersion).IsRowVersion();

        // One row per command (idempotency), one row per nonce of an installation (replay) and
        // one row per sequence of an installation (D-131: the sequence is monotonic per
        // installation). The consumer checks all three inside its serialized transaction; the
        // unique indexes make the invariants hold even if a caller ever bypasses that check.
        builder.HasIndex(item => item.CommandId).IsUnique();
        builder.HasIndex(item => new { item.InstallationId, item.Nonce }).IsUnique();
        builder.HasIndex(item => new { item.InstallationId, item.Sequence }).IsUnique();

        // Supports the tenant-scoped audit and a later lock scope lookup (stage 2) by tenant and
        // state. A Validated row is only a received command, never the runtime lock state.
        builder.HasIndex(item => new { item.TenantId, item.State });

        builder.HasOne<Domain.Tenant>()
            .WithMany()
            .HasForeignKey(item => item.TenantId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<Domain.Company>()
            .WithMany()
            .HasForeignKey(item => item.CompanyId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
