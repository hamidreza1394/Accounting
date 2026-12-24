using System.Text;

namespace Domain;

/// <summary>Pure rules of storage centers, warehouses and regions.</summary>
public static class StorageCenterRules
{
	public const int MaxName = 200;
	public const int MaxRegionName = 100;
	public const int MaxAddress = 1000;
	public const int MaxReason = 500;
	public const int MaxDocks = 50;
	public const int MaxWarehouses = 100;

	private static readonly System.Text.RegularExpressions.Regex PhonePattern =
		new("^0[0-9]{2,3}-?[0-9]{5,8}\\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

	/// <summary>Trimmed, with Persian ی and ک and single spaces.</summary>
	public static string Clean(string? text)
	{
		var builder = new StringBuilder();
		foreach (var c in InventoryCodingRules.NormalizeTitle(text))
		{
			if (char.IsWhiteSpace(c))
			{
				if (builder.Length > 0 && builder[^1] != ' ')
				{
					builder.Append(' ');
				}
			}
			else
			{
				builder.Append(c);
			}
		}

		return builder.ToString().TrimEnd();
	}

	/// <summary>The value two names are compared by.</summary>
	public static string NameKey(string? name) => Clean(name?.Replace('\u200c', ' ')).ToUpperInvariant();

	/// <summary>Persian and Arabic digits as ASCII, without spaces.</summary>
	public static string Digits(string? text) =>
		InventoryCodingRules.NormalizeCode(text).Replace(" ", string.Empty);

	/// <summary>Empty, or an area or mobile prefix starting with zero, an optional dash and 5 to 8 digits.</summary>
	public static bool IsPhone(string digits) => digits.Length == 0 || PhonePattern.IsMatch(digits);

	public static bool IsPostalCode(string digits) =>
		digits.Length == 0 || (digits.Length == 10 && digits.All(char.IsAsciiDigit));

	/// <summary>A code of exactly <paramref name="length"/> digits that is not zero.</summary>
	public static bool IsCode(string code, int length) =>
		code.Length == length && code.All(char.IsAsciiDigit) && code.Any(c => c != '0');

	/// <summary>The first free code of the given length, or null when all are used.</summary>
	public static string? NextCode(IReadOnlySet<string> used, int length)
	{
		var last = (int)Math.Pow(10, length) - 1;
		for (var number = 1; number <= last; number++)
		{
			var code = number.ToString(System.Globalization.CultureInfo.InvariantCulture).PadLeft(length, '0');
			if (!used.Contains(code))
			{
				return code;
			}
		}

		return null;
	}
}
