using SkiaSharp;

namespace Infrastructure.Files;

/// <summary>
/// What may be stored: the content decides, not the name alone. Programs are refused, a file that claims to be an
/// image or a document must look like one, and oversized images are refused. Attachments are never changed.
/// </summary>
public static class FileContentRules
{
	public const int MaxImageSide = 10_000;
	public const long MaxImagePixels = 40_000_000;

	private static readonly HashSet<string> ProgramExtensions = new(StringComparer.OrdinalIgnoreCase)
	{
		".exe", ".dll", ".com", ".scr", ".sys", ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf",
		".wsh", ".msi", ".msp", ".jar", ".sh", ".hta", ".lnk", ".reg", ".cpl", ".apk",
	};

	/// <summary>The Persian reason for refusing the file, or null when it may be stored.</summary>
	public static string? Reject(string fileName, ReadOnlySpan<byte> content)
	{
		// Windows drops trailing dots and spaces, so "a.exe." is "a.exe".
		var extension = Path.GetExtension(fileName.TrimEnd('.', ' '));
		if (ProgramExtensions.Contains(extension) || IsProgram(content))
		{
			return "فایل اجرایی قابل بارگذاری نیست.";
		}

		var detected = Detect(content);
		var claimed = extension.ToLowerInvariant() switch
		{
			".jpg" or ".jpeg" => "image/jpeg",
			".png" => "image/png",
			".webp" => "image/webp",
			".gif" => "image/gif",
			".pdf" => "application/pdf",
			".zip" or ".docx" or ".xlsx" or ".pptx" => "application/zip",
			_ => null,
		};
		if (claimed is not null && claimed != detected)
		{
			return "محتوای فایل با پسوند آن هم‌خوانی ندارد.";
		}

		return detected.StartsWith("image/", StringComparison.Ordinal) ? RejectImage(content) : null;
	}

	/// <summary>The type read from the first bytes; unknown content is opaque bytes.</summary>
	public static string Detect(ReadOnlySpan<byte> bytes)
	{
		if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xD8, 0xFF])) return "image/jpeg";
		if (bytes.StartsWith((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return "image/png";
		if (bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8)) return "image/webp";
		if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8)) return "image/gif";
		if (bytes.StartsWith("%PDF-"u8)) return "application/pdf";
		// An empty archive has no entry, only the end record.
		if (bytes.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x03, 0x04]) || bytes.StartsWith((ReadOnlySpan<byte>)[0x50, 0x4B, 0x05, 0x06])) return "application/zip";
		return "application/octet-stream";
	}

	/// <summary>The reason an image is refused by its header: unreadable, or larger than the limits.</summary>
	public static string? RejectImage(ReadOnlySpan<byte> content)
	{
		using var data = SKData.CreateCopy(content);
		using var codec = SKCodec.Create(data);
		if (codec is null)
		{
			return "تصویر خراب است و خوانده نمی‌شود.";
		}

		var (width, height) = (codec.Info.Width, codec.Info.Height);
		return width > MaxImageSide || height > MaxImageSide || (long)width * height > MaxImagePixels
			? "ابعاد تصویر بیش از حد مجاز است (حداکثر ۱۰٬۰۰۰ پیکسل در هر ضلع و ۴۰ مگاپیکسل)."
			: null;
	}

	private static bool IsProgram(ReadOnlySpan<byte> bytes) =>
		// Text may also begin with «MZ»; a real program header holds zero bytes.
		(bytes.StartsWith("MZ"u8) && bytes[..Math.Min(bytes.Length, 64)].Contains((byte)0))
		|| bytes.StartsWith((ReadOnlySpan<byte>)[0x7F, 0x45, 0x4C, 0x46])
		|| bytes.StartsWith((ReadOnlySpan<byte>)[0xCA, 0xFE, 0xBA, 0xBE])
		|| bytes.StartsWith((ReadOnlySpan<byte>)[0xCF, 0xFA, 0xED, 0xFE])
		|| bytes.StartsWith((ReadOnlySpan<byte>)[0xCE, 0xFA, 0xED, 0xFE])
		|| bytes.StartsWith("#!"u8);
}
