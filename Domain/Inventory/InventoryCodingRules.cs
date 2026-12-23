using System.Globalization;
using System.Text;

namespace Domain;

/// <summary>The submitted form, before it is mapped onto entities.</summary>
public sealed record InventoryCodingDraft(
	string? Separator,
	bool AutoCode,
	InventorySerialDraft? ItemSerial,
	int WarehouseCodeLength,
	int StorageCenterCodeLength,
	InventoryRulesDraft? Rules,
	IReadOnlyList<InventoryLayerDraft>? Layers,
	IReadOnlyList<InventoryAttributeDraft>? Attributes);

public sealed record InventorySerialDraft(bool Enabled, string? Kind, int Length);

public sealed record InventoryRulesDraft(
	bool AllowManualCode,
	bool UniqueName,
	bool UniqueLatinName,
	bool AllowRenameWithTransactions,
	bool LastLayerOnly);

public sealed record InventoryLayerDraft(Guid? Id, string? Title, string? Kind, int Length);

public sealed record InventoryAttributeDraft(
	Guid? Id,
	string? Title,
	string? Kind,
	int Length,
	bool IsTree,
	IReadOnlyList<InventoryValueDraft>? Values,
	IReadOnlyList<InventoryLayerDraft>? Levels);

public sealed record InventoryValueDraft(Guid? Id, string? Title, string? Code);

/// <summary>Server-side rules of the inventory coding settings (D-155). Pure; no data access.</summary>
public static class InventoryCodingRules
{
	public const int MaxLayers = 10;
	public const int MaxLayerLength = 6;
	public const int MaxAttributes = 10;
	public const int MaxAttributeLength = 20;
	public const int MaxTreeLevels = 10;
	public const int MaxValues = 200;
	public const int MaxTitleLength = 100;
	public const int MinSerialLength = 3;
	public const int MaxSerialLength = 6;
	public const int MaxSiteCodeLength = 6;

	public static readonly IReadOnlyList<string> Separators = ["-", ".", "/", ""];

	public static string KindName(InventoryCodeKind kind) => kind switch
	{
		InventoryCodeKind.Alpha => "alpha",
		InventoryCodeKind.AlphaNumeric => "alphanumeric",
		_ => "numeric",
	};

	public static InventoryCodeKind? ParseKind(string? value) => value switch
	{
		"numeric" => InventoryCodeKind.Numeric,
		"alpha" => InventoryCodeKind.Alpha,
		"alphanumeric" => InventoryCodeKind.AlphaNumeric,
		_ => null,
	};

	/// <summary>Trims, turns Persian and Arabic digits into ASCII and upper-cases Latin letters.</summary>
	public static string NormalizeCode(string? code)
	{
		var builder = new StringBuilder();
		foreach (var c in (code ?? string.Empty).Trim())
		{
			builder.Append(c switch
			{
				>= '۰' and <= '۹' => (char)('0' + (c - '۰')),
				>= '٠' and <= '٩' => (char)('0' + (c - '٠')),
				>= 'a' and <= 'z' => char.ToUpperInvariant(c),
				_ => c,
			});
		}

		return builder.ToString();
	}

	public static string NormalizeTitle(string? title) =>
		(title ?? string.Empty).Trim().Replace('ي', 'ی').Replace('ك', 'ک');

