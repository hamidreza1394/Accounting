namespace Faranou.Vendor.Host.Errors;

/// <summary>Stable severity of a classified error; the wire value is kebab-case.</summary>
public enum ErrorSeverity
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3,
}

public static class ErrorSeverityNames
{
    /// <summary>The stable wire code of the severity.</summary>
    public static string Code(ErrorSeverity severity) => severity switch
    {
        ErrorSeverity.Low => "low",
        ErrorSeverity.Medium => "medium",
        ErrorSeverity.High => "high",
        ErrorSeverity.Critical => "critical",
        _ => "high",
    };
}
