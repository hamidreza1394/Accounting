using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;

namespace Faranou.Modules.AI.Core.Tools;

/// <summary>Deterministic validation for the small, typed field schema used by Phase 1.</summary>
public static class AiFieldValidator
{
	public const int MaxJsonBytes = 16 * 1024;
	private const int MaxDepth = 16;
	private static readonly string[] DateTimeFormats =
	[
		"yyyy-MM-dd'T'HH:mm:ss'Z'",
		"yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'",
		"yyyy-MM-dd'T'HH:mm:sszzz",
		"yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz",
	];
	private static readonly HashSet<string> ReservedContextKeys = new(StringComparer.OrdinalIgnoreCase)
	{
		"tenant", "tenantid", "company", "companyid", "fiscalperiod", "fiscalperiodid",
		"userid", "currentuser", "permissions", "isreadonly",
	};

	public static bool AreValidDefinitions(IReadOnlyList<AiFieldDefinition>? fields)
	{
		if (fields is null)
		{
			return false;
		}

		var names = new HashSet<string>(StringComparer.Ordinal);
		foreach (var field in fields)
		{
			if (field is null || string.IsNullOrWhiteSpace(field.Name) || field.Name.Length > 128 ||
				field.Name.Any(char.IsWhiteSpace) || ReservedContextKeys.Contains(field.Name) ||
				string.IsNullOrWhiteSpace(field.Title) ||
				!Enum.IsDefined(field.Type) || !names.Add(field.Name) || !AreValidRules(field.Type, field.Rules))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>Checks only the bounded JSON-object envelope used for provider tool calls.</summary>
	public static bool IsJsonObject(string? json)
	{
		if (string.IsNullOrWhiteSpace(json) || Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
		{
			return false;
		}

		try
		{
			using var document = JsonDocument.Parse(json, new JsonDocumentOptions
			{
				AllowTrailingCommas = false,
				CommentHandling = JsonCommentHandling.Disallow,
				MaxDepth = MaxDepth,
			});
			return document.RootElement.ValueKind == JsonValueKind.Object;
		}
		catch (JsonException)
		{
			return false;
		}
		catch (InvalidOperationException)
		{
			return false;
		}
	}

	public static bool TryValidateObjectJson(
		string? json,
		IReadOnlyList<AiFieldDefinition>? fields,
		bool rejectReservedContextKeys)
	{
		if (string.IsNullOrWhiteSpace(json) || !AreValidDefinitions(fields) ||
			Encoding.UTF8.GetByteCount(json) > MaxJsonBytes)
		{
			return false;
		}

		try
		{
			using var document = JsonDocument.Parse(json, new JsonDocumentOptions
			{
				AllowTrailingCommas = false,
				CommentHandling = JsonCommentHandling.Disallow,
				MaxDepth = MaxDepth,
			});
			var root = document.RootElement;
			if (root.ValueKind != JsonValueKind.Object)
			{
				return false;
			}

			var fieldsByName = fields!.ToDictionary(field => field.Name, StringComparer.Ordinal);
			var seen = new HashSet<string>(StringComparer.Ordinal);
			foreach (var property in root.EnumerateObject())
			{
				if (!seen.Add(property.Name) || !fieldsByName.ContainsKey(property.Name) ||
					(rejectReservedContextKeys && ReservedContextKeys.Contains(property.Name)) ||
					!IsValidValue(property.Value, fieldsByName[property.Name]))
				{
					return false;
				}
			}

			return fields!.All(field => !field.Required || root.TryGetProperty(field.Name, out _));
		}
		catch (JsonException)
		{
			return false;
		}
		catch (InvalidOperationException)
		{
			return false;
		}
	}

	/// <summary>
	/// Validates the current values of a server-owned form. Values may be a partial draft, but every
	/// supplied key/value must be declared, typed and free of host-authorization context keys.
	/// </summary>
	public static bool TryValidateCurrentValues(
		IReadOnlyDictionary<string, JsonElement>? values,
		IReadOnlyList<AiFieldDefinition>? fields)
	{
		if (values is null || !AreValidDefinitions(fields))
		{
			return false;
		}

		try
		{
			var fieldsByName = fields!.ToDictionary(field => field.Name, StringComparer.Ordinal);
			foreach (var pair in values)
			{
				if (string.IsNullOrWhiteSpace(pair.Key) || !fieldsByName.TryGetValue(pair.Key, out var field) ||
					ReservedContextKeys.Contains(pair.Key) || !IsValidValue(pair.Value, field))
				{
					return false;
				}
			}

			return true;
		}
		catch (JsonException)
		{
			return false;
		}
		catch (InvalidOperationException)
		{
			return false;
		}
	}

	private static bool AreValidRules(AiFieldType type, IReadOnlyList<AiFieldRule>? rules)
	{
		if (rules is null)
		{
			return true;
		}

		foreach (var rule in rules)
		{
			if (rule is null ||
				(rule.MinLength is < 0) || (rule.MaxLength is < 0) ||
				(rule.MinLength is not null && rule.MaxLength is not null && rule.MinLength > rule.MaxLength) ||
				(rule.Minimum is not null && !double.IsFinite(rule.Minimum.Value)) ||
				(rule.Maximum is not null && !double.IsFinite(rule.Maximum.Value)) ||
				(rule.Minimum is not null && rule.Maximum is not null && rule.Minimum > rule.Maximum))
			{
				return false;
			}

			if ((rule.MinLength is not null || rule.MaxLength is not null) && type != AiFieldType.String)
			{
				return false;
			}

			if ((rule.Minimum is not null || rule.Maximum is not null) &&
				type is not (AiFieldType.Integer or AiFieldType.Number))
			{
				return false;
			}

			if (rule.AllowedValues is not null &&
				(rule.AllowedValues.Count == 0 || rule.AllowedValues.Any(string.IsNullOrWhiteSpace) ||
					rule.AllowedValues.Distinct(StringComparer.Ordinal).Count() != rule.AllowedValues.Count ||
					type is not (AiFieldType.String or AiFieldType.Date or AiFieldType.DateTime)))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>Validates one value against a trusted field definition.</summary>
	public static bool IsValidValue(JsonElement value, AiFieldDefinition field)
	{
		if (field is null)
		{
			return false;
		}

		var validType = field.Type switch
		{
			AiFieldType.String => value.ValueKind == JsonValueKind.String,
			AiFieldType.Integer => value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out _),
			AiFieldType.Number => value.ValueKind == JsonValueKind.Number &&
				value.TryGetDouble(out var number) && double.IsFinite(number),
			AiFieldType.Boolean => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
			AiFieldType.Date => value.ValueKind == JsonValueKind.String && IsDate(value.GetString()),
			AiFieldType.DateTime => value.ValueKind == JsonValueKind.String && IsDateTime(value.GetString()),
			_ => false,
		};
		if (!validType)
		{
			return false;
		}

		var text = value.ValueKind == JsonValueKind.String ? value.GetString() : null;
		var textLength = text is null ? 0 : RuneCount(text);
		foreach (var rule in field.Rules ?? Array.Empty<AiFieldRule>())
		{
			if (rule is null)
			{
				return false;
			}
			if (rule.MinLength is not null && (text is null || textLength < rule.MinLength.Value) ||
				rule.MaxLength is not null && (text is null || textLength > rule.MaxLength.Value))
			{
				return false;
			}

			if (rule.Minimum is not null || rule.Maximum is not null)
			{
				if (field.Type == AiFieldType.Integer && value.TryGetInt64(out var integer))
				{
					if (!IsIntegerWithinBounds(integer, rule.Minimum, rule.Maximum))
					{
						return false;
					}
				}
				else if (!value.TryGetDouble(out var number) ||
					rule.Minimum is not null && number < rule.Minimum.Value ||
					rule.Maximum is not null && number > rule.Maximum.Value)
				{
					return false;
				}
			}

			if (rule.AllowedValues is not null &&
				(text is null || !rule.AllowedValues.Contains(text, StringComparer.Ordinal)))
			{
				return false;
			}
		}

		return true;
	}

	private static bool IsDate(string? value) =>
		DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

	private static bool IsDateTime(string? value) =>
		DateTimeOffset.TryParseExact(value, DateTimeFormats, CultureInfo.InvariantCulture,
			DateTimeStyles.AssumeUniversal, out _);

	private static int RuneCount(string value)
	{
		var count = 0;
		var runes = value.EnumerateRunes();
		while (runes.MoveNext())
		{
			count++;
		}
		return count;
	}

	private static bool IsIntegerWithinBounds(long integer, double? minimum, double? maximum)
	{
		if (minimum is not null && CompareIntegerToDouble(integer, minimum.Value) < 0)
		{
			return false;
		}
		return maximum is null || CompareIntegerToDouble(integer, maximum.Value) <= 0;
	}

	// Compare without first rounding the Int64 value to double. The IEEE-754 decomposition also
	// handles fractional and very large finite bounds without a decimal-overflow fallback.
	private static int CompareIntegerToDouble(long integer, double bound)
	{
		var bits = BitConverter.DoubleToInt64Bits(bound);
		var isNegative = (bits & long.MinValue) != 0;
		var exponentBits = (int)((bits >> 52) & 0x7ff);
		var fraction = bits & 0x000fffffffffffffL;
		long mantissa;
		int exponent;
		if (exponentBits == 0)
		{
			mantissa = fraction;
			exponent = -1074;
		}
		else
		{
			mantissa = (1L << 52) | fraction;
			exponent = exponentBits - 1023 - 52;
		}

		var signedMantissa = new BigInteger(mantissa);
		if (isNegative)
		{
			signedMantissa = -signedMantissa;
		}
		var integerValue = new BigInteger(integer);
		if (exponent >= 0)
		{
			return integerValue.CompareTo(signedMantissa << exponent);
		}

		var scale = BigInteger.One << -exponent;
		return (integerValue * scale).CompareTo(signedMantissa);
	}
}
