namespace Faranou.Vendor.Host.DatabaseRecovery;

/// <summary>Input to stage-1/2/3/4 read-only diagnosis. Secrets are read-only in memory and never echoed.</summary>
public sealed record DatabaseDiagnoseRequest(
    string? Server,
    string? Database,
    string? AuthMode,
    string? UserName,
    string? Password,
    string? RuntimeUserName);

/// <summary>One of the four fixed diagnosis stages; <paramref name="Message"/> is always Persian.</summary>
public sealed record RecoveryStageDto(
    string Stage,
    string Status,
    string Code,
    string Message,
    bool? DdlCapable = null);

/// <summary>Non-secret summary of migration history; never contains server, database or credentials.</summary>
public sealed record RecoverySchemaSummaryDto(
    string State,
    int AppliedCount,
    int PendingCount,
    int ReviewRequiredCount);

/// <summary>Domain answer of <c>POST /api/system/database-recovery/diagnose</c> (HTTP 200 when checks ran).</summary>
public sealed record DatabaseDiagnoseResponseDto(
    IReadOnlyList<RecoveryStageDto> Stages,
    RecoverySchemaSummaryDto? Schema);

/// <summary>Input to save the least-privilege Runtime connection (step 2). Requires <see cref="ConfirmSave"/>.</summary>
public sealed record SaveRuntimeConnectionRequest(
    string? Server,
    string? Database,
    string? AuthMode,
    string? UserName,
    string? Password,
    bool ConfirmSave,
    bool ReplaceUnreadableStore = false);

/// <summary>
/// Input to prepare the separate migration identity (step 3). Setup (DBA) credentials are used ONLY in
/// memory against <c>master</c> for this call and are never saved, logged or returned.
/// </summary>
public sealed record PrepareMigrationIdentityRequest(
    string? Server,
    string? Database,
    string? SetupUserName,
    string? SetupPassword,
    bool UseWindowsSetupAuth,
    string? MigrationUserName,
    string? MigrationPassword,
    bool ConfirmPrepareMigrationIdentity,
    long? ExpectedRevision = null);

/// <summary>
/// Input to apply pending safe migrations from pre-login recovery (step 4). Bound to the reviewed snapshot:
/// the server independently requires <paramref name="Server"/> and <paramref name="Database"/> to match the
/// saved Runtime and Migration targets and <paramref name="ExpectedRevision"/> to match the stored Revision.
/// </summary>
public sealed record ApplyMigrationsRequest(
    bool ConfirmApplyMigrations,
    bool BackupAcknowledged = false,
    long? ExpectedRevision = null,
    string? Server = null,
    string? Database = null);

/// <summary>Input for the MFA-admin panel apply endpoint (same confirmation and backup flags as schema panel).</summary>
public sealed record AdminApplyMigrationsRequest(bool Confirmed, bool BackupAcknowledged);

/// <summary>Response of saving Runtime connection: never contains the connection string.</summary>
public sealed record SaveRuntimeConnectionResponse(
    bool Success,
    bool AuditRecorded,
    bool LocalAuditRecorded,
    string Message,
    long? Revision = null);

/// <summary>Response of preparing migration identity: never contains connection string or password.</summary>
public sealed record PrepareMigrationIdentityResponse(
    bool Success,
    string Message,
    long? Revision = null);

/// <summary>Response of applying migrations: <see cref="Message"/> is Persian; raw codes are never displayed in UI.</summary>
public sealed record ApplyMigrationsResponse(
    string Outcome,
    IReadOnlyList<string> Migrations,
    string? ErrorCode,
    bool AuditRecorded,
    string Message,
    bool LocalAuditRecorded = false);