	/// <summary>Returns every problem of the draft as a Persian message; an empty list means it can be saved.</summary>
	public static IReadOnlyList<string> Validate(InventoryCodingDraft draft)
	{
		ArgumentNullException.ThrowIfNull(draft);
		var errors = new List<string>();

		if (draft.Separator is null || !Separators.Contains(draft.Separator))
		{
			errors.Add("جداکننده انتخاب‌شده معتبر نیست.");
		}

		if (draft.Rules is null)
		{
			errors.Add("قواعد کدگذاری ارسال نشده است.");
		}

		if (draft.ItemSerial is null || ParseKind(draft.ItemSerial.Kind) is null)
		{
			errors.Add("تنظیم ردیف کالا معتبر نیست.");
		}
		else if (draft.ItemSerial.Length is < MinSerialLength or > MaxSerialLength)
		{
			errors.Add($"طول ردیف کالا باید از {Fa(MinSerialLength)} تا {Fa(MaxSerialLength)} باشد.");
		}

		if (draft.WarehouseCodeLength is < 1 or > MaxSiteCodeLength)
		{
			errors.Add($"طول کد انبار باید از ۱ تا {Fa(MaxSiteCodeLength)} باشد.");
		}

		if (draft.StorageCenterCodeLength is < 1 or > MaxSiteCodeLength)
		{
			errors.Add($"طول کد مرکز نگهداری باید از ۱ تا {Fa(MaxSiteCodeLength)} باشد.");
		}

		var layers = draft.Layers ?? [];
		if (layers.Count is < 1 or > MaxLayers || layers.Any(layer => layer is null))
		{
			errors.Add($"تعداد لایه‌های کدینگ باید از ۱ تا {Fa(MaxLayers)} باشد.");
		}
		else
		{
			ValidateTitles(errors, layers.Select(layer => layer.Title), "لایه کدینگ");
			ValidateSegments(errors, layers, "لایه کدینگ", MaxLayerLength);
		}

		if (draft.Attributes is null)
		{
			// Refused rather than read as "no attributes", which would delete the saved ones.
			errors.Add("فهرست ویژگی‌ها ارسال نشده است.");
		}

		var attributes = draft.Attributes ?? [];
		if (attributes.Count > MaxAttributes || attributes.Any(attribute => attribute is null))
		{
			errors.Add($"تعداد ویژگی‌ها حداکثر {Fa(MaxAttributes)} است.");
			return errors;
		}

		ValidateTitles(errors, attributes.Select(attribute => attribute.Title), "ویژگی");
		for (var index = 0; index < attributes.Count; index++)
		{
			ValidateAttribute(errors, attributes[index], index);
		}

		// The form never repeats an id. Two rows with one id would let the second hide a change of the first from the locks.
		var ids = layers.Select(layer => layer?.Id)
			.Concat(attributes.Select(attribute => attribute.Id))
			.Concat(attributes.SelectMany(attribute => attribute.Values ?? []).Select(value => value?.Id))
			.Concat(attributes.SelectMany(attribute => attribute.Levels ?? []).Select(level => level?.Id))
			.Where(id => id is not null)
			.ToList();
		if (ids.Distinct().Count() != ids.Count)
		{
			errors.Add("شناسه یک ردیف تکراری ارسال شده است؛ صفحه را تازه کنید.");
		}

		return errors;
	}

	private static void ValidateAttribute(List<string> errors, InventoryAttributeDraft attribute, int index)
	{
		var title = NormalizeTitle(attribute.Title);
		// A title beyond the limit is not repeated: it would multiply the size of the answer by the number of messages.
		var name = title.Length is 0 or > MaxTitleLength ? $"ویژگی {Fa(index + 1)}" : $"ویژگی «{title}»";
		var kind = ParseKind(attribute.Kind);
		if (kind is null)
		{
			errors.Add($"{name}: نوع کد معتبر نیست.");
			return;
		}

		if (attribute.Length is < 1 or > MaxAttributeLength)
		{
			errors.Add($"{name}: طول کد باید از ۱ تا {Fa(MaxAttributeLength)} باشد.");
			return;
		}

		if (attribute.IsTree)
		{
			var levels = attribute.Levels ?? [];
			if (levels.Count is < 1 or > MaxTreeLevels || levels.Any(level => level is null))
			{
				errors.Add($"{name}: ساختار درختی باید از ۱ تا {Fa(MaxTreeLevels)} سطح داشته باشد.");
				return;
			}

			ValidateTitles(errors, levels.Select(level => level.Title), $"سطح درختی {name}");
			ValidateSegments(errors, levels, $"سطح درختی {name}", MaxAttributeLength);
			var total = levels.Sum(level => Math.Clamp(level.Length, 0, MaxAttributeLength));
			if (total > attribute.Length)
			{
				errors.Add($"{name}: مجموع طول سطح‌ها ({Fa(total)}) از طول کد ({Fa(attribute.Length)}) بیشتر است.");
			}

			return;
		}

		var values = attribute.Values ?? [];
		if (values.Count > MaxValues || values.Any(value => value is null))
		{
			errors.Add($"{name}: تعداد مقادیر حداکثر {Fa(MaxValues)} است.");
			return;
		}

		ValidateTitles(errors, values.Select(value => value.Title), $"مقدار {name}");
		var codes = new HashSet<string>(StringComparer.Ordinal);
		foreach (var value in values)
		{
			var code = NormalizeCode(value.Code);
			if (code.Length == 0)
			{
				errors.Add($"{name}: کد یک مقدار وارد نشده است.");
			}
			else if (code.Length > MaxAttributeLength)
			{
				errors.Add($"{name}: طول کد یک مقدار از {Fa(attribute.Length)} بیشتر است.");
			}
			else if (!Matches(code, kind.Value))
			{
				errors.Add($"{name}: کد «{code}» با نوع کد ویژگی سازگار نیست.");
			}
			else if (code.Length > attribute.Length)
			{
				errors.Add($"{name}: طول کد «{code}» از {Fa(attribute.Length)} بیشتر است.");
			}
			else if (!codes.Add(code))
			{
				errors.Add($"{name}: کد «{code}» تکراری است.");
			}
		}
	}

