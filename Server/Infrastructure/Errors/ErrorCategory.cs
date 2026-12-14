namespace Infrastructure.Errors;

/// <summary>
/// Stable categories of a classified error. The wire value is the stable code; it is never
/// derived from exception text or message content.
/// </summary>
public enum ErrorCategory
{
    UnexpectedInternal = 0,
    Database = 1,
    FileSystem = 2,
    WindowsPermissions = 3,
    Network = 4,
    Configuration = 5,
    AuthenticationAuthorization = 6,
    LicensingActivation = 7,
    SchemaMigration = 8,
    BusinessValidation = 9,
    Concurrency = 10,
}

public static class ErrorCategoryNames
{
    /// <summary>The stable wire code of the category (kebab-case, never derived from message text).</summary>
    public static string Code(ErrorCategory category) => category switch
    {
        ErrorCategory.UnexpectedInternal => "unexpected_internal",
        ErrorCategory.Database => "database",
        ErrorCategory.FileSystem => "file_system",
        ErrorCategory.WindowsPermissions => "windows_permissions",
        ErrorCategory.Network => "network",
        ErrorCategory.Configuration => "configuration",
        ErrorCategory.AuthenticationAuthorization => "authentication_authorization",
        ErrorCategory.LicensingActivation => "licensing_activation",
        ErrorCategory.SchemaMigration => "schema_migration",
        ErrorCategory.BusinessValidation => "business_validation",
        ErrorCategory.Concurrency => "concurrency",
        _ => "unexpected_internal",
    };

    /// <summary>Parse a wire code back into a category; unknown codes return <c>UnexpectedInternal</c>.</summary>
    public static ErrorCategory FromCode(string? code) => (code ?? string.Empty).ToLowerInvariant() switch
    {
        "unexpected_internal" => ErrorCategory.UnexpectedInternal,
        "database" => ErrorCategory.Database,
        "file_system" => ErrorCategory.FileSystem,
        "windows_permissions" => ErrorCategory.WindowsPermissions,
        "network" => ErrorCategory.Network,
        "configuration" => ErrorCategory.Configuration,
        "authentication_authorization" => ErrorCategory.AuthenticationAuthorization,
        "licensing_activation" => ErrorCategory.LicensingActivation,
        "schema_migration" => ErrorCategory.SchemaMigration,
        "business_validation" => ErrorCategory.BusinessValidation,
        "concurrency" => ErrorCategory.Concurrency,
        _ => ErrorCategory.UnexpectedInternal,
    };
}
