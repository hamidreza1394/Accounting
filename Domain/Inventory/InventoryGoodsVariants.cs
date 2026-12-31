using System.Text.Json;

namespace Domain;

/// <summary>
/// The attributes of one goods item and what differs per combination of their values. Attributes and values are
/// referred to by their stable keys, so the links hold in every fiscal period. Combinations themselves are not
/// stored: they are every way of picking one value of each attribute, and only one that differs from the item
/// (not active, or with a unit of its own) has an entry.
/// </summary>
public sealed record InventoryGoodsVariants(
	IReadOnlyList<InventoryGoodsAttribute> Attributes, IReadOnlyList<InventoryGoodsCombination> Combinations)
{
	public const int MaxAttributes = 10;
	public const int MaxCombinations = 200;

	private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

	public static InventoryGoodsVariants Empty { get; } = new([], []);

	public static InventoryGoodsVariants Parse(string? text) =>
		string.IsNullOrEmpty(text) ? Empty : JsonSerializer.Deserialize<InventoryGoodsVariants>(text, Options)!;

	/// <summary>Empty text for an item without attributes.</summary>
	public string Serialize() => Attributes.Count == 0 ? string.Empty : JsonSerializer.Serialize(this, Options);

	/// <summary>How many combinations the chosen values make; an attribute without a value takes no part.</summary>
	public long CombinationCount()
	{
		var chosen = Attributes.Where(x => x.Values.Count > 0).ToList();
		return chosen.Count == 0
			? 0
			: chosen.Aggregate(1L, (count, x) => Math.Min(count * x.Values.Count, MaxCombinations + 1L));
	}
}

public sealed record InventoryGoodsAttribute(Guid AttributeId, IReadOnlyList<Guid> Values);

/// <summary>One value of each attribute that has values, in the order of the attributes.</summary>
public sealed record InventoryGoodsCombination(IReadOnlyList<Guid> Values, InventoryGoodsStatus Status, Guid? UnitId);
