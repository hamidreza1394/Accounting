using Microsoft.EntityFrameworkCore;

namespace Data;

/// <summary>
/// The EF Core <see cref="DbContext" /> of the Farano accounting application.
/// </summary>
/// <remarks>
/// <para>
/// This context is intentionally free of side effects: it never creates, alters or drops
/// the database schema. Schema management is fully owned by EF Core migrations that live in
/// <c>Infrastructure/Persistence/Migrations</c> and are applied with
/// <c>dotnet ef database update</c> (or the <c>--migrate</c> switch of the server).
/// </para>
/// <para>
/// Do not reintroduce <c>Database.EnsureCreated()</c> here. <c>EnsureCreated()</c> bypasses
/// the migration history table, so it silently produces a schema that is unknown to
/// <c>__EFMigrationsHistory</c> and makes every later <c>dotnet ef database update</c> fail.
/// </para>
/// </remarks>
public class DatabaseContext : Microsoft.EntityFrameworkCore.DbContext
{
#pragma warning disable CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
        public DatabaseContext
#pragma warning restore CS8618 // Non-nullable field must contain a non-null value when exiting constructor. Consider declaring as nullable.
                (Microsoft.EntityFrameworkCore.DbContextOptions<DatabaseContext> options) : base(options: options)
        {
                // No schema mutation here on purpose. See the remarks on the class.
        }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.Role> Roles { get; set; }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.User> Users { get; set; }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.Page> Pages { get; set; }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.LoginLog> LoginLogs { get; set; }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.MenuItem> MenuItems { get; set; }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.Permission> Permissions { get; set; }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.PageCategory> PageCategories { get; set; }

        public Microsoft.EntityFrameworkCore.DbSet<Domain.ApplicationHandler> ApplicationHandlers { get; set; }

