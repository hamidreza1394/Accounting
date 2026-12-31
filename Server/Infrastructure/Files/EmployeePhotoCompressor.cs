using SkiaSharp;

namespace Infrastructure.Files;

/// <summary>
/// Makes an employee photo small: EXIF orientation applied, longest side at most <see cref="MaxSide"/>, metadata
/// dropped. A picture with transparency stays PNG; every other one becomes JPEG.
/// </summary>
public static class EmployeePhotoCompressor
{
	public const int MaxSide = 1024;
	private const int JpegQuality = 85;

	/// <summary>Null when the bytes cannot be read as an image within the size limits.</summary>
	public static (byte[] Content, string ContentType)? Compress(byte[] content, int maxSide = MaxSide)
	{
		if (FileContentRules.RejectImage(content) is not null)
		{
			return null;
		}

		using var data = SKData.CreateCopy(content);
		using var codec = SKCodec.Create(data);
		using var decoded = codec is null ? null : SKBitmap.Decode(codec);
		if (codec is null || decoded is null)
		{
			return null;
		}

		var origin = codec.EncodedOrigin;
		var swaps = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
		var scale = Math.Min(1f, (float)maxSide / Math.Max(decoded.Width, decoded.Height));
		var width = Math.Max(1, (int)MathF.Round(decoded.Width * scale));
		var height = Math.Max(1, (int)MathF.Round(decoded.Height * scale));
		var transparent = codec.Info.AlphaType != SKAlphaType.Opaque;

		using var surface = SKSurface.Create(new SKImageInfo(swaps ? height : width, swaps ? width : height));
		if (surface is null)
		{
			return null;
		}

		var canvas = surface.Canvas;
		canvas.Clear(transparent ? SKColors.Transparent : SKColors.White);
		canvas.Concat(Orientation(origin, width, height));
		using var source = SKImage.FromBitmap(decoded);
		canvas.DrawImage(source, new SKRect(0, 0, width, height), new SKSamplingOptions(SKCubicResampler.Mitchell));
		using var image = surface.Snapshot();
		using var encoded = image.Encode(transparent ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, JpegQuality);
		return (encoded.ToArray(), transparent ? "image/png" : "image/jpeg");
	}

	/// <summary>Maps the stored pixels to the upright picture, for each of the eight EXIF orientations.</summary>
	private static SKMatrix Orientation(SKEncodedOrigin origin, float w, float h) => origin switch
	{
		SKEncodedOrigin.TopRight => new SKMatrix(-1, 0, w, 0, 1, 0, 0, 0, 1),
		SKEncodedOrigin.BottomRight => new SKMatrix(-1, 0, w, 0, -1, h, 0, 0, 1),
		SKEncodedOrigin.BottomLeft => new SKMatrix(1, 0, 0, 0, -1, h, 0, 0, 1),
		SKEncodedOrigin.LeftTop => new SKMatrix(0, 1, 0, 1, 0, 0, 0, 0, 1),
		SKEncodedOrigin.RightTop => new SKMatrix(0, -1, h, 1, 0, 0, 0, 0, 1),
		SKEncodedOrigin.RightBottom => new SKMatrix(0, -1, h, -1, 0, w, 0, 0, 1),
		SKEncodedOrigin.LeftBottom => new SKMatrix(0, 1, 0, -1, 0, w, 0, 0, 1),
		_ => SKMatrix.Identity,
	};
}
