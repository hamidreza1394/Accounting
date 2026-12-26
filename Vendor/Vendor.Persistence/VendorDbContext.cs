using Faranou.Vendor.Persistence.Auditing;
using Faranou.Vendor.Persistence.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Faranou.Vendor.Persistence;

/// <summary>Owns only Vendor control-plane identity and audit state; never reuse the customer DbContext.</summary>
public sealed class VendorDbContext(DbContextOptions<VendorDbContext> options)
    : IdentityDbContext<VendorAdminUser, IdentityRole<Guid>, Guid>(options)
{
    public DbSet<VendorAuditEvent> AuditEvents => Set<VendorAuditEvent>();
    public DbSet<Domain.VendorCustomer> Customers => Set<Domain.VendorCustomer>();
    public DbSet<Domain.VendorLicenseSubject> LicenseSubjects => Set<Domain.VendorLicenseSubject>();
    public DbSet<Domain.VendorInstallation> Installations => Set<Domain.VendorInstallation>();
    public DbSet<Domain.VendorContract> Contracts => Set<Domain.VendorContract>();
    public DbSet<Domain.VendorLicense> Licenses => Set<Domain.VendorLicense>();
    public DbSet<Domain.VendorApprovalRequest> ApprovalRequests => Set<Domain.VendorApprovalRequest>();
    public DbSet<Domain.VendorSignedLicenseEnvelope> SignedLicenseEnvelopes => Set<Domain.VendorSignedLicenseEnvelope>();
    public DbSet<Domain.VendorSignedRevocationSnapshot> SignedRevocationSnapshots => Set<Domain.VendorSignedRevocationSnapshot>();
    public DbSet<Domain.VendorOfflineRevocationLedger> OfflineRevocationLedgers => Set<Domain.VendorOfflineRevocationLedger>();
    public DbSet<Domain.VendorProvisioningRequest> ProvisioningRequests => Set<Domain.VendorProvisioningRequest>();
    public DbSet<Domain.VendorSalesOrder> SalesOrders => Set<Domain.VendorSalesOrder>();
    public DbSet<Domain.VendorPaymentRecord> PaymentRecords => Set<Domain.VendorPaymentRecord>();
    public DbSet<Domain.VendorLicenseAmendmentRequest> LicenseAmendmentRequests => Set<Domain.VendorLicenseAmendmentRequest>();
    public DbSet<Domain.VendorCustomerSetup> CustomerSetups => Set<Domain.VendorCustomerSetup>();
    public DbSet<Domain.VendorOperationalCommand> OperationalCommands => Set<Domain.VendorOperationalCommand>();
    public DbSet<Domain.VendorOperationalCommandHistory> OperationalCommandHistories => Set<Domain.VendorOperationalCommandHistory>();
    public DbSet<Domain.VendorInstallationRegistration> InstallationRegistrations => Set<Domain.VendorInstallationRegistration>();
    public DbSet<Domain.VendorInstallationRegistrationConsumedRequest> InstallationRegistrationConsumedRequests => Set<Domain.VendorInstallationRegistrationConsumedRequest>();
    public DbSet<VendorTotpAuthenticator> TotpAuthenticators => Set<VendorTotpAuthenticator>();
    public DbSet<VendorAccountLockoutEvent> AccountLockoutEvents => Set<VendorAccountLockoutEvent>();
    public DbSet<VendorAdminSession> AdminSessions => Set<VendorAdminSession>();
    public DbSet<VendorRecoveryChallenge> RecoveryChallenges => Set<VendorRecoveryChallenge>();
    public DbSet<VendorSmtpConfiguration> SmtpConfigurations => Set<VendorSmtpConfiguration>();
    public DbSet<VendorEmailDeliveryLog> EmailDeliveryLogs => Set<VendorEmailDeliveryLog>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<VendorAdminUser>(entity =>
        {
            entity.ToTable("VendorAdminUsers");
            entity.Property(user => user.IsEnabled).HasDefaultValue(false);
            entity.Property(user => user.MustChangePassword).HasDefaultValue(true);
            entity.Property(user => user.CreatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            // Keep the established Identity schema contract explicit and snapshot-stable.
            entity.Property(user => user.PhoneNumber).HasMaxLength(256);
        });

        builder.Entity<IdentityRole<Guid>>().ToTable("VendorAdminRoles");
        builder.Entity<IdentityUserClaim<Guid>>().ToTable("VendorAdminUserClaims");
        builder.Entity<IdentityUserLogin<Guid>>(entity =>
        {
            entity.ToTable("VendorAdminUserLogins");
            entity.Property(login => login.LoginProvider).HasMaxLength(128);
            entity.Property(login => login.ProviderKey).HasMaxLength(128);
        });
        builder.Entity<IdentityUserRole<Guid>>().ToTable("VendorAdminUserRoles");
        builder.Entity<IdentityUserToken<Guid>>(entity =>
        {
            entity.ToTable("VendorAdminUserTokens");
            entity.Property(token => token.LoginProvider).HasMaxLength(128);
            entity.Property(token => token.Name).HasMaxLength(128);
        });
        builder.Entity<IdentityRoleClaim<Guid>>().ToTable("VendorAdminRoleClaims");
        builder.Entity<IdentityUserPasskey<Guid>>(entity =>
        {
            entity.HasKey(passkey => passkey.CredentialId);
            entity.ToTable("VendorAdminUserPasskeys");
            entity.Property(passkey => passkey.CredentialId).HasMaxLength(1024);
            entity.HasIndex(passkey => passkey.UserId);
            entity.HasOne<VendorAdminUser>()
                .WithMany()
                .HasForeignKey(passkey => passkey.UserId)
                .OnDelete(DeleteBehavior.Cascade);
            entity.OwnsOne(passkey => passkey.Data).ToJson();
        });

        builder.Entity<Domain.VendorCustomer>(entity =>
        {
            entity.ToTable("VendorCustomers", table =>
                table.HasCheckConstraint("CK_VendorCustomers_CustomerType",
                    "[CustomerType] IS NULL OR [CustomerType] IN (N'Individual', N'Legal')"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.CustomerNumber).HasMaxLength(32).IsRequired();
            entity.Property(item => item.LegalName).HasMaxLength(200).IsRequired();
            entity.Property(item => item.DisplayName).HasMaxLength(200).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(20).IsRequired();
            // D-127: additive, nullable profile columns. Empty input is stored as NULL so the
            // filtered unique indexes below never collide on blank values.
            entity.Property(item => item.CustomerType).HasMaxLength(16);
            entity.Property(item => item.NationalId).HasMaxLength(11);
            entity.Property(item => item.RegistrationNumber).HasMaxLength(32);
            entity.Property(item => item.EconomicCode).HasMaxLength(16);
            entity.Property(item => item.NationalCode).HasMaxLength(10);
            entity.Property(item => item.ContactName).HasMaxLength(200);
            entity.Property(item => item.ContactTitle).HasMaxLength(100);
            entity.Property(item => item.Phone).HasMaxLength(32);
            entity.Property(item => item.Mobile).HasMaxLength(32);
            entity.Property(item => item.Email).HasMaxLength(254);
            entity.Property(item => item.FinanceEmail).HasMaxLength(254);
            entity.Property(item => item.SupportEmail).HasMaxLength(254);
            entity.Property(item => item.Country).HasMaxLength(64);
            entity.Property(item => item.Province).HasMaxLength(64);
            entity.Property(item => item.City).HasMaxLength(64);
            entity.Property(item => item.Address).HasMaxLength(500);
            entity.Property(item => item.PostalCode).HasMaxLength(10);
            entity.Property(item => item.SitePhone).HasMaxLength(32);
            entity.Property(item => item.Notes).HasMaxLength(2000);
            entity.Property(item => item.ReferralSource).HasMaxLength(100);
            // D-171: persisted installation-confirmation state. The installation id mirrors the
            // registration contract's varchar(128) opaque identity; nothing else is configured.
            entity.Property(item => item.LockInstallationConfirmedInstallationId).HasMaxLength(128).IsUnicode(false);
            entity.HasIndex(item => item.NationalId).IsUnique().HasFilter("[NationalId] IS NOT NULL");
            entity.HasIndex(item => item.NationalCode).IsUnique().HasFilter("[NationalCode] IS NOT NULL");
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.UpdatedAtUtc).IsRequired();
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.CustomerNumber).IsUnique();
        });

        builder.Entity<Domain.VendorLicenseSubject>(entity =>
        {
            entity.ToTable("VendorLicenseSubjects", table =>
            {
                table.HasCheckConstraint("CK_VendorLicenseSubjects_SubjectKind",
                    "[SubjectKind] IN (N'individual', N'legal')");
                table.HasCheckConstraint("CK_VendorLicenseSubjects_Status",
                    "[Status] IN (N'Active', N'Inactive')");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.SubjectReference).HasMaxLength(128).IsRequired();
            entity.Property(item => item.SubjectKind).HasMaxLength(16).IsRequired();
            entity.Property(item => item.Descriptor).HasMaxLength(200);
            entity.Property(item => item.Status).HasMaxLength(20).IsRequired();
            entity.Property(item => item.CreatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.SubjectReference).IsUnique();
            entity.HasIndex(item => item.CustomerId);
            entity.HasOne(item => item.Customer).WithMany(customer => customer.LicenseSubjects)
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorInstallation>(entity =>
        {
            entity.ToTable("VendorInstallations", table =>
                table.HasCheckConstraint("CK_VendorInstallations_DeploymentType",
                    "[DeploymentType] IS NULL OR [DeploymentType] IN (N'Dedicated', N'Cloud')"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.InstallationCode).HasMaxLength(64).IsRequired();
            entity.Property(item => item.Name).HasMaxLength(200).IsRequired();
            entity.Property(item => item.Environment).HasMaxLength(20).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(20).IsRequired();
            entity.Property(item => item.DeploymentType).HasMaxLength(16);
            entity.Property(item => item.Domain).HasMaxLength(253);
            entity.Property(item => item.Hostname).HasMaxLength(253);
            entity.Property(item => item.OperatingSystem).HasMaxLength(100);
            entity.Property(item => item.ProductVersion).HasMaxLength(32);
            entity.Property(item => item.Edition).HasMaxLength(64);
            entity.Property(item => item.Notes).HasMaxLength(2000);
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.InstallationCode).IsUnique();
            entity.HasIndex(item => item.CustomerId);
            entity.HasOne(item => item.Customer).WithMany(customer => customer.Installations)
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorContract>(entity =>
        {
            entity.ToTable("VendorContracts", table =>
            {
                table.HasCheckConstraint("CK_VendorContracts_ContractType",
                    "[ContractType] IS NULL OR [ContractType] IN (N'Sale', N'Subscription', N'Support', N'Other')");
                table.HasCheckConstraint("CK_VendorContracts_Amount", "[Amount] IS NULL OR [Amount] >= 0");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ContractNumber).HasMaxLength(64).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(20).IsRequired();
            entity.Property(item => item.CurrencyCode).HasMaxLength(3).IsUnicode(false).IsRequired();
            entity.Property(item => item.Title).HasMaxLength(200);
            entity.Property(item => item.ContractType).HasMaxLength(32);
            entity.Property(item => item.Amount).HasPrecision(18, 2);
            entity.Property(item => item.Notes).HasMaxLength(2000);
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => new { item.CustomerId, item.ContractNumber }).IsUnique();
            entity.HasIndex(item => item.CustomerId);
            entity.HasOne(item => item.Customer).WithMany(customer => customer.Contracts)
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorLicense>(entity =>
        {
            entity.ToTable("VendorLicenses", table =>
            {
                table.HasCheckConstraint("CK_VendorLicenses_LicenseKind", "[LicenseKind] IN (N'term', N'perpetual')");
                table.HasCheckConstraint("CK_VendorLicenses_KindExpiry", "([LicenseKind] = N'term' AND [ValidUntilUtc] IS NOT NULL) OR ([LicenseKind] = N'perpetual' AND [ValidUntilUtc] IS NULL)");
                table.HasCheckConstraint("CK_VendorLicenses_MaxCompanies", "[MaxCompanies] IS NULL OR [MaxCompanies] >= 1");
                table.HasCheckConstraint("CK_VendorLicenses_GraceDays", "[GraceDays] >= 0 AND [GraceDays] <= 90");
                table.HasCheckConstraint("CK_VendorLicenses_LastIssuedSequence", "[LastIssuedSequence] >= 0");
                table.HasCheckConstraint("CK_VendorLicenses_SubsystemsJson", "ISJSON([SubsystemsJson]) = 1");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.LicenseNumber).HasMaxLength(64).IsRequired();
            entity.Property(item => item.ProductCode).HasMaxLength(64).IsRequired();
            entity.Property(item => item.PlanCode).HasMaxLength(32);
            entity.Property(item => item.IdempotencyKey).HasMaxLength(64);
            entity.Property(item => item.IdempotencyFingerprint).HasMaxLength(64);
            entity.Property(item => item.Status).HasMaxLength(20).IsRequired();
            entity.Property(item => item.LicenseKind).HasMaxLength(16).HasDefaultValue("perpetual").IsRequired();
            entity.Property(item => item.SubsystemsJson).HasMaxLength(512).HasDefaultValue("[]").IsRequired();
            entity.Property(item => item.GraceDays).HasDefaultValue(30).IsRequired();
            entity.Property(item => item.LastIssuedSequence).HasDefaultValue(0).IsRequired();
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.LicenseNumber).IsUnique();
            // SQL Server treats NULLs as equal in a plain unique index; the filter keeps legacy rows
            // (no key) out so only real idempotency keys collide.
            entity.HasIndex(item => item.IdempotencyKey).IsUnique()
                .HasFilter("[IdempotencyKey] IS NOT NULL");
            entity.HasIndex(item => item.CustomerId);
            entity.HasIndex(item => item.ContractId);
            entity.HasIndex(item => item.InstallationId);
            entity.HasOne(item => item.Customer).WithMany(customer => customer.Licenses)
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Contract).WithMany(contract => contract.Licenses)
                .HasForeignKey(item => item.ContractId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Installation).WithMany(installation => installation.Licenses)
                .HasForeignKey(item => item.InstallationId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorOfflineRevocationLedger>(entity =>
        {
            // Singleton sequence ledger (see the entity doc); seeded by migration, recreated lazily
            // when missing. No foreign keys, no unique sequence index: the allocation itself runs
            // under the shared transaction-owned application lock and only ever advances the row.
            entity.ToTable("VendorOfflineRevocationLedgers", table =>
                table.HasCheckConstraint("CK_VendorOfflineRevocationLedgers_LastIssuedSequence", "[LastIssuedSequence] >= 0"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.LastEnvelopePayloadSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            entity.Property(item => item.LastEnvelopeKeyId).HasMaxLength(128);
            entity.Property(item => item.LastEnvelopeAlgorithm).HasMaxLength(32).IsUnicode(false);
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.UpdatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
        });

        builder.Entity<Domain.VendorProvisioningRequest>(entity =>
        {
            entity.ToTable("VendorProvisioningRequests", table =>
                table.HasCheckConstraint("CK_VendorProvisioningRequests_Status",
                    "[Status] IN (N'AwaitingSigner', N'PendingDelivery', N'Confirmed', N'Failed')"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.RequestId).HasMaxLength(36).IsRequired();
            entity.Property(item => item.Nonce).HasMaxLength(128).IsRequired();
            entity.Property(item => item.PayloadJson).IsRequired();
            entity.Property(item => item.PayloadSha256).IsUnicode(false).HasMaxLength(64).IsFixedLength().IsRequired();
            entity.Property(item => item.Status).HasMaxLength(24).IsRequired();
            entity.Property(item => item.KeyId).HasMaxLength(128);
            entity.Property(item => item.Algorithm).HasMaxLength(32).IsUnicode(false);
            entity.Property(item => item.SignatureBase64).HasMaxLength(128).IsUnicode(false);
            entity.Property(item => item.FailureCode).HasMaxLength(128).IsUnicode(false);
            entity.Property(item => item.AcknowledgementSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            entity.Property(item => item.AcknowledgementKeyId).HasMaxLength(128);
            entity.Property(item => item.AcknowledgementResult).HasMaxLength(16).IsUnicode(false);
            entity.Property(item => item.CreatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.RequestId).IsUnique();
            entity.HasIndex(item => item.Nonce).IsUnique();
            entity.HasIndex(item => item.CustomerId);
            entity.HasIndex(item => item.InstallationId);
            entity.HasOne<Domain.VendorCustomer>().WithMany()
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorInstallation>().WithMany()
                .HasForeignKey(item => item.InstallationId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorSignedLicenseEnvelope>(entity =>
        {
            entity.ToTable("VendorSignedLicenseEnvelopes", table =>
                table.HasCheckConstraint("CK_VendorSignedLicenseEnvelopes_Sequence", "[Sequence] >= 1"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.KeyId).HasMaxLength(128).IsRequired();
            entity.Property(item => item.Algorithm).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.EnvelopeJson).IsRequired();
            entity.Property(item => item.PayloadSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => new { item.LicenseId, item.Sequence }).IsUnique();
            entity.HasIndex(item => item.PayloadSha256);
            entity.HasOne<Domain.VendorLicense>()
                .WithMany()
                .HasForeignKey(item => item.LicenseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorSignedRevocationSnapshot>(entity =>
        {
            entity.ToTable("VendorSignedRevocationSnapshots", table =>
                table.HasCheckConstraint("CK_VendorSignedRevocationSnapshots_Sequence", "[Sequence] >= 1"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ListId).HasMaxLength(36).IsRequired();
            entity.Property(item => item.KeyId).HasMaxLength(128).IsRequired();
            entity.Property(item => item.Algorithm).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.EnvelopeJson).IsRequired();
            entity.Property(item => item.PayloadSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.Sequence).IsUnique();
            entity.HasIndex(item => item.ListId).IsUnique();
            entity.HasIndex(item => item.ApprovalRequestId).IsUnique();
            entity.HasIndex(item => item.TriggeringLicenseId).IsUnique();
            entity.HasOne<Domain.VendorApprovalRequest>()
                .WithMany()
                .HasForeignKey(item => item.ApprovalRequestId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorLicense>()
                .WithMany()
                .HasForeignKey(item => item.TriggeringLicenseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorSalesOrder>(entity =>
        {
            entity.ToTable("VendorSalesOrders", table =>
                table.HasCheckConstraint("CK_VendorSalesOrders_TotalAmount", "[TotalAmount] >= 0"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.OrderNumber).HasMaxLength(64).IsRequired();
            entity.Property(item => item.TotalAmount).HasPrecision(19, 4).IsRequired();
            entity.Property(item => item.CurrencyCode).HasMaxLength(3).IsUnicode(false).IsRequired();
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => new { item.CustomerId, item.OrderNumber }).IsUnique();
            entity.HasIndex(item => item.CustomerId);
            entity.HasIndex(item => item.DueAtUtc);
            entity.HasOne(item => item.Customer).WithMany()
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Contract).WithMany()
                .HasForeignKey(item => item.ContractId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorSalesOrderLine>(entity =>
        {
            entity.ToTable("VendorSalesOrderLines", table =>
            {
                table.HasCheckConstraint("CK_VendorSalesOrderLines_Quantity", "[Quantity] >= 1");
                table.HasCheckConstraint("CK_VendorSalesOrderLines_Amounts", "[UnitAmount] >= 0 AND [LineAmount] >= 0");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ProductCode).HasMaxLength(64).IsRequired();
            entity.Property(item => item.Description).HasMaxLength(500).IsRequired();
            entity.Property(item => item.UnitAmount).HasPrecision(19, 4).IsRequired();
            entity.Property(item => item.LineAmount).HasPrecision(19, 4).IsRequired();
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.HasIndex(item => item.OrderId);
            entity.HasOne(item => item.Order).WithMany(order => order.Lines)
                .HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Domain.VendorPaymentRecord>(entity =>
        {
            entity.ToTable("VendorPaymentRecords", table =>
            {
                table.HasCheckConstraint("CK_VendorPaymentRecords_Status",
                    "[Status] IN (N'Recorded', N'Verified', N'Rejected')");
                table.HasCheckConstraint("CK_VendorPaymentRecords_Amount", "[Amount] > 0");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Amount).HasPrecision(19, 4).IsRequired();
            entity.Property(item => item.CurrencyCode).HasMaxLength(3).IsUnicode(false).IsRequired();
            entity.Property(item => item.Method).HasMaxLength(32).IsRequired();
            entity.Property(item => item.ExternalReference).HasMaxLength(200);
            entity.Property(item => item.Status).HasMaxLength(16).IsRequired();
            entity.Property(item => item.RejectionReason).HasMaxLength(500);
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.OrderId);
            entity.HasIndex(item => new { item.Status, item.OrderId });
            entity.HasOne(item => item.Order).WithMany(order => order.Payments)
                .HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorLicenseAmendmentRequest>(entity =>
        {
            entity.ToTable("VendorLicenseAmendmentRequests", table =>
            {
                table.HasCheckConstraint("CK_VendorLicenseAmendmentRequests_Status",
                    "[Status] IN (N'Requested', N'PendingApproval', N'Issued', N'Delivered', N'Applied', N'Rejected', N'Failed')");
                table.HasCheckConstraint("CK_VendorLicenseAmendmentRequests_KindV3",
                    "[Kind] IN (N'maxCompanies', N'supportUpdates', N'v3Entitlements')");
                table.HasCheckConstraint("CK_VendorLicenseAmendmentRequests_V3Evidence",
                    "([Kind] <> N'v3Entitlements') OR " +
                    "([BaseSequence] IS NOT NULL AND [BaseSequence] >= 1 AND [BasePayloadSha256] IS NOT NULL AND " +
                    "[RequestedEntitlementsJson] IS NOT NULL AND [Reason] IS NOT NULL AND LEN(LTRIM([Reason])) > 0)");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Kind).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.FailureCode).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.BaseSequence);
            entity.Property(item => item.RequestedEntitlementsJson);
            entity.Property(item => item.Reason).HasMaxLength(500);
            entity.Property(item => item.IdempotencyKey).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.IdempotencyFingerprint).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            entity.Property(item => item.BasePayloadSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            // Delivery/acknowledgement metadata (S-B, #393): digests, stable outcome codes and
            // timestamps only — the full acknowledgement envelope is never persisted.
            entity.Property(item => item.DeliveredNonce).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.DeliveredPayloadSha256).HasMaxLength(64).IsUnicode(false);
            // Delivery-time identity binding: the ACK validates against these, not the live rows.
            entity.Property(item => item.DeliveredCustomerNumber).HasMaxLength(32);
            entity.Property(item => item.DeliveredInstallationCode).HasMaxLength(64);
            entity.Property(item => item.AcknowledgementSha256).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.AcknowledgementKeyId).HasMaxLength(128).IsUnicode(false);
            entity.Property(item => item.AcknowledgementResult).HasMaxLength(32).IsUnicode(false);
            entity.Property(item => item.AcknowledgementErrorCode).HasMaxLength(128).IsUnicode(false);
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.UpdatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.OrderLineId).IsUnique().HasFilter("[Status] IN ('Requested', 'PendingApproval', 'Issued', 'Delivered')");
            entity.HasIndex(item => item.LicenseId);
            entity.HasIndex(item => item.CustomerId);
            entity.HasIndex(item => item.OrderId);
            entity.HasIndex(item => item.ApprovalRequestId);
            entity.HasIndex(item => item.IdempotencyKey).IsUnique()
                .HasFilter("[IdempotencyKey] IS NOT NULL");
            entity.HasOne(item => item.IssuedEnvelope).WithMany()
                .HasForeignKey(item => item.IssuedEnvelopeId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.OrderLine).WithMany()
                .HasForeignKey(item => item.OrderLineId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Order).WithMany()
                .HasForeignKey(item => item.OrderId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.Customer).WithMany()
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne(item => item.License).WithMany()
                .HasForeignKey(item => item.LicenseId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorCustomerSetup>(entity =>
        {
            entity.ToTable("VendorCustomerSetups", table =>
            {
                table.HasCheckConstraint("CK_VendorCustomerSetups_Status",
                    "[Status] IN (N'InProgress', N'Completed', N'Cancelled')");
                table.HasCheckConstraint("CK_VendorCustomerSetups_CurrentStep",
                    "[CurrentStep] >= 1 AND [CurrentStep] <= 8");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Status).HasMaxLength(16).IsRequired();
            entity.Property(item => item.CurrentStep).IsRequired();
            entity.Property(item => item.ContractSkipped).IsRequired();
            entity.Property(item => item.CreatedAtUtc).HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.UpdatedAtUtc).IsRequired();
            entity.Property(item => item.RowVersion).IsRowVersion();
            // At most one open setup per customer; a new one is allowed after completion/cancellation.
            entity.HasIndex(item => item.CustomerId).IsUnique().HasFilter("[Status] = N'InProgress'");
            entity.HasIndex(item => new { item.CustomerId, item.Status, item.CreatedAtUtc });
            entity.HasIndex(item => item.ContractId);
            entity.HasIndex(item => item.LicenseId);
            entity.HasIndex(item => item.InstallationId);
            entity.HasIndex(item => item.ProvisioningRequestId);
            entity.HasOne<Domain.VendorCustomer>().WithMany()
                .HasForeignKey(item => item.CustomerId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorContract>().WithMany()
                .HasForeignKey(item => item.ContractId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorLicense>().WithMany()
                .HasForeignKey(item => item.LicenseId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorInstallation>().WithMany()
                .HasForeignKey(item => item.InstallationId).OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorProvisioningRequest>().WithMany()
                .HasForeignKey(item => item.ProvisioningRequestId).OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorApprovalRequest>(entity =>
        {
            entity.ToTable("VendorApprovalRequests");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ResourceType).HasMaxLength(30).IsRequired();
            entity.Property(item => item.TargetStatus).HasMaxLength(20).IsRequired();
            entity.Property(item => item.ExpectedResourceRowVersion).HasColumnType("binary(8)").IsRequired();
            entity.Property(item => item.Status).HasMaxLength(20).IsRequired();
            entity.Property(item => item.ReviewComment).HasMaxLength(500);
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => new { item.ResourceType, item.ResourceId })
                .IsUnique()
                .HasFilter("[Status] = N'Pending'");
            entity.HasIndex(item => new { item.Status, item.RequestedAtUtc });
            entity.HasIndex(item => item.RequestedByUserId);
            entity.HasIndex(item => item.ReviewedByUserId);
        });

        builder.Entity<VendorAuditEvent>(entity =>
        {
            entity.ToTable("VendorAuditEvents");
            entity.HasKey(auditEvent => auditEvent.Id);
            entity.Property(auditEvent => auditEvent.ActionCode).HasMaxLength(100).IsRequired();
            entity.Property(auditEvent => auditEvent.HashVersion).HasDefaultValue(1).IsRequired();
            entity.Property(auditEvent => auditEvent.SubjectType).HasMaxLength(100);
            entity.Property(auditEvent => auditEvent.SubjectId).HasMaxLength(200);
            entity.Property(auditEvent => auditEvent.CorrelationId).HasMaxLength(100);
            entity.Property(auditEvent => auditEvent.MetadataJson).HasMaxLength(4000);
            entity.Property(auditEvent => auditEvent.PreviousHash)
                .HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(auditEvent => auditEvent.EventHash)
                .HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.HasIndex(auditEvent => auditEvent.OccurredAtUtc);
            entity.HasIndex(auditEvent => auditEvent.ActorUserId);
            entity.HasIndex(auditEvent => auditEvent.ActionCode);
            entity.HasIndex(auditEvent => auditEvent.PreviousHash).IsUnique();
            entity.HasIndex(auditEvent => auditEvent.EventHash).IsUnique();
            entity.Property(auditEvent => auditEvent.OccurredAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
        });

        builder.Entity<VendorTotpAuthenticator>(entity =>
        {
            entity.ToTable("VendorTotpAuthenticators");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.DeviceName).HasMaxLength(100).IsRequired();
            entity.Property(item => item.ProtectedSecret).HasMaxLength(512).IsRequired();
            entity.Property(item => item.IsEnabled).HasDefaultValue(true).IsRequired();
            entity.Property(item => item.CreatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.UserId);
            entity.HasIndex(item => new { item.UserId, item.DeviceName })
                .IsUnique()
                .HasFilter("[IsEnabled] = 1");
            entity.HasOne<VendorAdminUser>()
                .WithMany()
                .HasForeignKey(item => item.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<VendorAccountLockoutEvent>(entity =>
        {
            entity.ToTable("VendorAccountLockoutEvents");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.UserNameSnapshot).HasMaxLength(256).IsRequired();
            entity.Property(item => item.ReasonCode).HasMaxLength(64).IsUnicode(false).IsRequired();
            entity.Property(item => item.AuthMethod).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.ClientIpMasked).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.DeviceSummary).HasMaxLength(160);
            entity.Property(item => item.UnlockMethod).HasMaxLength(32).IsUnicode(false);
            entity.Property(item => item.UnlockReason).HasMaxLength(300);
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.UserId);
            entity.HasIndex(item => item.StartedAtUtc);
            entity.HasIndex(item => new { item.UserId, item.StartedAtUtc });
            entity.HasOne<VendorAdminUser>()
                .WithMany()
                .HasForeignKey(item => item.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<VendorAdminSession>(entity =>
        {
            entity.ToTable("VendorAdminSessions");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.AuthMethod).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.ClientIpMasked).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.BrowserSummary).HasMaxLength(160);
            entity.Property(item => item.CreatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RevokeReason).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.UserId);
            entity.HasIndex(item => new { item.UserId, item.RevokedAtUtc, item.ExpiresAtUtc });
            entity.HasOne<VendorAdminUser>()
                .WithMany()
                .HasForeignKey(item => item.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<VendorRecoveryChallenge>(entity =>
        {
            entity.ToTable("VendorRecoveryChallenges");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Channel).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.CodeHashSha256)
                .HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(item => item.CodeSaltHex)
                .HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(item => item.IssuedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.ClientIpMasked).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.UserId);
            entity.HasIndex(item => new { item.UserId, item.Channel, item.ConsumedAtUtc, item.RevokedAtUtc });
            entity.HasOne<VendorAdminUser>()
                .WithMany()
                .HasForeignKey(item => item.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<VendorSmtpConfiguration>(entity =>
        {
            entity.ToTable("VendorSmtpConfigurations");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.ConfigKey).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.SmtpHost).HasMaxLength(255).IsRequired();
            entity.Property(item => item.SecurityMode).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.UserName).HasMaxLength(256);
            entity.Property(item => item.ProtectedPassword).HasMaxLength(1024);
            entity.Property(item => item.FromAddress).HasMaxLength(256).IsRequired();
            entity.Property(item => item.FromDisplayName).HasMaxLength(120).IsRequired();
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.ConfigKey).IsUnique();
        });

        builder.Entity<VendorEmailDeliveryLog>(entity =>
        {
            entity.ToTable("VendorEmailDeliveryLogs");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.CreatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.Category).HasMaxLength(40).IsUnicode(false).IsRequired();
            entity.Property(item => item.RecipientMasked).HasMaxLength(160).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(24).IsUnicode(false).IsRequired();
            entity.Property(item => item.ErrorCode).HasMaxLength(120).IsUnicode(false);
            entity.Property(item => item.CorrelationId).HasMaxLength(100);
            entity.HasIndex(item => item.Category);
            entity.HasIndex(item => item.CreatedAtUtc);
        });

        builder.Entity<Domain.VendorOperationalCommand>(entity =>
        {
            entity.ToTable("VendorOperationalCommands", table =>
            {
                table.HasCheckConstraint("CK_VendorOperationalCommands_Action",
                    "[Action] IN (N'lock', N'unlock')");
                table.HasCheckConstraint("CK_VendorOperationalCommands_ExportCount",
                    "[ExportCount] >= 0");
                table.HasCheckConstraint("CK_VendorOperationalCommands_Sequence",
                    "[Sequence] >= 1");
                table.HasCheckConstraint("CK_VendorOperationalCommands_Status",
                    "[Status] IN (N'Issued', N'Delivered', N'Expired', N'Superseded', N'Applied', N'Acknowledged', N'Rejected', N'Failed')");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.CommandId).HasMaxLength(36).IsUnicode(false).IsRequired();
            entity.Property(item => item.CustomerReference).HasMaxLength(128).IsRequired();
            entity.Property(item => item.InstallationCode).HasMaxLength(128).IsRequired();
            entity.Property(item => item.CompanyReference).HasMaxLength(128);
            entity.Property(item => item.Action).HasMaxLength(16).IsUnicode(false).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.ReasonCode).HasMaxLength(64).IsUnicode(false).IsRequired();
            entity.Property(item => item.ReasonNote).HasMaxLength(500);
            entity.Property(item => item.ReferenceDocument).HasMaxLength(200);
            entity.Property(item => item.Nonce).HasMaxLength(128).IsUnicode(false).IsRequired();
            entity.Property(item => item.PayloadJson).IsRequired();
            entity.Property(item => item.PayloadSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(item => item.KeyId).HasMaxLength(64).IsUnicode(false).IsRequired();
            entity.Property(item => item.Algorithm).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.SignatureBase64).HasMaxLength(256).IsUnicode(false).IsRequired();
            entity.Property(item => item.EnvelopeJson).IsRequired();
            entity.Property(item => item.IssuedByUserName).HasMaxLength(256).IsRequired();
            entity.Property(item => item.ExportCount).HasDefaultValue(0);
            entity.Property(item => item.AcknowledgementTenantId).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.AcknowledgementKeyId).HasMaxLength(128).IsUnicode(false);
            entity.Property(item => item.AcknowledgementResult).HasMaxLength(32).IsUnicode(false);
            entity.Property(item => item.AcknowledgementErrorCode).HasMaxLength(64).IsUnicode(false);
            entity.Property(item => item.AcknowledgementDigest).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            entity.Property(item => item.AcknowledgementEnvelopeJson);
            entity.Property(item => item.CreatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.UpdatedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.RowVersion).IsRowVersion();

            entity.HasIndex(item => item.CommandId).IsUnique();
            entity.HasIndex(item => item.AcknowledgementId)
                .IsUnique()
                .HasFilter("[AcknowledgementId] IS NOT NULL");
            entity.HasIndex(item => new { item.InstallationId, item.Sequence }).IsUnique();
            entity.HasIndex(item => new { item.InstallationId, item.Nonce }).IsUnique();
            entity.HasIndex(item => item.CustomerId);
            entity.HasIndex(item => item.LicenseId);
            entity.HasIndex(item => new { item.Status, item.IssuedAtUtc });
            entity.HasIndex(item => item.ExpiresAtUtc);

            entity.HasOne<Domain.VendorCustomer>()
                .WithMany()
                .HasForeignKey(item => item.CustomerId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorInstallation>()
                .WithMany()
                .HasForeignKey(item => item.InstallationId)
                .OnDelete(DeleteBehavior.Restrict);
            entity.HasOne<Domain.VendorLicense>()
                .WithMany()
                .HasForeignKey(item => item.LicenseId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        builder.Entity<Domain.VendorOperationalCommandHistory>(entity =>
        {
            entity.ToTable("VendorOperationalCommandHistories", table =>
            {
                table.HasCheckConstraint("CK_VendorOperationalCommandHistories_EventType",
                    "[EventType] IN (N'Issued', N'Exported', N'Delivered', N'Superseded', N'Expired', N'Applied', N'Acknowledged', N'Rejected', N'Failed', N'AcknowledgementRejected')");
            });
            entity.HasKey(item => item.Id);
            entity.Property(item => item.EventType).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.FromStatus).HasMaxLength(32).IsUnicode(false);
            entity.Property(item => item.ToStatus).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.ActorUserName).HasMaxLength(256);
            entity.Property(item => item.Note).HasMaxLength(500);
            entity.Property(item => item.CorrelationId).HasMaxLength(100).IsUnicode(false);
            entity.Property(item => item.OccurredAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");

            entity.HasIndex(item => new { item.OperationalCommandId, item.OccurredAtUtc });

            entity.HasOne<Domain.VendorOperationalCommand>()
                .WithMany()
                .HasForeignKey(item => item.OperationalCommandId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        // Versioned installation registration baseline (PR #991 contract implementation). The
        // filtered unique index guarantees at most one authoritative Current baseline per
        // installation, so the atomic first-server registration is enforced by the database
        // itself, not only by application logic.
        builder.Entity<Domain.VendorInstallationRegistration>(entity =>
        {
            entity.ToTable("VendorInstallationRegistrations", table =>
                table.HasCheckConstraint("CK_VendorInstallationRegistrations_Status",
                        "[Status] IN (N'Current', N'Superseded', N'PendingReview', N'Rejected') AND " +
                        "[Decision] IN (N'Accepted', N'PendingReview', N'Rejected') AND " +
                        "[AssuranceLevel] IN (N'HardwareTpm', N'SoftwareProtected') AND " +
                        "[MachineKind] IN (N'Dedicated', N'Cloud') AND [BaselineVersion] >= 1"));
            entity.HasKey(item => item.Id);
            entity.Property(item => item.CustomerReference).HasMaxLength(128).IsUnicode(true).IsRequired();
            entity.Property(item => item.InstallationId).HasMaxLength(128).IsUnicode(false).IsRequired();
            entity.Property(item => item.Status).HasMaxLength(16).IsUnicode(false).IsRequired();
            entity.Property(item => item.Decision).HasMaxLength(16).IsUnicode(false).IsRequired();
            entity.Property(item => item.ErrorCode).HasMaxLength(128).IsUnicode(false);
            entity.Property(item => item.VendorInstallationReference).HasMaxLength(128).IsUnicode(false);
            entity.Property(item => item.KeyId).HasMaxLength(128).IsUnicode(true).IsRequired();
            entity.Property(item => item.KeyVersion).IsRequired();
            entity.Property(item => item.PublicKeyFingerprintSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            // "SoftwareProtected" is 17 characters; keep a safe margin so both assurance values persist.
            entity.Property(item => item.AssuranceLevel).HasMaxLength(32).IsUnicode(false).IsRequired();
            entity.Property(item => item.ProviderName).HasMaxLength(64).IsUnicode(false).IsRequired();
            entity.Property(item => item.MachineKind).HasMaxLength(16).IsUnicode(false).IsRequired();
            // The contract allows 256 characters for CloudProvider and it can be non-ASCII.
            entity.Property(item => item.CloudProvider).HasMaxLength(256).IsUnicode(true);
            entity.Property(item => item.HardwareProfileJson).IsRequired();
            entity.Property(item => item.HardwareProfileSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(item => item.SoftwareProfileJson).IsRequired();
            entity.Property(item => item.ProductCode).HasMaxLength(64).IsUnicode(false).IsRequired();
            entity.Property(item => item.ProductVersion).HasMaxLength(128).IsUnicode(true).IsRequired();
            // RequestId is a signed identifier: replay/conflict decisions must use ordinal equality,
            // not the database's case-insensitive default collation (Req-A vs req-a must not collide).
            entity.Property(item => item.RequestId).HasMaxLength(128).IsUnicode(true).IsRequired()
                .UseCollation("Latin1_General_100_BIN2");
            entity.Property(item => item.RegisteredAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.Property(item => item.UpdatedAtUtc).IsRequired();
            entity.Property(item => item.RowVersion).IsRowVersion();
            entity.HasIndex(item => item.InstallationId).IsUnique()
                // A varchar literal is required: an nvarchar constant (N'Current') has higher type
                // precedence and SQL Server refuses the filtered index (verified on real SQL Server).
                .HasFilter("[Status] = 'Current'");
            entity.HasIndex(item => item.CustomerReference);
            entity.HasIndex(item => item.InstallationId);
            entity.HasIndex(item => item.HardwareProfileSha256);
            entity.HasIndex(item => item.RequestId).IsUnique();
        });

        // Replay-protection registry of consumed registration requests: RequestId is the idempotency
        // key, Nonce must never repeat, and the stored signed response is replayed byte-identically.
        builder.Entity<Domain.VendorInstallationRegistrationConsumedRequest>(entity =>
        {
            entity.ToTable("VendorInstallationRegistrationConsumedRequests");
            entity.HasKey(item => item.RequestId);
            entity.Property(item => item.RequestId).HasMaxLength(128).IsUnicode(true).IsRequired()
                .UseCollation("Latin1_General_100_BIN2");
            entity.Property(item => item.Nonce).HasMaxLength(128).IsUnicode(false).IsRequired();
            entity.Property(item => item.RequestJsonSha256).HasMaxLength(64).IsUnicode(false).IsFixedLength().IsRequired();
            entity.Property(item => item.InstallationId).HasMaxLength(128).IsUnicode(false).IsRequired();
            entity.Property(item => item.CustomerReference).HasMaxLength(128).IsUnicode(true).IsRequired();
            entity.Property(item => item.Decision).HasMaxLength(16).IsUnicode(false).IsRequired();
            entity.Property(item => item.ResponseJson).IsRequired();
            entity.Property(item => item.SignatureBase64).HasMaxLength(128).IsUnicode(false).IsRequired();
            entity.Property(item => item.ResponseKeyId).HasMaxLength(128).IsUnicode(true).IsRequired();
            entity.Property(item => item.ConsumedAtUtc)
                .HasDefaultValueSql("CONVERT(datetimeoffset, SYSUTCDATETIME())");
            entity.HasIndex(item => item.Nonce).IsUnique();
            entity.HasIndex(item => item.InstallationId);
        });
    }
}