	private static void ValidateTitles(List<string> errors, IEnumerable<string?> titles, string label)
	{
		var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		var position = 0;
		foreach (var raw in titles)
		{
			position++;
			var title = NormalizeTitle(raw);
			if (title.Length == 0)
			{
				errors.Add($"عنوان {label} {Fa(position)} خالی است.");
			}
			else if (title.Length > MaxTitleLength)
			{
				errors.Add($"عنوان {label} {Fa(position)} بیش از {Fa(MaxTitleLength)} نویسه است.");
			}
			else if (!seen.Add(title))
			{
				errors.Add($"عنوان «{title}» در {label} تکراری است.");
			}
		}
	}

	private static void ValidateSegments(List<string> errors, IReadOnlyList<InventoryLayerDraft> segments, string label, int maxLength)
	{
		for (var index = 0; index < segments.Count; index++)
		{
			if (ParseKind(segments[index].Kind) is null)
			{
				errors.Add($"نوع کد {label} {Fa(index + 1)} معتبر نیست.");
			}

			if (segments[index].Length < 1 || segments[index].Length > maxLength)
			{
				errors.Add($"طول کد {label} {Fa(index + 1)} باید از ۱ تا {Fa(maxLength)} باشد.");
			}
		}
	}

	private static bool Matches(string code, InventoryCodeKind kind) => kind switch
	{
		InventoryCodeKind.Numeric => code.All(char.IsAsciiDigit),
		InventoryCodeKind.Alpha => code.All(char.IsAsciiLetterUpper),
		_ => code.All(c => char.IsAsciiDigit(c) || char.IsAsciiLetterUpper(c)),
	};

	private static string Fa(int number) =>
		string.Concat(number.ToString(CultureInfo.InvariantCulture).Select(c => (char)('۰' + (c - '0'))));

	/// <summary>
	/// The coding parts that may not change once an item exists in the same company and period: layers, serial
	/// and separator. Titles stay editable.
	/// </summary>
	public static string CodingSignature(InventoryCodingDraft draft)
	{
		ArgumentNullException.ThrowIfNull(draft);
		var serial = draft.ItemSerial is { } item ? $"{item.Enabled}{item.Kind}{item.Length}" : "none";
		return string.Join('|', (draft.Layers ?? [])
			.Select(layer => $"L{layer.Id}{layer.Kind}{layer.Length}")
			.Prepend(serial)
			.Prepend(draft.Separator ?? string.Empty));
	}

	/// <summary>
	/// True when the submitted attribute still has the code structure of the saved one. Asked only for an attribute
	/// that an item variant uses. Titles may change and values may be added; saved values keep their code.
	/// </summary>
	public static bool KeepsStructure(InventoryAttributeDraft saved, InventoryAttributeDraft? submitted)
	{
		ArgumentNullException.ThrowIfNull(saved);
		if (submitted is null || submitted.Kind != saved.Kind || submitted.Length != saved.Length || submitted.IsTree != saved.IsTree)
		{
			return false;
		}

		if (saved.IsTree)
		{
			return (saved.Levels ?? []).Select(level => (level.Id, level.Kind, level.Length))
				.SequenceEqual((submitted.Levels ?? []).Select(level => (level.Id, level.Kind, level.Length)));
		}

		return (saved.Values ?? []).All(value =>
			(submitted.Values ?? []).Any(other => other.Id == value.Id && NormalizeCode(other.Code) == NormalizeCode(value.Code)));
	}
}
