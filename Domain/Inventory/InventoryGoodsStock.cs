using System.Text.Json;

namespace Domain;

/// <summary>
/// What a goods item says about its stock: further units, the warehouses it is kept in, the factors its stock is
/// followed by and what an issue or receipt may do. Records are referred to by the ids that hold in every period.
/// </summary>
public sealed record InventoryGoodsStock(
	IReadOnlyList<InventoryGoodsUnit> Units,
	IReadOnlyList<InventoryGoodsWarehouse> Warehouses,
	IReadOnlyList<InventoryGoodsFactor> Factors,
	InventoryGoodsPolicy? Policy)
{
	public const int MaxUnits = 20;
	public const int MaxWarehouses = 200;
	public const int MaxFactors = 20;

	private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

	public static InventoryGoodsStock Empty { get; } = new([], [], [], null);

	public static InventoryGoodsStock Parse(string? text) =>
		string.IsNullOrEmpty(text) ? Empty : JsonSerializer.Deserialize<InventoryGoodsStock>(text, Options)!;

	/// <summary>Empty text for an item that says nothing.</summary>
	public string Serialize() => Units.Count + Warehouses.Count + Factors.Count == 0 && Policy is null
		? string.Empty
		: JsonSerializer.Serialize(this, Options);

	/// <summary>Why the values cannot be kept, or null. Links to other records are checked by the caller.</summary>
	public string? Invalid(Guid mainUnitId)
	{
		if (Units is null || Warehouses is null || Factors is null || Units.Any(x => x is null)
			|| Warehouses.Any(x => x is null) || Factors.Any(x => x is null))
		{
			return "اطلاعات موجودی کالا درست ارسال نشده است.";
		}

		if (Units.Count > MaxUnits || Warehouses.Count > MaxWarehouses || Factors.Count > MaxFactors)
		{
			return "تعداد واحدها، انبارها یا عامل‌ها بیش از حد مجاز است.";
		}

		if (Units.Any(x => x.UnitId == mainUnitId))
		{
			return "واحد اصلی دوباره به‌عنوان واحد فرعی ثبت نمی‌شود.";
		}

		if (Units.Select(x => x.UnitId).Distinct().Count() != Units.Count
			|| Warehouses.Select(x => x.WarehouseId).Distinct().Count() != Warehouses.Count
			|| Factors.Select(x => x.FactorId).Distinct().Count() != Factors.Count)
		{
			return "واحد، انبار یا عامل تکراری است.";
		}

		if (Units.Any(x => x.Factor <= 0 || x.Factor > InventoryGoodsItemRules.MaxMeasure))
		{
			return "ضریب تبدیل هر واحد فرعی باید بزرگ‌تر از صفر باشد.";
		}

		if (Units.Any(x => x.Tolerance is < 0 or > 100))
		{
			return "تلرانس بین ۰ و ۱۰۰ درصد است.";
		}

		if (Units.SelectMany(x => new[] { x.Weight, x.Length, x.Width, x.Height })
			.Any(x => x is < 0 || x > InventoryGoodsItemRules.MaxMeasure))
		{
			return "وزن و ابعاد واحد منفی یا بیش از حد نیست.";
		}

		if (Units.Count(x => x.IsDefault) > 1)
		{
			return "فقط یک واحد فرعی پیش‌فرض است.";
		}

		if (Warehouses.Any(x => !Enum.IsDefined(x.Status)))
		{
			return "وضعیت انبار کالا شناخته‌شده نیست.";
		}

		if (Factors.Any(x => x.Priority is < 1 or > 999))
		{
			return "اولویت عامل بین ۱ و ۹۹۹ است.";
		}

		return Policy is { } policy && (!Enum.IsDefined(policy.Negative) || !Enum.IsDefined(policy.BelowMinimum)
			|| !Enum.IsDefined(policy.AboveMaximum) || !Enum.IsDefined(policy.Expired) || !Enum.IsDefined(policy.Level))
			? "سیاست کنترل موجودی شناخته‌شده نیست."
			: null;
	}
}

public sealed record InventoryGoodsUnit(
	Guid UnitId, decimal Factor, decimal? Tolerance, decimal? Weight, decimal? Length, decimal? Width, decimal? Height,
	bool IsDefault);

public sealed record InventoryGoodsWarehouse(Guid WarehouseId, InventoryGoodsStatus Status);

public sealed record InventoryGoodsFactor(
	Guid FactorId, int Priority, bool AffectsPrice, bool InStocktaking, bool OptionalInDraft);

/// <summary>Null on an item means the defaults; no document reads it yet.</summary>
public sealed record InventoryGoodsPolicy(
	InventoryPolicyMode Negative, InventoryPolicyMode BelowMinimum, InventoryPolicyMode AboveMaximum,
	InventoryPolicyMode Expired, InventoryPolicyLevel Level, bool CheckBackdated);

public enum InventoryPolicyMode
{
	Allow = 0,
	Warn = 1,
	Block = 2,
}

public enum InventoryPolicyLevel
{
	Company = 0,
	Warehouse = 1,
	Variant = 2,
}
