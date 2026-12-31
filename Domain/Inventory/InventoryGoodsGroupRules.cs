namespace Domain;

/// <summary>What a goods group must look like in the coding layer it belongs to (D-182).</summary>
public static class InventoryGoodsGroupRules
{
	public const int MaxTitleLength = 100;

	/// <summary>The code as it is stored: ASCII digits and capital letters without spaces.</summary>
	public static string Code(string? code) => StorageCenterRules.Digits(code).ToUpperInvariant();

	public static bool CodeFits(string code, InventoryCodeKind kind, int length) =>
		code.Length == length && kind switch
		{
			InventoryCodeKind.Numeric => code.All(char.IsAsciiDigit),
			InventoryCodeKind.Alpha => code.All(char.IsAsciiLetterUpper),
			_ => code.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)),
		};

	/// <summary>Why the group cannot be stored as written, or null. The values are already cleaned.</summary>
	public static string? Invalid(string code, string title, string latinTitle, string layer, InventoryCodeKind kind, int length)
	{
		if (title.Length == 0)
		{
			return "عنوان را وارد کنید.";
		}

		if (title.Length > MaxTitleLength || latinTitle.Length > MaxTitleLength)
		{
			return "عنوان حداکثر ۱۰۰ نویسه است.";
		}

		if (CodeFits(code, kind, length))
		{
			return null;
		}

		var kindTitle = kind switch
		{
			InventoryCodeKind.Numeric => "عددی",
			InventoryCodeKind.Alpha => "حرفی",
			_ => "حرف و عدد",
		};
		var size = string.Concat(length.ToString(System.Globalization.CultureInfo.InvariantCulture)
			.Select(c => (char)('۰' + (c - '0'))));
		return $"کد «{layer}» باید {kindTitle} و دقیقاً {size} نویسه باشد.";
	}
}