    public Microsoft.EntityFrameworkCore.DbSet<Domain.Tenant> Tenants { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.Company> Companies { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UserCompanyMembership> UserCompanyMemberships { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyMembershipRequest> CompanyMembershipRequests { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.FiscalPeriod> FiscalPeriods { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyRole> CompanyRoles { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyModuleActivation> CompanyModuleActivations { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.AccountingScope> AccountingScopes { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.PermissionDefinition> PermissionDefinitions { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyRolePermission> CompanyRolePermissions { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.SecurityAuditEvent> SecurityAuditEvents { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.ProvisioningRequestClaim> ProvisioningRequestClaims { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CustomerOfflineRevocationState> CustomerOfflineRevocationStates { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InstallationIdentity> InstallationIdentities { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InstalledLicense> InstalledLicenses { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanySetupRecord> CompanySetupRecords { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.VendorOperationalCommandInbox> VendorOperationalCommandInbox { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CorporateGroup> CorporateGroups { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CorporateGroupMember> CorporateGroupMembers { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.OwnershipRelationship> OwnershipRelationships { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.ConsolidationProfile> ConsolidationProfiles { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.ConsolidationRun> ConsolidationRuns { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.ConsolidationRunCompany> ConsolidationRunCompanies { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyOrganizationalUnit> CompanyOrganizationalUnits { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyPosition> CompanyPositions { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryCodingSettings> InventoryCodingSettings { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryPrintTemplate> InventoryPrintTemplates { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryListLayout> InventoryListLayouts { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryTaxId> InventoryTaxIds { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryRegion> InventoryRegions { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenter> StorageCenters { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterDock> StorageCenterDocks { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.Warehouse> Warehouses { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterDockWarehouse> StorageCenterDockWarehouses { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterNote> StorageCenterNotes { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterMessage> StorageCenterMessages { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterAttachment> StorageCenterAttachments { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterPeriodSettings> StorageCenterPeriodSettings { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterDockPeriodSettings> StorageCenterDockPeriodSettings { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.WarehousePeriodSettings> WarehousePeriodSettings { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.WarehouseCenterPeriodAssignment> WarehouseCenterPeriodAssignments { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.WarehouseItemPeriodSettings> WarehouseItemPeriodSettings { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StorageCenterDockWarehousePeriodLink> StorageCenterDockWarehousePeriodLinks { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryWarehouseType> InventoryWarehouseTypes { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.WarehouseItem> WarehouseItems { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.WarehouseNote> WarehouseNotes { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.WarehouseMessage> WarehouseMessages { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.WarehouseAttachment> WarehouseAttachments { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UnitOfMeasure> UnitsOfMeasure { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UnitOfMeasureVersion> UnitOfMeasureVersions { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryGoodsGroup> InventoryGoodsGroups { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryGoodsItem> InventoryGoodsItems { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryGoodsLookup> InventoryGoodsLookups { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UnitOfMeasureUpload> UnitOfMeasureUploads { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.InventoryGoodsFile> InventoryGoodsFiles { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UnitOfMeasureNote> UnitOfMeasureNotes { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UnitOfMeasureMessage> UnitOfMeasureMessages { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UnitOfMeasureAttachment> UnitOfMeasureAttachments { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyEmployee> CompanyEmployees { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyEmployeeAssignment> CompanyEmployeeAssignments { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.CompanyEmployeePhoto> CompanyEmployeePhotos { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.StoredFile> StoredFiles { get; set; }
    public Microsoft.EntityFrameworkCore.DbSet<Domain.UserSession> UserSessions { get; set; }

        private int _auditTenantBackfillDepth;
        private int _vendorCommandExecutionDepth;

        /// <summary>
        /// Opens a narrow internal scope used exclusively by <c>VendorOperationalCommandConsumer</c>
        /// (stage 2/3) to record execution outcomes, superseding of older unapplied rows, and signed
        /// ACK v2 metadata. Immutable command identity, sequence, nonce, action, digest and deletion
        /// remain strictly forbidden.
        /// </summary>
        public System.IDisposable BeginVendorCommandExecutionScope()
        {
                _vendorCommandExecutionDepth++;
                return new VendorCommandExecutionLease(this);
        }

        private sealed class VendorCommandExecutionLease(DatabaseContext owner) : System.IDisposable
        {
                private int _disposed;
                public void Dispose()
                {
                        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
                        {
                                owner._vendorCommandExecutionDepth--;
                        }
                }
        }

        /// <summary>
        /// Opens a narrow internal scope used exclusively by <c>TenantManifestBackfillService</c> (D-092)
        /// to populate <c>SecurityAuditEvent.TenantId</c> where it was previously <c>null</c>. Every other
        /// modification or deletion of an existing audit row remains forbidden.
        /// </summary>
        public System.IDisposable BeginAuditTenantBackfillScope()
        {
                _auditTenantBackfillDepth++;
                return new AuditTenantBackfillLease(this);
        }

        private sealed class AuditTenantBackfillLease(DatabaseContext owner) : System.IDisposable
        {
                private int _disposed;
                public void Dispose()
                {
                        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) == 0)
                        {
                                owner._auditTenantBackfillDepth--;
                        }
                }
        }

        /// <summary>
        /// D-088 (OD-1 item 3): security audit events are append-only through the application. A change or
        /// removal of an existing audit row is refused here for every caller, including the installation
        /// administrator. (A database-level guard would need a schema change and is a separate decision.)
        /// </summary>
        private void EnsureAuditEventsAreAppendOnly()
        {
                foreach (var entry in ChangeTracker.Entries<Domain.SecurityAuditEvent>())
                {
                        if (entry.State == Microsoft.EntityFrameworkCore.EntityState.Deleted)
                        {
                                throw new InvalidOperationException("Security audit events are append-only.");
                        }

                        if (entry.State == Microsoft.EntityFrameworkCore.EntityState.Modified)
                        {
                                var isBackfillingNullTenantOnly = _auditTenantBackfillDepth > 0
                                        && entry.Properties.Where(p => p.IsModified).All(p => p.Metadata.Name == nameof(Domain.SecurityAuditEvent.TenantId))
                                        && entry.Property(x => x.TenantId).OriginalValue is null;

                                if (!isBackfillingNullTenantOnly)
                                {
                                        throw new InvalidOperationException("Security audit events are append-only.");
                                }
                        }
                }
        }


        /// <summary>
        /// The Vendor operational command inbox (D-131/D-134) is an append-only record of what an
        /// installation accepted. A stored command is replayed from its row, so mutating or deleting
        /// it would change history: the consumer only ever inserts, and any other change fails here
        /// instead of silently rewriting the decision record.
        /// </summary>
        private static readonly System.Collections.Generic.HashSet<string> AllowedVendorCommandExecutionColumns =
                new(System.StringComparer.Ordinal)
                {
                        nameof(Domain.VendorOperationalCommandInbox.State),
                        nameof(Domain.VendorOperationalCommandInbox.AppliedAtUtc),
                        nameof(Domain.VendorOperationalCommandInbox.ProcessingStartedAtUtc),
                        nameof(Domain.VendorOperationalCommandInbox.ProcessingCompletedAtUtc),
                        nameof(Domain.VendorOperationalCommandInbox.ProcessingMilliseconds),
                        nameof(Domain.VendorOperationalCommandInbox.ExecutionErrorCode),
                        nameof(Domain.VendorOperationalCommandInbox.AcknowledgementId),
                        nameof(Domain.VendorOperationalCommandInbox.AcknowledgementSigningKeyId),
                        nameof(Domain.VendorOperationalCommandInbox.AcknowledgementResult),
                        nameof(Domain.VendorOperationalCommandInbox.AcknowledgementEnvelopeJson)
                };

        private void EnsureVendorCommandInboxIsAppendOnly()
        {
                foreach (var entry in ChangeTracker.Entries<Domain.VendorOperationalCommandInbox>())
                {
                        if (entry.State == Microsoft.EntityFrameworkCore.EntityState.Deleted)
                        {
                                throw new InvalidOperationException("Vendor operational command inbox rows are append-only.");
                        }

                        if (entry.State == Microsoft.EntityFrameworkCore.EntityState.Modified)
                        {
                                var isControlledExecutionUpdate = _vendorCommandExecutionDepth > 0
                                        && entry.Properties
                                                .Where(p => p.IsModified)
                                                .All(p => AllowedVendorCommandExecutionColumns.Contains(p.Metadata.Name));

                                if (!isControlledExecutionUpdate)
                                {
                                        throw new InvalidOperationException("Vendor operational command inbox rows are append-only.");
                                }
                        }
                }
        }

        private System.Collections.Generic.IReadOnlyDictionary<System.Guid, System.Guid?> SyncAddedCompanyOwnedTenantIds()
        {
                var neededCompanyIds = new System.Collections.Generic.HashSet<System.Guid>();
                var trackedCompanyTenants = new System.Collections.Generic.Dictionary<System.Guid, System.Guid?>();

                foreach (var companyEntry in ChangeTracker.Entries<Domain.Company>())
                {
                        if (companyEntry.State != Microsoft.EntityFrameworkCore.EntityState.Detached
                                && companyEntry.State != Microsoft.EntityFrameworkCore.EntityState.Deleted)
                        {
                                trackedCompanyTenants[companyEntry.Entity.Id] = companyEntry.Entity.TenantId;
                        }
                }

                foreach (var entry in ChangeTracker.Entries())
                {
                        var requiresCompanyLookup = entry.State == Microsoft.EntityFrameworkCore.EntityState.Added
                                || (entry.State == Microsoft.EntityFrameworkCore.EntityState.Modified
                                        && entry.Entity is Domain.CompanyModuleActivation);
                        if (!requiresCompanyLookup)
                                continue;

                        if (TryGetCompanyIdOfOwnedEntity(entry.Entity, out var companyId)
                                && companyId != System.Guid.Empty
                                && !trackedCompanyTenants.ContainsKey(companyId))
                        {
                                neededCompanyIds.Add(companyId);
                        }
                }

                if (neededCompanyIds.Count > 0)
                {
                        var loaded = Companies
                                .AsNoTracking()
                                .Where(c => neededCompanyIds.Contains(c.Id))
                                .Select(c => new { c.Id, c.TenantId })
                                .ToList();
                        foreach (var item in loaded)
                        {
                                trackedCompanyTenants[item.Id] = item.TenantId;
                        }
                }

                ApplySyncedTenantIds(trackedCompanyTenants);
                return trackedCompanyTenants;
        }

        private async System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyDictionary<System.Guid, System.Guid?>> SyncAddedCompanyOwnedTenantIdsAsync(
                System.Threading.CancellationToken cancellationToken)
        {
                var neededCompanyIds = new System.Collections.Generic.HashSet<System.Guid>();
                var trackedCompanyTenants = new System.Collections.Generic.Dictionary<System.Guid, System.Guid?>();

                foreach (var companyEntry in ChangeTracker.Entries<Domain.Company>())
                {
                        if (companyEntry.State != Microsoft.EntityFrameworkCore.EntityState.Detached
                                && companyEntry.State != Microsoft.EntityFrameworkCore.EntityState.Deleted)
                        {
                                trackedCompanyTenants[companyEntry.Entity.Id] = companyEntry.Entity.TenantId;
                        }
                }

                foreach (var entry in ChangeTracker.Entries())
                {
                        var requiresCompanyLookup = entry.State == Microsoft.EntityFrameworkCore.EntityState.Added
                                || (entry.State == Microsoft.EntityFrameworkCore.EntityState.Modified
                                        && entry.Entity is Domain.CompanyModuleActivation);
                        if (!requiresCompanyLookup)
                                continue;

                        if (TryGetCompanyIdOfOwnedEntity(entry.Entity, out var companyId)
                                && companyId != System.Guid.Empty
                                && !trackedCompanyTenants.ContainsKey(companyId))
                        {
                                neededCompanyIds.Add(companyId);
                        }
                }

                if (neededCompanyIds.Count > 0)
                {
                        var loaded = await Companies
                                .AsNoTracking()
                                .Where(c => neededCompanyIds.Contains(c.Id))
                                .Select(c => new { c.Id, c.TenantId })
                                .ToListAsync(cancellationToken);
                        foreach (var item in loaded)
                        {
                                trackedCompanyTenants[item.Id] = item.TenantId;
                        }
                }

                ApplySyncedTenantIds(trackedCompanyTenants);
                return trackedCompanyTenants;
        }

        private void ApplySyncedTenantIds(
                System.Collections.Generic.IReadOnlyDictionary<System.Guid, System.Guid?> companyTenants)
        {
                foreach (var entry in ChangeTracker.Entries())
                {
                        if (entry.State != Microsoft.EntityFrameworkCore.EntityState.Added)
                                continue;

                        if (!TryGetCompanyIdOfOwnedEntity(entry.Entity, out var companyId) ||
                            !companyTenants.TryGetValue(companyId, out var expectedTenantId) ||
                            expectedTenantId is null)
                        {
                                continue;
                        }

                        var currentTenantId = GetOwnedEntityTenantId(entry.Entity);
                        if (currentTenantId is null)
                        {
                                SetOwnedEntityTenantId(entry.Entity, expectedTenantId);
                        }
                        else if (currentTenantId != expectedTenantId)
                        {
                                throw new InvalidOperationException(
                                        $"Entity '{entry.Entity.GetType().Name}' declares TenantId '{currentTenantId}' but Company '{companyId}' belongs to Tenant '{expectedTenantId}'.");
                        }
                }
        }

        private void EnsureCompanyModuleActivationsAreValid(
                System.Collections.Generic.IReadOnlyDictionary<System.Guid, System.Guid?> companyTenants)
        {
                foreach (var entry in ChangeTracker.Entries<Domain.CompanyModuleActivation>())
                {
                        if (entry.State is not (Microsoft.EntityFrameworkCore.EntityState.Added
                                or Microsoft.EntityFrameworkCore.EntityState.Modified))
                        {
                                continue;
                        }

                        var entity = entry.Entity;
                        var effectiveCompanyId = entity.CompanyId != System.Guid.Empty
                                ? entity.CompanyId
                                : entity.Company?.Id ?? System.Guid.Empty;

                        if (entry.State == Microsoft.EntityFrameworkCore.EntityState.Modified)
                        {
                                if (entry.Property(x => x.CompanyId).IsModified ||
                                    entry.Property(x => x.SubsystemCode).IsModified ||
                                    entry.Property(x => x.CreatedAtUtc).IsModified)
                                {
                                        throw new InvalidOperationException(
                                                "CompanyModuleActivation identity columns (CompanyId, SubsystemCode, CreatedAtUtc) are immutable.");
                                }

                                if (entry.Property(x => x.TenantId).IsModified)
                                {
                                        if (entry.Property(x => x.TenantId).OriginalValue is not null)
                                        {
                                                throw new InvalidOperationException(
                                                        "CompanyModuleActivation TenantId cannot be reassigned once populated.");
                                        }

                                        if (!companyTenants.TryGetValue(effectiveCompanyId, out var expectedModifiedTenantId) ||
                                            entity.TenantId != expectedModifiedTenantId)
                                        {
                                                throw new InvalidOperationException(
                                                        $"Entity 'CompanyModuleActivation' declares TenantId '{entity.TenantId}' but Company '{effectiveCompanyId}' belongs to Tenant '{expectedModifiedTenantId}'.");
                                        }
                                }
                        }
                        else if (entity.TenantId is not null)
                        {
                                if (!companyTenants.TryGetValue(effectiveCompanyId, out var expectedAddedTenantId) ||
                                    entity.TenantId != expectedAddedTenantId)
                                {
                                        throw new InvalidOperationException(
                                                $"Entity 'CompanyModuleActivation' declares TenantId '{entity.TenantId}' but Company '{effectiveCompanyId}' belongs to Tenant '{expectedAddedTenantId}'.");
                                }
                        }

                        var violation = Domain.CompanyModuleActivationRules.Validate(
                                effectiveCompanyId,
                                entity.TenantId,
                                entity.SubsystemCode,
                                entity.Source,
                                entity.CreatedAtUtc,
                                entity.UpdatedAtUtc,
                                entity.UpdatedByUserId,
                                entity.ChangeReason);

                        if (violation != Domain.CompanyModuleActivationRuleViolation.None)
                        {
                                throw new InvalidOperationException(
                                        $"CompanyModuleActivation failed domain validation ({violation}).");
                        }
                }
        }

        private static bool TryGetCompanyIdOfOwnedEntity(object entity, out System.Guid companyId)
        {
                switch (entity)
                {
                        case Domain.FiscalPeriod x: companyId = x.CompanyId != System.Guid.Empty ? x.CompanyId : x.Company?.Id ?? System.Guid.Empty; return true;
                        case Domain.CompanyRole x: companyId = x.CompanyId != System.Guid.Empty ? x.CompanyId : x.Company?.Id ?? System.Guid.Empty; return true;
                        case Domain.CompanyModuleActivation x: companyId = x.CompanyId != System.Guid.Empty ? x.CompanyId : x.Company?.Id ?? System.Guid.Empty; return true;
                        case Domain.UserCompanyMembership x: companyId = x.CompanyId != System.Guid.Empty ? x.CompanyId : x.Company?.Id ?? System.Guid.Empty; return true;
                        case Domain.CompanyMembershipRequest x: companyId = x.DestinationCompanyId != System.Guid.Empty ? x.DestinationCompanyId : x.DestinationCompany?.Id ?? System.Guid.Empty; return true;
                        case Domain.SecurityAuditEvent x when x.CompanyId is { } cid: companyId = cid; return true;
                        case Domain.CompanyOrganizationalUnit x: companyId = x.CompanyId; return true;
                        case Domain.CompanyPosition x: companyId = x.CompanyId; return true;
                        case Domain.CompanyEmployee x: companyId = x.CompanyId; return true;
                        case Domain.CompanyEmployeeAssignment x: companyId = x.CompanyId; return true;
                        case Domain.CompanyEmployeePhoto x: companyId = x.CompanyId; return true;
                        case Domain.InventoryListLayout x: companyId = x.CompanyId; return true;
			default: companyId = System.Guid.Empty; return false;
                }
        }

        private static System.Guid? GetOwnedEntityTenantId(object entity) => entity switch
        {
                Domain.FiscalPeriod x => x.TenantId,
                Domain.CompanyRole x => x.TenantId,
                Domain.CompanyModuleActivation x => x.TenantId,
                Domain.UserCompanyMembership x => x.TenantId,
                Domain.CompanyMembershipRequest x => x.TenantId,
                Domain.SecurityAuditEvent x => x.TenantId,
                Domain.CompanyOrganizationalUnit x => x.TenantId,
                Domain.CompanyPosition x => x.TenantId,
                Domain.CompanyEmployee x => x.TenantId,
                Domain.CompanyEmployeeAssignment x => x.TenantId,
                Domain.CompanyEmployeePhoto x => x.TenantId,
		Domain.InventoryListLayout x => x.TenantId,
                _ => null,
        };

        private static void SetOwnedEntityTenantId(object entity, System.Guid? tenantId)
        {
                switch (entity)
                {
                        case Domain.FiscalPeriod x: x.TenantId = tenantId; break;
                        case Domain.CompanyRole x: x.TenantId = tenantId; break;
                        case Domain.CompanyModuleActivation x: x.TenantId = tenantId; break;
                        case Domain.UserCompanyMembership x: x.TenantId = tenantId; break;
                        case Domain.CompanyMembershipRequest x: x.TenantId = tenantId; break;
                        case Domain.SecurityAuditEvent x: x.TenantId = tenantId; break;
                        case Domain.CompanyOrganizationalUnit x: x.TenantId = tenantId; break;
                        case Domain.CompanyPosition x: x.TenantId = tenantId; break;
                        case Domain.CompanyEmployee x: x.TenantId = tenantId; break;
                        case Domain.CompanyEmployeeAssignment x: x.TenantId = tenantId; break;
                        case Domain.CompanyEmployeePhoto x: x.TenantId = tenantId; break;
                }
        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
                EnsureAuditEventsAreAppendOnly();
                EnsureVendorCommandInboxIsAppendOnly();
                var companyTenants = SyncAddedCompanyOwnedTenantIds();
                EnsureCompanyModuleActivationsAreValid(companyTenants);
                return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override async System.Threading.Tasks.Task<int> SaveChangesAsync(
                bool acceptAllChangesOnSuccess, System.Threading.CancellationToken cancellationToken = default)
        {
                EnsureAuditEventsAreAppendOnly();
                EnsureVendorCommandInboxIsAppendOnly();
                var companyTenants = await SyncAddedCompanyOwnedTenantIdsAsync(cancellationToken);
                EnsureCompanyModuleActivationsAreValid(companyTenants);
                return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        protected override void OnModelCreating
                (Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
                base.OnModelCreating(modelBuilder: modelBuilder);

                modelBuilder.ApplyConfigurationsFromAssembly
                        (assembly: typeof(Configurations.RoleConfiguration).Assembly);

                // SQL Server datetime2 does not persist DateTimeKind. Restore UTC only for properties
                // whose names explicitly end in Utc; legacy InsertDateTime/UpdateDateTime/LastLoginDateTime
                // remain server-local wall-clock values and must not be relabelled.
                foreach (var property in modelBuilder.Model.GetEntityTypes().SelectMany(entityType => entityType.GetProperties()))
                {
                        if (!property.Name.EndsWith("Utc", StringComparison.Ordinal))
                                continue;

                        if (property.ClrType == typeof(System.DateTime))
                                property.SetValueConverter(new Conventions.DateTimeConventions.UtcDateTimeConverter());
                        else if (property.ClrType == typeof(System.DateTime?))
                                property.SetValueConverter(new Conventions.DateTimeConventions.NullableUtcDateTimeConverter());
                }
        }

        protected override void ConfigureConventions
                (Microsoft.EntityFrameworkCore.ModelConfigurationBuilder builder)
        {
                base.ConfigureConventions(builder);

                builder.Properties<System.DateOnly>()
                        .HaveConversion<Conventions.DateTimeConventions.DateOnlyConverter>()
                        .HaveColumnType(typeName: nameof(System.DateTime.Date))
                        ;

                builder.Properties<System.DateOnly?>()
                        .HaveConversion<Conventions.DateTimeConventions.NullableDateOnlyConverter>()
                        .HaveColumnType(typeName: nameof(System.DateTime.Date))
                        ;
        }
}
