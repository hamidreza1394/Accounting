using System.Text.Json;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests;

public sealed class PrintTemplateRulesTests
{
	private static bool Check(string json) => PrintTemplateRules.IsValid(JsonSerializer.Deserialize<JsonElement>(json));

	private static string Store(string logo = "", string extras = "[]", string name = "استاندارد") =>
		$$$"""{"defaultId":"a","logo":"{{{logo}}}","layouts":[{"id":"a","name":"{{{name}}}","doc":{"extras":{{{extras}}}}}]}""";

	[Fact]
	public void Accepts_a_store_with_embedded_pictures() =>
		Assert.True(Check(Store("data:image/png;base64,AAAA", """[{"src":"data:image/jpeg;base64,AAAA"}]""")));

	[Theory]
	[InlineData("https://example.test/logo.png")]
	[InlineData("data:image/svg+xml;base64,AAAA")]
	[InlineData("javascript:alert(1)")]
	public void Refuses_a_picture_that_is_not_embedded_raster_data(string source)
	{
		Assert.False(Check(Store(source)));
		Assert.False(Check(Store(extras: $$$"""[{"src":"{{{source}}}"}]""")));
	}

	[Theory]
	[InlineData("[]")]
	[InlineData("{}")]
	[InlineData("""{"defaultId":"a","logo":"","layouts":[]}""")]
	public void Refuses_a_body_without_layouts(string json) => Assert.False(Check(json));

	[Fact]
	public void Refuses_a_layout_without_a_name() => Assert.False(Check(Store(name: "")));
}
