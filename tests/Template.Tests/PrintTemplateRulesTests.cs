using System.Text.Json;
using Server.Api.Inventory;
using Xunit;

namespace Template.Tests;

public sealed class PrintTemplateRulesTests
{
	private static bool Check(string json) => PrintTemplateRules.IsValid(JsonSerializer.Deserialize<JsonElement>(json));

	private static bool CheckDoc(string doc) =>
		Check($$$"""{"defaultId":"a","logo":"","layouts":[{"id":"a","name":"استاندارد","doc":{{{doc}}}}]}""");

	private static string Store(string logo = "", string extras = "[]", string name = "استاندارد") =>
		$$$"""{"defaultId":"a","logo":"{{{logo}}}","layouts":[{"id":"a","name":"{{{name}}}","doc":{"extras":{{{extras}}}}}]}""";

	[Fact]
	public void Accepts_a_store_with_embedded_pictures() =>
		Assert.True(Check(Store(
			"data:image/png;base64,AAAA",
			"""[{"id":1,"type":"image","x":10,"y":10,"w":60,"src":"data:image/jpeg;base64,AAAA"}]""")));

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

	[Fact]
	public void Accepts_the_elements_columns_and_flags_the_designer_draws() =>
		Assert.True(CheckDoc("""{"kind":"list","theme":"formal","title":"چاپ","size":"A4","orient":"p","margin":10,"font":11,"rowH":28,"accent":"#142f47","watermark":"","footer":"","logo":true,"company":true,"date":true,"user":true,"pageNo":true,"total":true,"zebra":true,"borders":true,"rowNo":true,"mark":true,"summary":true,"bw":false,"statuses":{"active":true,"suspended":true,"inactive":false},"sec":{"basic":true},"sortBy":"code","groupBy":"","cols":[{"id":"code","on":true,"w":1},{"id":"name","on":false,"w":4}],"extras":[{"id":1,"type":"text","text":"متن","x":10,"y":20,"w":100,"fs":12,"align":"right","color":"#142f47","lock":false},{"id":2,"type":"image","x":10,"y":10,"w":60,"src":"data:image/png;base64,AAAA"},{"id":3,"type":"field","field":"date","x":1,"y":1,"w":10}]}"""));

	[Theory]
	[InlineData("""{"extras":[{"id":1,"type":{"toString":null},"x":1,"y":1,"w":1}]}""")]
	[InlineData("""{"extras":[{"id":1,"type":7,"x":1,"y":1,"w":1}]}""")]
	[InlineData("""{"extras":[{"id":1,"type":"unknown","x":1,"y":1,"w":1}]}""")]
	[InlineData("""{"extras":[{"id":1,"type":"text","x":"1","y":1,"w":1}]}""")]
	[InlineData("""{"extras":[{"id":1,"type":"text","x":1,"y":1,"w":1,"field":"unknown"}]}""")]
	[InlineData("""{"extras":[{"id":1,"type":"text","x":1,"y":1,"w":1,"src":"data:image/svg+xml;base64,AAAA"}]}""")]
	[InlineData("""{"extras":{"type":"text"}}""")]
	public void Refuses_an_element_the_designer_cannot_read(string doc) => Assert.False(CheckDoc(doc));

	[Theory]
	[InlineData("""{"cols":[{"id":{"toString":null},"on":true,"w":1}]}""")]
	[InlineData("""{"cols":[{"id":"code","on":"yes","w":1}]}""")]
	[InlineData("""{"cols":"code"}""")]
	[InlineData("""{"statuses":{"active":"yes"}}""")]
	[InlineData("""{"sec":[true]}""")]
	[InlineData("""{"size":"A3"}""")]
	[InlineData("""{"kind":"card","theme":"wild"}""")]
	[InlineData("""{"sortBy":"__proto__"}""")]
	[InlineData("""{"groupBy":"constructor"}""")]
	[InlineData("""{"rowH":0}""")]
	[InlineData("""{"font":0}""")]
	[InlineData("""{"margin":-1}""")]
	public void Refuses_a_body_of_another_type_than_the_one_it_is_read_as(string doc) => Assert.False(CheckDoc(doc));

	[Fact]
	public void Refuses_a_default_that_is_not_one_of_the_layouts() =>
		Assert.False(Check("""{"defaultId":"b","logo":"","layouts":[{"id":"a","name":"استاندارد","doc":{"extras":[]}}]}"""));

	[Fact]
	public void Refuses_two_layouts_of_the_same_id() =>
		Assert.False(Check("""{"defaultId":"a","logo":"","layouts":[{"id":"a","name":"یک","doc":{"extras":[]}},{"id":"a","name":"دو","doc":{"extras":[]}}]}"""));
}
