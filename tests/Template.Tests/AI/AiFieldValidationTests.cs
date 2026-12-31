using System.Text.Json;
using Faranou.Modules.AI.Core.Abstractions;
using Faranou.Modules.AI.Core.Tools;
using Xunit;

namespace Template.Tests.AI;

public sealed class AiFieldValidationTests
{
	[Fact]
	public void String_lengths_count_unicode_scalars_like_json_schema()
	{
		var field = new AiFieldDefinition("value", "Value", AiFieldType.String,
			Rules: [new AiFieldRule(MinLength: 1, MaxLength: 1)]);

		Assert.True(AiFieldValidator.IsValidValue(AiTestData.Json("\"😀\""), field));
		Assert.False(AiFieldValidator.IsValidValue(AiTestData.Json("\"ab\""), field));
	}

	[Fact]
	public void Integer_bounds_do_not_round_the_value_before_comparison()
	{
		var field = new AiFieldDefinition("value", "Value", AiFieldType.Integer,
			Rules: [new AiFieldRule(Minimum: 9007199254740992d, Maximum: 9007199254740992d)]);

		Assert.True(AiFieldValidator.IsValidValue(AiTestData.Json("9007199254740992"), field));
		Assert.False(AiFieldValidator.IsValidValue(AiTestData.Json("9007199254740993"), field));
		Assert.False(AiFieldValidator.IsValidValue(AiTestData.Json("9007199254740991"), field));
	}

	[Theory]
	[InlineData("2025-01-01T12:00:00Z", true)]
	[InlineData("2025-01-01T12:00:00.123+02:30", true)]
	[InlineData("2025-01-01", false)]
	[InlineData("12:00", false)]
	[InlineData("2025-01-01T12:00:00", false)]
	public void Date_time_requires_a_complete_value_and_explicit_offset(string value, bool expected)
	{
		var field = new AiFieldDefinition("value", "Value", AiFieldType.DateTime);

		Assert.Equal(expected, AiFieldValidator.IsValidValue(
			AiTestData.Json(JsonSerializer.Serialize(value)), field));
	}

	[Fact]
	public void Invalid_surrogate_escapes_are_reported_as_invalid_json()
	{
		const string json = "{\"query\":\"\\uD800\"}";
		var fields = new[] { new AiFieldDefinition("query", "Query", AiFieldType.String) };

		Assert.False(AiFieldValidator.TryValidateObjectJson(json, fields, rejectReservedContextKeys: true));
	}

	[Fact]
	public void Repeated_rules_are_preserved_in_separate_schema_keywords()
	{
		var field = new AiFieldDefinition("value", "Value", AiFieldType.String,
			Rules: [new AiFieldRule(MinLength: 5), new AiFieldRule(MinLength: 2)]);

		using var document = JsonDocument.Parse(AiToolSchema.ToJsonSchema([field]));
		var schema = document.RootElement.GetProperty("properties").GetProperty("value");
		var allOf = schema.GetProperty("allOf");

		Assert.Equal(2, allOf.GetArrayLength());
		Assert.Equal(5, allOf[0].GetProperty("minLength").GetInt32());
		Assert.Equal(2, allOf[1].GetProperty("minLength").GetInt32());
		Assert.False(schema.TryGetProperty("minLength", out _));
	}
}
