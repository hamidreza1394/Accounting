using System.Text.Json;
using Faranou.AI.ExternalApis;
using Faranou.AI.Forms;
using HostExecutionContext = Faranou.AI.Host.HostExecutionContext;
using Faranou.AI.Tools;

namespace Faranou.AI;

/// <summary>Boundary validation for contracts received from Host composition or trusted registries.</summary>
public static class AiContractValidation
{
    public static void ValidateHostExecutionContext(HostExecutionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(context.TenantId) ||
            string.IsNullOrWhiteSpace(context.UserId))
        {
            throw new ArgumentException("A host context requires a tenant ID and user ID.", nameof(context));
        }

        if (context.CompanyId is not null && string.IsNullOrWhiteSpace(context.CompanyId))
            throw new ArgumentException("A company ID must be non-empty when supplied.", nameof(context));

        if (context.FiscalPeriodId is not null &&
            (string.IsNullOrWhiteSpace(context.FiscalPeriodId) || context.CompanyId is null))
        {
            throw new ArgumentException(
                "A fiscal period requires a non-empty fiscal period ID and company ID.",
                nameof(context));
        }

        ArgumentNullException.ThrowIfNull(context.PermissionCodes);
        if (context.PermissionCodes.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Permission codes cannot be empty.", nameof(context));
    }

    public static void ValidateFormContext(FormContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (string.IsNullOrWhiteSpace(context.FormId))
            throw new ArgumentException("A form ID is required.", nameof(context));

        if (context.SchemaVersion < 1)
            throw new ArgumentException("The form schema version must be positive.", nameof(context));

        ArgumentNullException.ThrowIfNull(context.Fields);
        var fieldIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var field in context.Fields)
        {
            if (field is null)
                throw new ArgumentException("Form fields cannot contain null entries.", nameof(context));

            if (string.IsNullOrWhiteSpace(field.FieldId) || !fieldIds.Add(field.FieldId))
                throw new ArgumentException("Form field IDs must be non-empty and unique.", nameof(context));

            if (string.IsNullOrWhiteSpace(field.Label) || string.IsNullOrWhiteSpace(field.DataType))
                throw new ArgumentException("Every form field requires a label and data type.", nameof(context));

            ArgumentNullException.ThrowIfNull(field.AllowedValues);
            ArgumentNullException.ThrowIfNull(field.ValidationRules);

            if (field.AllowedValues.Any(string.IsNullOrWhiteSpace) ||
                field.ValidationRules.Any(string.IsNullOrWhiteSpace))
            {
                throw new ArgumentException(
                    "Allowed values and validation rules cannot contain empty entries.",
                    nameof(context));
            }

            if (field.AllowedValues.Count > 0 &&
                field.CurrentValue is not null &&
                !field.AllowedValues.Contains(field.CurrentValue, StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    $"Current value for field '{field.FieldId}' is outside its allowed values.",
                    nameof(context));
            }
        }
    }

    public static void ValidateToolDefinition(AiToolDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);

        if (string.IsNullOrWhiteSpace(definition.ToolId) ||
            string.IsNullOrWhiteSpace(definition.Description))
            throw new ArgumentException("A tool ID and description are required.", nameof(definition));

        ValidateObjectSchema(definition.InputSchemaJson, nameof(definition));

        if (definition.Capability == AiToolCapability.Commit &&
            !definition.RequiresExplicitUserConfirmation)
        {
            throw new ArgumentException(
                "Commit tools must require explicit user confirmation.",
                nameof(definition));
        }
    }

    public static void ValidateRegisteredApiOperation(RegisteredApiOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        if (string.IsNullOrWhiteSpace(operation.ConnectionId) ||
            string.IsNullOrWhiteSpace(operation.OperationId))
            throw new ArgumentException("Registered connection and operation IDs are required.", nameof(operation));

        ValidateObjectSchema(operation.InputSchemaJson, nameof(operation));
        ValidateObjectSchema(operation.OutputSchemaJson, nameof(operation));
    }

    private static void ValidateObjectSchema(string schemaJson, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(schemaJson))
            throw new ArgumentException("A JSON schema document is required.", parameterName);

        try
        {
            using var document = JsonDocument.Parse(schemaJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("A JSON schema document must be an object.", parameterName);
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("A JSON schema document is invalid.", parameterName, exception);
        }
    }
}
