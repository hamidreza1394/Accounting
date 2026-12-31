using System.Text.Json;

namespace Server.Api.Inventory;

/// <summary>
/// What the server accepts as shared print layouts: their frame, the elements the designer draws, and pictures only
/// as embedded raster data. A store that fails here is refused whole, so a browser never receives content it cannot
/// read back.
/// </summary>
public static class PrintTemplateRules
{
	public const int MaxLayouts = 50;

	/// <summary>The elements of one layout; the designer cannot draw more than this usefully.</summary>
	public const int MaxElements = 120;

	public const int MaxColumns = 100;

	private static readonly string[] ElementTypes =
		["text", "sign", "stamp", "image", "line", "rect", "qr", "bar", "field"];

	private static readonly string[] FieldKinds = ["company", "date", "user", "count", "period"];

	private static readonly string[] Aligns = ["right", "center", "left"];

	/// <summary>Names the reader would find on every object, never on one of its rows.</summary>
	private static readonly string[] PrototypeKeys =
	[
		"__proto__", "constructor", "prototype", "toString", "valueOf", "toLocaleString", "hasOwnProperty",
		"isPrototypeOf", "propertyIsEnumerable",
	];

	private static readonly string[] Kinds = ["list", "card"];

	private static readonly string[] Themes = ["formal", "minimal", "color"];

	private static readonly string[] Sizes = ["A4", "A5"];

	private static readonly string[] Orients = ["p", "l"];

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

		var ids = new HashSet<string>(StringComparer.Ordinal);
		foreach (var layout in layouts.EnumerateArray())
		{
			if (layout.ValueKind != JsonValueKind.Object
				|| !IsText(layout, "id", 1, 50) || !ids.Add(layout.GetProperty("id").GetString()!)
				|| !IsText(layout, "name", 1, 100)
				|| !layout.TryGetProperty("doc", out var doc) || !IsDoc(doc))
			{
				return false;
			}
		}

