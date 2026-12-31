using Domain;
using Microsoft.EntityFrameworkCore;

namespace Server.Api.Inventory;

/// <summary>Attributes and combinations of a goods item: what they may refer to, and how a change is checked.</summary>
public static partial class StorageCenterEndpoints
{
	private static async Task<List<GoodsAttributeOption>> GoodsAttributesAsync(
		Data.DatabaseContext database, Scope scope, CancellationToken cancellationToken)
	{
		var settings = await AttributeSettings(database, scope).AsNoTracking().SingleOrDefaultAsync(cancellationToken);
		return (settings?.Attributes ?? []).OrderBy(x => x.Ordinal).Select(attribute =>
		{
			var keys = attribute.Values.ToDictionary(x => x.Id, x => x.StableKey);
			return new GoodsAttributeOption(attribute.StableKey, attribute.Title,
				attribute.Values.OrderBy(x => x.Code, StringComparer.Ordinal).ThenBy(x => x.Ordinal)
					.Select(x => new GoodsValueOption(
						x.StableKey, x.ParentId is { } parent ? keys[parent] : null, x.Code, x.Title,
						x.Status == InventoryAttributeValueStatus.Active, x.IsGroup))
					.ToList());
		}).ToList();
	}

	/// <summary>
	/// Checks the attributes and combinations and writes them on the item; returns why it cannot be done, or null.
	/// A value or unit the item already has is left alone even if it is inactive now.
	/// </summary>
	private static async Task<IResult?> ApplyVariantsAsync(
		Data.DatabaseContext database, Scope scope, InventoryGoodsItem item, InventoryGoodsVariants sent,
		CancellationToken cancellationToken)
	{
		if (sent.Attributes is null || sent.Combinations is null || sent.Attributes.Any(x => x?.Values is null)
			|| sent.Combinations.Any(x => x?.Values is null))
		{
			return GoodsInvalid("ویژگی‌های کالا درست ارسال نشده است.");
		}

		if (sent.Attributes.Count > InventoryGoodsVariants.MaxAttributes)
		{
			return GoodsInvalid($"هر کالا حداکثر {InventoryGoodsVariants.MaxAttributes} ویژگی می‌گیرد.");
		}

		if (sent.Attributes.Select(x => x.AttributeId).Distinct().Count() != sent.Attributes.Count
			|| sent.Attributes.Any(x => x.Values.Distinct().Count() != x.Values.Count))
		{
			return GoodsInvalid("ویژگی یا مقدار تکراری است.");
		}

		var before = InventoryGoodsVariants.Parse(item.Variants);
		var kept = before.Attributes.SelectMany(x => x.Values).ToHashSet();
		var options = await GoodsAttributesAsync(database, scope, cancellationToken);
		if (sent.Attributes.Any(x => options.All(o => o.Id != x.AttributeId)))
		{
			return GoodsInvalid("ویژگی پیدا نشد.");
		}

		// The order of the attributes is that of the coding settings, whatever order they were ticked in.
		var attributes = new List<InventoryGoodsAttribute>();
		foreach (var option in options)
		{
			if (sent.Attributes.FirstOrDefault(x => x.AttributeId == option.Id) is not { } chosen)
			{
				continue;
			}

			foreach (var id in chosen.Values)
			{
				if (option.Values.FirstOrDefault(x => x.Id == id) is not { } value)
				{
					return GoodsInvalid($"مقدار ویژگی «{option.Title}» پیدا نشد.");
				}

				if (kept.Contains(id))
				{
					continue;
				}

				if (value.IsGroup)
				{
					return GoodsInvalid($"«{value.Title}» گروه است و در کالا انتخاب نمی‌شود.");
				}

				if (!value.IsActive)
				{
					return GoodsRule("inventory_goods_link_inactive", $"«{value.Title}» فعال نیست.");
				}
			}

			// An attribute without a value is not stored: it would count as used and lock its coding settings.
			var values = option.Values.Where(x => chosen.Values.Contains(x.Id)).Select(x => x.Id).ToList();
			if (values.Count > 0)
			{
				attributes.Add(new InventoryGoodsAttribute(option.Id, values));
			}
		}

		var variants = new InventoryGoodsVariants(attributes, []);
		if (variants.CombinationCount() > InventoryGoodsVariants.MaxCombinations)
		{
			return GoodsInvalid($"ترکیب‌ها بیش از {InventoryGoodsVariants.MaxCombinations} می‌شود؛ مقدارهای کمتری انتخاب کنید.");
		}

		var axes = attributes.Where(x => x.Values.Count > 0).ToList();
		var combinations = new Dictionary<string, InventoryGoodsCombination>(StringComparer.Ordinal);
		foreach (var sentCombination in sent.Combinations)
		{
			var values = axes.Select(x => x.Values.Where(sentCombination.Values.Contains).ToList()).ToList();
			// A combination of a value that is no longer chosen is simply gone.
			if (axes.Count == 0 || sentCombination.Values.Count != axes.Count || values.Any(x => x.Count != 1))
			{
				continue;
			}

			if (!Enum.IsDefined(sentCombination.Status))
			{
				return GoodsInvalid("وضعیت ترکیب شناخته‌شده نیست.");
			}

			var combination = sentCombination with
			{
				Values = values.Select(x => x[0]).ToList(),
				UnitId = sentCombination.UnitId == item.UnitId ? null : sentCombination.UnitId,
			};
			if (combination.Status == InventoryGoodsStatus.Active && combination.UnitId is null)
			{
				continue;
			}

			var key = string.Join('|', combination.Values);
			if (!combinations.TryAdd(key, combination))
			{
				return GoodsInvalid("یک ترکیب دوبار ارسال شده است.");
			}

			if (combination.UnitId is { } unitId
				&& before.Combinations.FirstOrDefault(x => string.Join('|', x.Values) == key)?.UnitId != unitId)
			{
				var source = await InheritedFromAsync(database, scope, cancellationToken) ?? scope.PeriodId;
				if (!await database.UnitOfMeasureVersions.AnyAsync(x =>
					x.CompanyId == scope.CompanyId && x.TenantId == scope.TenantId && x.FiscalPeriodId == source
					&& x.UnitOfMeasureId == unitId && !x.IsRemoved && x.Status == UnitOfMeasureStatus.Active, cancellationToken))
				{
					return GoodsRule("inventory_goods_link_inactive", "واحد سنجش ترکیب پیدا نشد یا فعال نیست.");
				}
			}
		}

		item.Variants = (variants with { Combinations = combinations.Values.ToList() }).Serialize();
		return null;
	}

	private static string VariantsText(InventoryGoodsVariants variants, List<GoodsAttributeOption> options) =>
		string.Join("؛ ", variants.Attributes.Select(chosen =>
		{
			var option = options.FirstOrDefault(x => x.Id == chosen.AttributeId);
			var titles = chosen.Values.Select(id => option?.Values.FirstOrDefault(x => x.Id == id)?.Title ?? "؟");
			return $"{option?.Title ?? "؟"}: {string.Join("، ", titles)}";
		}));

	private static string CombinationsText(
		InventoryGoodsVariants variants, List<GoodsAttributeOption> options, Func<Guid, string> unitName)
	{
		var titles = options.SelectMany(x => x.Values).DistinctBy(x => x.Id).ToDictionary(x => x.Id, x => x.Title);
		return string.Join("؛ ", variants.Combinations.Select(x =>
			$"{string.Join(" / ", x.Values.Select(id => titles.GetValueOrDefault(id, "؟")))}: "
			+ GoodsStatusTitles[(int)x.Status] + (x.UnitId is { } unit ? $"، {unitName(unit)}" : string.Empty))
			.Order(StringComparer.Ordinal));
	}
}
