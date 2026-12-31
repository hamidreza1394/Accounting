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
	InventoryGoodsPolicy? Policy,
	IReadOnlyList<InventoryGoodsBarcode>? Barcodes = null,
	IReadOnlyList<Guid>? Patterns = null,
	IReadOnlyList<InventoryGoodsSubstitute>? Substitutes = null,
	IReadOnlyList<InventoryGoodsReorder>? Reorders = null,
	IReadOnlyList<InventoryGoodsNote>? Notes = null,
	IReadOnlyList<InventoryGoodsFormula>? Formulas = null,
	InventoryGoodsCurrencies? Currency = null,
	InventoryGoodsSaleStop? SaleStop = null,
	InventoryGoodsCombinationTaxes? CombinationTaxes = null,
	InventoryGoodsSubsidiary? Subsidiary = null,
	IReadOnlyList<Guid>? Groupings = null)
{
	public const int MaxUnits = 20;
	public const int MaxWarehouses = 200;
	public const int MaxFactors = 20;
	public const int MaxBarcodes = 500;
	public const int MaxBarcodeLength = 64;
	public const int MaxSubstitutes = 50;
	public const int MaxNotes = 100;
	public const int MaxFormulas = 20;
	public const int MaxCurrencies = 30;
	public const int MaxComponents = 100;
	public const int MaxGroupings = 50;

	private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

	public static InventoryGoodsStock Empty { get; } = new([], [], [], null);

	public static InventoryGoodsStock Parse(string? text) =>
		string.IsNullOrEmpty(text) ? Empty : JsonSerializer.Deserialize<InventoryGoodsStock>(text, Options)!;

	/// <summary>Empty text for an item that says nothing.</summary>
	public string Serialize() => Units.Count + Warehouses.Count + Factors.Count + (Barcodes?.Count ?? 0) + (Patterns?.Count ?? 0) + (Substitutes?.Count ?? 0) + (Reorders?.Count ?? 0)
		+ (Notes?.Count ?? 0) + (Formulas?.Count ?? 0) + (Groupings?.Count ?? 0) == 0 && Policy is null && Currency is null && SaleStop is null && CombinationTaxes is null && Subsidiary is null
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

		if (Patterns is { } patterns && (patterns.Count > MaxFactors || patterns.Distinct().Count() != patterns.Count))
		{
			return "الگوی بارکد تکراری یا بیش از حد است.";
		}

		if (SupplyInvalid() is { } supplyError)
		{
			return supplyError;
		}

		if (SaleStop is { On: true } stop && (string.IsNullOrWhiteSpace(stop.Reason) || stop.Reason.Length > InventoryGoodsSaleStop.MaxReason
			|| stop.Combinations is { Count: > InventoryGoodsVariants.MaxCombinations }
			|| (stop.Combinations ?? []).Any(x => x is null || x.Count is 0 or > 10)))
		{
			return "دلیل توقف فروش را بنویسید (حداکثر ۸۰ نویسه) و ترکیب‌ها را درست انتخاب کنید.";
		}

		if (CombinationTaxes is { } taxes && (taxes.Rows is null || taxes.Rows.Count > InventoryGoodsVariants.MaxCombinations
			|| taxes.Rows.Any(x => x?.Combination is null || x.Combination.Count is 0 or > 10)
			|| taxes.Rows.Select(x => string.Join(',', x.Combination.Order())).Distinct().Count() != taxes.Rows.Count))
		{
			return "شناسهٔ مالیاتی ترکیب‌ها درست ارسال نشده است.";
		}

		if (Subsidiary is { } subsidiary && (subsidiary.Code is null || subsidiary.Title is null
			|| subsidiary.Code.Length > InventoryGoodsSubsidiary.MaxCode || !subsidiary.Code.All(char.IsAsciiDigit)
			|| subsidiary.Title.Length > InventoryGoodsSubsidiary.MaxTitle))
		{
			return "کد تفصیلی باید حداکثر ۲۰ رقم و عنوان آن حداکثر ۲۰۰ نویسه باشد.";
		}

		if (Groupings is { } groupings && (groupings.Count > MaxGroupings || groupings.Distinct().Count() != groupings.Count))
		{
			return "گروه‌بندی تکراری یا بیش از حد مجاز است.";
		}

		if (Currency?.Invalid() is { } currencyError)
		{
			return currencyError;
		}

		if (FormulasInvalid() is { } formulaError)
		{
			return formulaError;
		}

		if (BarcodesInvalid(mainUnitId) is { } barcodeError)
		{
			return barcodeError;
		}

		return Policy is { } policy && (!Enum.IsDefined(policy.Negative) || !Enum.IsDefined(policy.BelowMinimum)
			|| !Enum.IsDefined(policy.AboveMaximum) || !Enum.IsDefined(policy.Expired) || !Enum.IsDefined(policy.Level))
			? "سیاست کنترل موجودی شناخته‌شده نیست."
			: null;
	}

	private string? SupplyInvalid()
	{
		if (Substitutes is { } substitutes && (substitutes.Count > MaxSubstitutes || substitutes.Any(x => x is null)
			|| substitutes.Any(x => x.Combination is { Count: 0 or > 10 })
			|| substitutes.Select(x => (x.GoodsId, string.Join(',', (x.Combination ?? []).Order()))).Distinct().Count() != substitutes.Count
			|| substitutes.Any(x => x.Priority is < 1 or > 999 || x.Ratio <= 0 || x.Ratio > InventoryGoodsItemRules.MaxMeasure)))
		{
			return "کالای جایگزین تکراری نیست؛ اولویت ۱ تا ۹۹۹ و نسبت مقداری بزرگ‌تر از صفر است.";
		}

		if (Reorders is { } reorders)
		{
			if (reorders.Count > MaxWarehouses || reorders.Any(x => x is null)
				|| reorders.Select(x => x.CenterId).Distinct().Count() != reorders.Count)
			{
				return "هر مرکز نگهداری یک ردیف سفارش‌گذاری دارد.";
			}

			if (reorders.Any(x => new[] { x.Safety, x.Minimum, x.Maximum, x.Point, x.EconomicQuantity, x.Orderable, x.MonthlyUse }
					.Any(value => value is < 0 || value > InventoryGoodsItemRules.MaxMeasure)
				|| x.LeadDays is < 0 or > 3650
				|| new[] { x.PlanCode, x.PeakFrom, x.PeakTo, x.PreviousCode }.Any(value => value?.Length > 40)
				|| x.Note?.Length > 500))
			{
				return "مقدارهای سفارش‌گذاری منفی یا بیش از حد مجاز نیست.";
			}

			if (reorders.Any(x => x.Minimum > x.Maximum))
			{
				return "حداقل موجودی از حداکثر موجودی بیشتر است.";
			}
		}

		return Notes is { } notes && (notes.Count > MaxNotes || notes.Any(x => x is null
			|| string.IsNullOrWhiteSpace(x.Title) || x.Title.Length > 100 || x.Text?.Length > 2000))
			? "هر یادداشت عنوان دارد (حداکثر ۱۰۰ نویسه) و متن آن تا ۲۰۰۰ نویسه است."
			: null;
	}

	private string? FormulasInvalid()
	{
		if (Formulas is not { } formulas)
		{
			return null;
		}

		if (formulas.Count > MaxFormulas || formulas.Any(x => x is null || x.Items is null || x.Items.Count > MaxComponents
			|| x.Items.Any(item => item is null)))
		{
			return "تعداد فرمول‌ها یا اجزا بیش از حد مجاز است.";
		}

		if (formulas.Any(x => string.IsNullOrWhiteSpace(x.Code) || x.Code.Length > 20
			|| string.IsNullOrWhiteSpace(x.Title) || x.Title.Length > 100 || x.Note?.Length > 500))
		{
			return "کد و عنوان هر فرمول را وارد کنید.";
		}

		if (formulas.Select(x => x.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != formulas.Count)
		{
			return "کد فرمول تکراری است.";
		}

		if (formulas.Any(x => x.Base <= 0 || x.Base > InventoryGoodsItemRules.MaxMeasure
			|| x.Items.Any(item => item.Quantity <= 0 || item.Quantity > InventoryGoodsItemRules.MaxMeasure || item.Waste is < 0 or > 1000)))
		{
			return "مقدار مبنا و مقدار هر جزء بزرگ‌تر از صفر و ضایعات بین ۰ تا ۱۰۰۰ درصد است.";
		}

		return formulas.Any(x => x.Items.Select(item => item.GoodsId).Distinct().Count() != x.Items.Count)
			? "هر کالا در یک فرمول یک بار می‌آید."
			: null;
	}

	/// <summary>Every item used by any formula.</summary>
	public IEnumerable<Guid> Components() => (Formulas ?? []).SelectMany(x => x.Items).Select(x => x.GoodsId).Distinct();

	/// <summary>Two barcodes are the same when they differ only in letter case.</summary>
	private string? BarcodesInvalid(Guid mainUnitId)
	{
		if (Barcodes is not { Count: > 0 } barcodes)
		{
			return null;
		}

		if (barcodes.Count > MaxBarcodes || barcodes.Any(x => x is null))
		{
			return "تعداد بارکدها بیش از حد مجاز است.";
		}

		if (barcodes.Any(x => string.IsNullOrEmpty(x.Code) || x.Code.Length > MaxBarcodeLength
			|| x.Code.Any(c => c is < '!' or > '~' or '"' or '\\')))
		{
			return "بارکد ۱ تا ۶۴ نویسهٔ لاتین بدون فاصله است.";
		}

		if (barcodes.Select(x => x.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != barcodes.Count)
		{
			return "بارکد در همین کالا تکراری است.";
		}

		if (barcodes.Any(x => x.UnitId is { } unit && unit != mainUnitId && Units.All(u => u.UnitId != unit)))
		{
			return "واحد بارکد باید واحد اصلی یا یکی از واحدهای فرعی کالا باشد.";
		}

		if (barcodes.Any(x => x.Combination is { } values
			&& (values.Count > 10 || values.Contains(Guid.Empty) || values.Distinct().Count() != values.Count)))
		{
			return "ترکیب ویژگی بارکد معتبر نیست.";
		}

		return barcodes.Where(x => x.IsDefault).GroupBy(x => x.CombinationKey).Any(x => x.Count() > 1)
			? "برای کالا یا هر ترکیب فقط یک بارکد پیش‌فرض است."
			: null;
	}
}

/// <summary>A barcode of the item or, with a combination, of one of its combinations. A null unit is the main unit.</summary>
public sealed record InventoryGoodsBarcode(
	string Code, Guid? UnitId, bool IsDefault, bool IsActive, IReadOnlyList<Guid>? Combination)
{
	/// <summary>The same value ids in any order give the same key; empty for the item itself.</summary>
	internal string CombinationKey => Combination is { Count: > 0 } ? string.Join(',', Combination.Order()) : string.Empty;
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

/// <summary>
/// Another item that can be issued instead of this one; <see cref="Reverse"/> says the opposite also holds. A
/// <see cref="Combination"/> limits it to one attribute combination of this item; null means the whole item.
/// </summary>
public sealed record InventoryGoodsSubstitute(Guid GoodsId, int Priority, decimal Ratio, bool Reverse, IReadOnlyList<Guid>? Combination = null);

/// <summary>New sales are stopped; stock and purchase go on. No combinations means the whole item.</summary>
public sealed record InventoryGoodsSaleStop(
	bool On, string Reason, DateOnly? Until, IReadOnlyList<IReadOnlyList<Guid>>? Combinations)
{
	public const int MaxReason = 80;
}

/// <summary>The item's subsidiary account; both empty means none.</summary>
public sealed record InventoryGoodsSubsidiary(string Code, string Title)
{
	public const int MaxCode = 20;
	public const int MaxTitle = 200;
}

/// <summary>A tax identifier of its own for one combination; the others use the item's.</summary>
public sealed record InventoryGoodsCombinationTax(IReadOnlyList<Guid> Combination, Guid TaxId);

/// <summary>Switched off, the rows are kept and the item's identifier counts for every combination.</summary>
public sealed record InventoryGoodsCombinationTaxes(bool Enabled, IReadOnlyList<InventoryGoodsCombinationTax> Rows);

/// <summary>One currency of the item or of one combination of it.</summary>
public sealed record InventoryGoodsCurrency(Guid CurrencyId, bool IsDefault, bool IsActive, bool Warehouse, bool Sale);

/// <summary>Null rows follow the item's own currencies.</summary>
public sealed record InventoryGoodsCombinationCurrency(
	IReadOnlyList<Guid> Combination, bool IsActive, IReadOnlyList<InventoryGoodsCurrency>? Rows);

/// <summary>The currencies an item is handled in; no document reads them yet.</summary>
public sealed record InventoryGoodsCurrencies(
	bool Enabled, bool PerCombination, IReadOnlyList<InventoryGoodsCurrency> Rows,
	IReadOnlyList<InventoryGoodsCombinationCurrency> Combinations)
{
	/// <summary>Every currency named anywhere in the structure.</summary>
	public IEnumerable<Guid> Ids() => (Rows ?? [])
		.Concat((Combinations ?? []).SelectMany(x => x.Rows ?? [])).Select(x => x.CurrencyId).Distinct();

	internal string? Invalid()
	{
		if (Rows is null || Combinations is null || Combinations.Count > InventoryGoodsVariants.MaxCombinations
			|| Combinations.Any(x => x?.Combination is null || x.Combination.Count is 0 or > 10)
			|| Combinations.Select(x => string.Join(',', x.Combination.Order())).Distinct().Count() != Combinations.Count)
		{
			return "اطلاعات ارزی درست ارسال نشده است.";
		}

		foreach (var rows in Combinations.Select(x => x.Rows).Append(Rows))
		{
			if (rows is null)
			{
				continue;
			}

			if (rows.Count > InventoryGoodsStock.MaxCurrencies || rows.Any(x => x is null)
				|| rows.Select(x => x.CurrencyId).Distinct().Count() != rows.Count)
			{
				return "یک ارز دو بار ثبت نمی‌شود.";
			}

			if (rows.Count(x => x.IsDefault) != (rows.Any(x => x.IsActive) ? 1 : 0)
				|| rows.Any(x => x.IsDefault && !x.IsActive))
			{
				return "از ارزهای فعال هر بخش دقیقاً یکی باید پیش‌فرض باشد.";
			}
		}

		return null;
	}
}

/// <summary>What a storage center keeps of the item and when it orders more; no document reads it yet.</summary>
public sealed record InventoryGoodsReorder(
	Guid CenterId, decimal? Safety, decimal? Minimum, decimal? Maximum, decimal? Point, decimal? EconomicQuantity,
	decimal? Orderable, int? LeadDays, decimal? MonthlyUse, string? PlanCode, string? PeakFrom, string? PeakTo,
	string? PreviousCode, string? Note);

public sealed record InventoryGoodsNote(string Title, string? Text, bool Pinned);

/// <summary>One way to make <see cref="Base"/> units of the item from its components.</summary>
public sealed record InventoryGoodsFormula(
	string Code, string Title, decimal Base, string? Note, IReadOnlyList<InventoryGoodsComponent> Items);

/// <summary>A null unit is the component's main unit.</summary>
public sealed record InventoryGoodsComponent(Guid GoodsId, decimal Quantity, Guid? UnitId, decimal? Waste);
