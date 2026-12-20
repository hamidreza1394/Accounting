using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Data.Configurations;

internal sealed class AccountingScopeConfiguration
	: IEntityTypeConfiguration<Domain.AccountingScope>
{
	public void Configure(EntityTypeBuilder<Domain.AccountingScope> builder)
	{
		builder.ToTable("AccountingScopes");
		builder.HasKey(scope => scope.Id);

		builder.Property(scope => scope.ScopeReference)
			.HasMaxLength(128)
			.IsUnicode(false)
			.UseCollation("Latin1_General_100_BIN2")
			.IsRequired();
		builder.Property(scope => scope.SubjectReference)
			.HasMaxLength(128)
			.IsUnicode(false)
			.IsRequired();
		builder.Property(scope => scope.Kind)
			.IsRequired();
		builder.Property(scope => scope.InstallationId)
			.HasMaxLength(128)
			.IsUnicode(false)
			.IsRequired();
		builder.Property(scope => scope.TenantId)
			.IsRequired();
		builder.Property(scope => scope.CreatedAtUtc)
			.IsRequired();
		builder.Property(scope => scope.RowVersion)
			.IsRowVersion();

		// The tenant is server-resolved (D-087) and mandatory for every kind; an Individual scope
		// without a tenant is refused at the provisioning boundary, never stored.
		builder.HasOne<Domain.Tenant>()
			.WithMany()
			.HasForeignKey(scope => scope.TenantId)
			.OnDelete(DeleteBehavior.Restrict);

		// One row per opaque scope reference: idempotent provisioning and, together with the store's
		// unique-violation reconciliation, a two-install race never creates two scopes.
		builder.HasIndex(scope => scope.ScopeReference)
			.IsUnique();
		builder.HasIndex(scope => new { scope.TenantId, scope.Kind });
	}
}
