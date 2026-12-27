using System.Text.Json;

namespace Server.Api.Inventory;

/// <summary>What the server accepts as shared print layouts: their frame, and pictures only as embedded data.</summary>
public static class PrintTemplateRules
{
	public const int MaxLayouts = 50;

	public static bool IsValid(JsonElement content)
	{
		if (content.ValueKind != JsonValueKind.Object
			|| !content.TryGetProperty("layouts", out var layouts) || layouts.ValueKind != JsonValueKind.Array
			|| layouts.GetArrayLength() is 0 or > MaxLayouts
			|| !IsText(content, "defaultId", 1, 50)
			|| !content.TryGetProperty("logo", out var logo) || !IsPicture(logo))
		{
			return false;
		}

		return layouts.EnumerateArray().All(layout => layout.ValueKind == JsonValueKind.Object
			&& IsText(layout, "id", 1, 50)
			&& IsText(layout, "name", 1, 100)
			&& layout.TryGetProperty("doc", out var doc) && doc.ValueKind == JsonValueKind.Object
			&& PicturesAreEmbedded(doc));
	}

	private static bool IsText(JsonElement owner, string name, int min, int max) =>
		owner.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
		&& value.GetString() is { } text && text.Length >= min && text.Length <= max;

	/// <summary>Empty, or a raster picture carried inside the layout; never an address that a browser would fetch.</summary>
	private static bool IsPicture(JsonElement value) =>
		value.ValueKind == JsonValueKind.String && value.GetString() is { } text
		&& (text.Length == 0
			|| text.StartsWith("data:image/png;base64,", StringComparison.Ordinal)
			|| text.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)
			|| text.StartsWith("data:image/gif;base64,", StringComparison.Ordinal)
			|| text.StartsWith("data:image/webp;base64,", StringComparison.Ordinal));

	private static bool PicturesAreEmbedded(JsonElement doc)
	{
		if (!doc.TryGetProperty("extras", out var extras))
		{
			return true;
		}

		return extras.ValueKind == JsonValueKind.Array && extras.EnumerateArray().All(element =>
			element.ValueKind == JsonValueKind.Object && (!element.TryGetProperty("src", out var source) || IsPicture(source)));
	}
}
