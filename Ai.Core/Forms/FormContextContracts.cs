namespace Faranou.AI.Forms;

/// <summary>Describes a form field without coupling the AI Core to a UI framework or domain entity.</summary>
public sealed record FormFieldContext(
    string FieldId,
    string Label,
    string DataType,
    bool IsRequired,
    bool IsReadOnly,
    string? CurrentValue,
    IReadOnlyList<string> AllowedValues,
    IReadOnlyList<string> ValidationRules);

/// <summary>
/// Sanitized, server-approved snapshot of the active form. CurrentValue must contain only
/// values the Host has explicitly allowed to leave the form boundary.
/// </summary>
public sealed record FormContext(
    string FormId,
    int SchemaVersion,
    string? RecordReference,
    bool IsReadOnly,
    IReadOnlyList<FormFieldContext> Fields);