		// The default one must be a layout of the set, or the reader cannot tell which print the default is.
		return ids.Contains(content.GetProperty("defaultId").GetString()!);
	}

	private static bool IsDoc(JsonElement doc)
	{
		if (doc.ValueKind != JsonValueKind.Object)
		{
			return false;
		}

		if ((doc.TryGetProperty("kind", out var kind) && !IsOne(kind, Kinds))
			|| (doc.TryGetProperty("theme", out var theme) && !IsOne(theme, Themes))
			|| (doc.TryGetProperty("size", out var size) && !IsOne(size, Sizes))
			|| (doc.TryGetProperty("orient", out var orient) && !IsOne(orient, Orients)))
		{
			return false;
		}

		foreach (var (name, max) in new[] { ("title", 120), ("watermark", 40), ("footer", 120), ("accent", 32) })
		{
			if (doc.TryGetProperty(name, out var text) && !IsTextValue(text, 0, max))
			{
				return false;
			}
		}

		// The sort and the group name one of the print's own columns; anything else (a prototype key, say) would
		// reach the reader as a value it cannot use.
		if ((doc.TryGetProperty("sortBy", out var sortBy) && !IsKey(sortBy))
			|| (doc.TryGetProperty("groupBy", out var groupBy) && !IsKey(groupBy)))
		{
			return false;
		}

		// A page without room for a row, or a row of no height, divides by zero in the reader's pagination.
		foreach (var (name, min) in new[] { ("margin", 0.0), ("font", 1.0), ("rowH", 1.0) })
		{
			if (doc.TryGetProperty(name, out var number) && !IsNumber(number, min, 1000))
			{
				return false;
			}
		}

		foreach (var name in new[]
		{
			"logo", "company", "date", "user", "pageNo", "total", "zebra", "borders", "rowNo", "mark", "summary", "bw",
		})
		{
			if (doc.TryGetProperty(name, out var flag) && flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
			{
				return false;
			}
		}

		foreach (var name in new[] { "statuses", "sec" })
		{
			if (doc.TryGetProperty(name, out var map) && !IsBooleanMap(map))
			{
				return false;
			}
		}

		return ColumnsAreSound(doc) && ElementsAreSound(doc);
	}

	/// <summary>Each column names one of the print's own columns and carries its own width and visibility.</summary>
	private static bool ColumnsAreSound(JsonElement doc)
	{
		if (!doc.TryGetProperty("cols", out var cols))
		{
			return true;
		}

		if (cols.ValueKind != JsonValueKind.Array || cols.GetArrayLength() > MaxColumns)
		{
			return false;
		}

		foreach (var column in cols.EnumerateArray())
		{
			if (column.ValueKind != JsonValueKind.Object
				|| !IsText(column, "id", 1, 32)
				|| !column.TryGetProperty("on", out var on) || on.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
				|| !column.TryGetProperty("w", out var width) || !IsNumber(width, 0, 1000))
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// A stored element is drawn by field name, so each one must carry the type and the geometry the designer reads;
	/// an element of an unknown type, or one whose <c>type</c> is not a string at all, breaks every reader.
	/// </summary>
	private static bool ElementsAreSound(JsonElement doc)
	{
		if (!doc.TryGetProperty("extras", out var extras))
		{
			return true;
		}

		if (extras.ValueKind != JsonValueKind.Array || extras.GetArrayLength() > MaxElements)
		{
			return false;
		}

		foreach (var element in extras.EnumerateArray())
		{
			if (element.ValueKind != JsonValueKind.Object
				|| !IsOne(element, "type", ElementTypes)
				|| !element.TryGetProperty("id", out var id) || !IsNumber(id, 0, int.MaxValue)
				|| !element.TryGetProperty("x", out var x) || !IsNumber(x, -10000, 10000)
				|| !element.TryGetProperty("y", out var y) || !IsNumber(y, -10000, 10000)
				|| !element.TryGetProperty("w", out var width) || !IsNumber(width, 0, 10000))
			{
				return false;
			}

			if ((element.TryGetProperty("fs", out var size) && !IsNumber(size, 0, 400))
				|| (element.TryGetProperty("text", out var text) && !IsTextValue(text, 0, 300))
				|| (element.TryGetProperty("color", out var color) && !IsTextValue(color, 0, 32))
				|| (element.TryGetProperty("align", out var align) && !IsOne(align, Aligns))
				|| (element.TryGetProperty("field", out var field) && !IsOne(field, FieldKinds))
				|| (element.TryGetProperty("src", out var source) && !IsPicture(source)))
			{
				return false;
			}

			foreach (var name in new[] { "lock", "bold" })
			{
				if (element.TryGetProperty(name, out var flag) && flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
				{
					return false;
				}
			}
		}

		return true;
	}

	private static bool IsBooleanMap(JsonElement value) =>
		value.ValueKind == JsonValueKind.Object
		&& value.EnumerateObject().All(property => property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False);

	private static bool IsOne(JsonElement owner, string name, string[] allowed) =>
		owner.TryGetProperty(name, out var property) && IsOne(property, allowed);

	private static bool IsOne(JsonElement value, string[] allowed) =>
		value.ValueKind == JsonValueKind.String && allowed.Contains(value.GetString()!, StringComparer.Ordinal);

	private static bool IsNumber(JsonElement value, double min, double max) =>
		value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number)
		&& double.IsFinite(number) && number >= min && number <= max;

	private static bool IsText(JsonElement owner, string name, int min, int max) =>
		owner.TryGetProperty(name, out var value) && IsTextValue(value, min, max);

	/// <summary>A column name: letters, digits, dash and underscore, and never a name of the prototype chain.</summary>
	private static bool IsKey(JsonElement value) =>
		value.ValueKind == JsonValueKind.String && value.GetString() is { Length: <= 32 } text
		&& text.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_')
		&& !PrototypeKeys.Contains(text, StringComparer.Ordinal);

	private static bool IsTextValue(JsonElement value, int min, int max) =>
		value.ValueKind == JsonValueKind.String && value.GetString() is { } text
		&& text.Length >= min && text.Length <= max;

	/// <summary>Empty, or a raster picture carried inside the layout; never an address that a browser would fetch.</summary>
	private static bool IsPicture(JsonElement value) =>
		value.ValueKind == JsonValueKind.String && value.GetString() is { } text
		&& (text.Length == 0
			|| text.StartsWith("data:image/png;base64,", StringComparison.Ordinal)
			|| text.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal)
			|| text.StartsWith("data:image/gif;base64,", StringComparison.Ordinal)
			|| text.StartsWith("data:image/webp;base64,", StringComparison.Ordinal));
}
