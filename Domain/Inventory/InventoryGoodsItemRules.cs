using System.Globalization;

namespace Domain;

/// <summary>Field rules of a goods item that need no other data.</summary>
public static class InventoryGoodsItemRules
{
	public const int MaxTitle = 200;
	public const int MaxExternalCode = 40;
	public const int MaxTechnicalNumber = 50;
	public const int MaxSpec = 500;
	public const int MaxExtra = 200;
	public const int MaxDescription = 2000;
	public const int MaxReason = 500;
	public const int MaxLookupTitle = 100;
	public const decimal MaxMeasure = 999_999_999m;

	public static string? Invalid(InventoryGoodsItem item)
	{
		if (item.Title.Length == 0)
		{
			return "عنوان را وارد کنید.";
		}

		if (item.Title.Length > MaxTitle || item.LatinTitle.Length > MaxTitle || item.TaxTitle.Length > InventoryTaxId.MaxTitle
			|| item.ExternalCode.Length > MaxExternalCode || item.TechnicalNumber.Length > MaxTechnicalNumber
			|| item.TechnicalSpec.Length > MaxSpec || item.OtherSpec.Length > MaxSpec
			|| item.Extra1.Length > MaxExtra || item.Extra2.Length > MaxExtra || item.Description.Length > MaxDescription)
		{
			return "طول یکی از فیلدهای متنی بیش از حد مجاز است.";
		}

		if (!(item.CanBuy || item.CanSell || item.CanMake || item.IsNonStock))
		{
			return "دست‌کم یکی از انواع کالا را انتخاب کنید.";
		}

		if (item.CanMake && item.IsNonStock)
		{
			return "کالا هم‌زمان «ساختنی» و «غیرموجودی» نمی‌شود.";
		}

		if (item.Kind == InventoryGoodsKind.Service && (item.CanMake || item.HasSerialNumbers || item.HasExpiryDate))
		{
			return "خدمت ساختنی، دارای سریال یا دارای تاریخ مصرف نمی‌شود.";
		}

		if (item.ReservesByFactor && item.ReserveLevel == InventoryReserveLevel.None)
		{
			return "«رزرو بر اساس عامل» با سطح «رزرو ندارد» سازگار نیست.";
		}

		return new[] { item.Length, item.Width, item.Height, item.Weight }.Any(x => x is < 0 or > MaxMeasure)
			? "ابعاد و وزن باید عددی نامنفی و در محدودهٔ مجاز باشد."
			: null;
	}

	/// <summary>The next free row number after the largest one in use, or null when the group is full.</summary>
	public static string? NextSerial(IEnumerable<string> used, InventoryCodeKind kind, int length)
	{
		var alphabet = kind switch
		{
			InventoryCodeKind.Numeric => "0123456789",
			InventoryCodeKind.Alpha => "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
			_ => "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ",
		};
		var taken = used.Where(x => InventoryGoodsGroupRules.CodeFits(x, kind, length)).ToHashSet(StringComparer.Ordinal);
		var current = taken.Count == 0 ? null : taken.Max(StringComparer.Ordinal);
		var next = current is null
			// A numeric row starts at 1; letters start at the first letter.
			? (kind == InventoryCodeKind.Numeric ? 1.ToString(CultureInfo.InvariantCulture).PadLeft(length, '0') : new string(alphabet[0], length))
			: Increment(current, alphabet);
		return next is not null && next.Length == length ? next : null;
	}

	private static string? Increment(string value, string alphabet)
	{
		var digits = value.ToCharArray();
		for (var i = digits.Length - 1; i >= 0; i--)
		{
			var position = alphabet.IndexOf(digits[i], StringComparison.Ordinal);
			if (position < alphabet.Length - 1)
			{
				digits[i] = alphabet[position + 1];
				return new string(digits);
			}

			digits[i] = alphabet[0];
		}

		return null;
	}
}
