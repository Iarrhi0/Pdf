using System;
using System.IO;
using SkiaSharp;

namespace ChapterSearchPdf.Services;

public static class ImageCodec
{
    public sealed record JpegPage(byte[] Bytes, int Width, int Height);

    /// <summary>Convertit en JPEG (redimension + niveaux de gris optionnels). Un JPEG déjà correct est conservé tel quel.</summary>
    public static JpegPage ToJpeg(byte[] raw, int quality = 91, int maxWidth = 0, bool grayscale = false)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(raw)) ?? throw new InvalidDataException("Image non décodable");
        var info = codec.Info;
        if (info.Width <= 0 || info.Height <= 0) throw new InvalidDataException("Dimensions image invalides");

        bool isJpeg = raw.Length >= 3 && raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF;
        bool needResize = maxWidth > 0 && info.Width > maxWidth;
        if (isJpeg && !needResize && !grayscale) return new JpegPage(raw, info.Width, info.Height);

        using var decoded = SKBitmap.Decode(raw) ?? throw new InvalidDataException("Image non décodable");
        int w = decoded.Width, h = decoded.Height;
        if (needResize)
        {
            h = Math.Max(1, (int)Math.Round(h * (double)maxWidth / w));
            w = maxWidth;
        }

        using var surface = SKSurface.Create(new SKImageInfo(w, h, SKColorType.Rgba8888, SKAlphaType.Premul))
                            ?? throw new InvalidDataException("Surface image impossible");
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.White); // fond blanc pour les PNG/WebP transparents
        using (var paint = new SKPaint())
        {
            if (grayscale)
            {
                paint.ColorFilter = SKColorFilter.CreateColorMatrix(new float[]
                {
                    0.299f, 0.587f, 0.114f, 0, 0,
                    0.299f, 0.587f, 0.114f, 0, 0,
                    0.299f, 0.587f, 0.114f, 0, 0,
                    0, 0, 0, 1, 0
                });
            }
            using var img = SKImage.FromBitmap(decoded);
            canvas.DrawImage(img, new SKRect(0, 0, w, h), new SKSamplingOptions(SKCubicResampler.Mitchell), paint);
        }
        using var snapshot = surface.Snapshot();
        using var data = snapshot.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(quality, 40, 100))
                         ?? throw new InvalidDataException("Conversion JPEG impossible");
        return new JpegPage(data.ToArray(), w, h);
    }
}
