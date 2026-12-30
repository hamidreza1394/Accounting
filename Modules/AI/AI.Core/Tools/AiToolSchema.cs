using System.Text;
using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Tools;

/// <summary>Generates a provider-facing JSON Schema from trusted typed fields; no schema is model-supplied.</summary>
public static class AiToolSchema
{
	public static string ToJsonSchema(IReadOnlyList<AiFieldDefinition> fields)
	{
		ArgumentNullException.ThrowIfNull(fields);
		using var stream = new MemoryStream();
		using (var writer = new Utf8JsonWriter(stream))
		{
			writer.WriteStartObject();
			writer.WriteString("type", "object");
			writer.WriteStartObject("properties");
			foreach (var field in fields)
			{
				writer.WriteStartObject(field.Name);
				writer.WriteString("type", JsonType(field.Type));
				writer.WriteString("title", field.Title);
				if (field.Type == AiFieldType.Date)
				{
					writer.WriteString("format", "date");
				}
				else if (field.Type == AiFieldType.DateTime)
				{
					writer.WriteString("format", "date-time");
				}

				var rules = field.Rules ?? Array.Empty<AiFieldRule>();
				if (rules.Count > 0)
				{
					// Keep each rule in its own schema. This preserves repeated constraints without
					// emitting duplicate JSON keywords that a provider might overwrite.
					writer.WriteStartArray("allOf");
					foreach (var rule in rules)
					{
						writer.WriteStartObject();
						if (rule.MinLength is not null)
						{
							writer.WriteNumber("minLength", rule.MinLength.Value);
						}
						if (rule.MaxLength is not null)
						{
							writer.WriteNumber("maxLength", rule.MaxLength.Value);
						}
						if (rule.Minimum is not null)
						{
							writer.WriteNumber("minimum", rule.Minimum.Value);
						}
						if (rule.Maximum is not null)
						{
							writer.WriteNumber("maximum", rule.Maximum.Value);
						}
						if (rule.AllowedValues is not null)
						{
							writer.WriteStartArray("enum");
							foreach (var allowed in rule.AllowedValues)
							{
								writer.WriteStringValue(allowed);
							}
							writer.WriteEndArray();
						}
						writer.WriteEndObject();
					}
					writer.WriteEndArray();
				}
				writer.WriteEndObject();
			}
			writer.WriteEndObject();

			var required = fields.Where(field => field.Required).Select(field => field.Name).ToList();
			if (required.Count > 0)
			{
				writer.WriteStartArray("required");
				foreach (var name in required)
				{
					writer.WriteStringValue(name);
				}
				writer.WriteEndArray();
			}
			writer.WriteBoolean("additionalProperties", false);
			writer.WriteEndObject();
		}
		return Encoding.UTF8.GetString(stream.ToArray());
	}

	private static string JsonType(AiFieldType type) => type switch
	{
		AiFieldType.String or AiFieldType.Date or AiFieldType.DateTime => "string",
		AiFieldType.Integer => "integer",
		AiFieldType.Number => "number",
		AiFieldType.Boolean => "boolean",
		_ => throw new ArgumentOutOfRangeException(nameof(type), type, null),
	};
}
