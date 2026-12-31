using System.Text.Json;

namespace Domain;

/// <summary>
/// How a barcode is built: its parts in order, and which of its digits fill which document values. Kept on a
/// barcode pattern entry of the goods lists.
/// </summary>
public sealed record InventoryBarcodePattern(
	string Code, bool Once, string? Note, IReadOnlyList<InventoryBarcodePart> Parts,
	IReadOnlyList<InventoryBarcodeValue> Values)
{
	public const int MaxRows = 40;
	public const int MaxPartLength = 100;

	private static readonly string[] PartKinds = ["spec", "attr", "desc", "other"];
	private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

	public static InventoryBarcodePattern? Parse(string? text) =>
		string.IsNullOrEmpty(text) ? null : JsonSerializer.Deserialize<InventoryBarcodePattern>(text, Options);

	public string Serialize() => JsonSerializer.Serialize(this, Options);

	public string? Invalid()
	{
		if (string.IsNullOrWhiteSpace(Code) || Code.Length > 20)
		{
			return "کد الگو را وارد کنید (حداکثر ۲۰ نویسه).";
		}

		if (Note?.Length > 500 || Parts is null || Values is null || Parts.Count > MaxRows || Values.Count > MaxRows
			|| Parts.Any(x => x is null) || Values.Any(x => x is null))
		{
			return "اطلاعات الگو بیش از حد مجاز است.";
		}

		foreach (var part in Parts)
		{
			if (part.Length is < 1 or > MaxPartLength)
			{
				return "طول هر جزء الگو بین ۱ تا ۱۰۰ است.";
			}

			if (!PartKinds.Contains(part.Kind) || part.Spec?.Length > 100 || part.Mode?.Length > 50 || part.Text?.Length > 200
				|| (part.Kind == "spec" && string.IsNullOrWhiteSpace(part.Spec))
				|| (part.Kind == "attr" && part.AttributeId is null)
				|| (part.Kind == "desc" && (string.IsNullOrWhiteSpace(part.Mode) || string.IsNullOrWhiteSpace(part.Text))))
			{
				return "اجزای الگو کامل نیست.";
			}
		}

		var total = Parts.Sum(x => x.Length);
		var taken = 0;
		foreach (var value in Values.OrderBy(x => x.From))
		{
			if (string.IsNullOrWhiteSpace(value.Type) || value.Type.Length > 100)
			{
				return "در مقداردهی اسناد، «نوع» را انتخاب کنید.";
			}

			if (value.From < 1 || value.To < value.From || (total > 0 && value.To > total))
			{
				return "بازهٔ رقم‌های مقداردهی اسناد درست نیست.";
			}

			if (value.From <= taken)
			{
				return "بازهٔ رقم‌ها در مقداردهی اسناد هم‌پوشانی دارد.";
			}

			taken = value.To;
		}

		return null;
	}
}

public sealed record InventoryBarcodePart(
	int Length, string Kind, string? Spec, Guid? AttributeId, string? Mode, string? Text);

public sealed record InventoryBarcodeValue(string Type, int From, int To);
