using DropShift.Core.Models;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using SkiaSharp;

namespace DropShift.Core.Services;

public static class ImageTools
{
    /// <summary>Decodes an image and applies its EXIF orientation so phone photos are not sideways.</summary>
    public static SKBitmap LoadUpright(string path)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidOperationException("Unsupported or corrupt image: " + Path.GetFileName(path));
        var info = codec.Info;
        var bmp = new SKBitmap(new SKImageInfo(info.Width, info.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var res = codec.GetPixels(bmp.Info, bmp.GetPixels());
        if (res != SKCodecResult.Success && res != SKCodecResult.IncompleteInput)
        {
            bmp.Dispose();
            throw new InvalidOperationException($"Could not decode image ({res}).");
        }
        var upright = ApplyOrigin(bmp, codec.EncodedOrigin);
        if (!ReferenceEquals(upright, bmp)) bmp.Dispose();
        return upright;
    }

    private static SKBitmap ApplyOrigin(SKBitmap src, SKEncodedOrigin origin)
    {
        if (origin == SKEncodedOrigin.TopLeft) return src;
        bool swap = origin is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop
                           or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        int w = src.Width, h = src.Height;
        var dst = new SKBitmap(swap ? h : w, swap ? w : h, src.ColorType, src.AlphaType);
        using var canvas = new SKCanvas(dst);
        switch (origin)
        {
            case SKEncodedOrigin.TopRight:    canvas.Translate(w, 0); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.BottomRight: canvas.Translate(w, h); canvas.RotateDegrees(180); break;
            case SKEncodedOrigin.BottomLeft:  canvas.Translate(0, h); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.LeftTop:     canvas.RotateDegrees(90); canvas.Scale(1, -1); break;
            case SKEncodedOrigin.RightTop:    canvas.Translate(h, 0); canvas.RotateDegrees(90); break;
            case SKEncodedOrigin.RightBottom: canvas.Translate(h, w); canvas.RotateDegrees(90); canvas.Scale(-1, 1); break;
            case SKEncodedOrigin.LeftBottom:  canvas.Translate(0, w); canvas.RotateDegrees(270); break;
        }
        canvas.DrawBitmap(src, 0, 0);
        return dst;
    }

    public static void Convert(string input, string output, string target, ConversionOptions options)
    {
        using var upright = LoadUpright(input);
        var scale = Math.Clamp(options.ImageScalePercent, 5, 100) / 100f;

        SKBitmap? resized = null;
        SKBitmap? flat = null;
        try
        {
            var work = upright;
            if (scale < 0.999f)
            {
                var info = new SKImageInfo(Math.Max(1, (int)(upright.Width * scale)), Math.Max(1, (int)(upright.Height * scale)),
                    upright.ColorType, upright.AlphaType);
                resized = upright.Resize(info, SKFilterQuality.High);
                if (resized is not null) work = resized;
            }

            if (target == "jpg") // JPG has no alpha: composite on white instead of black
            {
                flat = new SKBitmap(work.Width, work.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
                using var c = new SKCanvas(flat);
                c.Clear(SKColors.White);
                c.DrawBitmap(work, 0, 0);
                work = flat;
            }

            var format = target switch
            {
                "jpg" => SKEncodedImageFormat.Jpeg,
                "webp" => SKEncodedImageFormat.Webp,
                _ => SKEncodedImageFormat.Png
            };
            using var image = SKImage.FromBitmap(work);
            using var data = image.Encode(format, Math.Clamp(options.ImageQuality, 10, 100))
                ?? throw new InvalidOperationException("Image encoder returned nothing.");
            using var fs = File.Create(output); // Create, not OpenWrite: truncates leftovers
            data.SaveTo(fs);
        }
        finally
        {
            resized?.Dispose();
            flat?.Dispose();
        }
    }

    /// <summary>Multi-size .ico (256..16) with PNG payloads.</summary>
    public static void ToIco(string input, string output)
    {
        using var src = LoadUpright(input);
        var sizes = new[] { 256, 128, 64, 48, 32, 16 };
        var frames = new List<(int Size, byte[] Data)>();
        foreach (var s in sizes)
        {
            using var sq = new SKBitmap(s, s, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(sq);
            canvas.Clear(SKColors.Transparent);
            float k = Math.Min((float)s / src.Width, (float)s / src.Height);
            float w = src.Width * k, h = src.Height * k;
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
            canvas.DrawBitmap(src, new SKRect((s - w) / 2, (s - h) / 2, (s + w) / 2, (s + h) / 2), paint);
            using var img = SKImage.FromBitmap(sq);
            using var png = img.Encode(SKEncodedImageFormat.Png, 100);
            frames.Add((s, png.ToArray()));
        }

        using var fs = File.Create(output);
        using var bw = new BinaryWriter(fs);
        bw.Write((short)0); bw.Write((short)1); bw.Write((short)frames.Count);
        int offset = 6 + 16 * frames.Count;
        foreach (var (size, data) in frames)
        {
            bw.Write((byte)(size >= 256 ? 0 : size)); bw.Write((byte)(size >= 256 ? 0 : size));
            bw.Write((byte)0); bw.Write((byte)0);
            bw.Write((short)1); bw.Write((short)32);
            bw.Write(data.Length); bw.Write(offset);
            offset += data.Length;
        }
        foreach (var (_, data) in frames) bw.Write(data);
    }

    /// <summary>One image per A4 page (landscape if the image is wide), fitted with a 24 pt margin.</summary>
    public static void ImagesToPdf(IReadOnlyList<string> inputs, string output)
    {
        using var doc = new PdfDocument();
        var temps = new List<string>();
        var ximages = new List<XImage>();
        try
        {
            foreach (var path in inputs)
            {
                using var bmp = LoadUpright(path);
                bool png = string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase);
                var tmp = Path.Combine(Path.GetTempPath(), $"dropshift-{Guid.NewGuid():N}{(png ? ".png" : ".jpg")}");
                temps.Add(tmp);

                using (var flat = new SKBitmap(bmp.Width, bmp.Height, SKColorType.Bgra8888, SKAlphaType.Premul))
                {
                    using (var c = new SKCanvas(flat)) { if (!png) c.Clear(SKColors.White); c.DrawBitmap(bmp, 0, 0); }
                    using var img = SKImage.FromBitmap(flat);
                    using var data = img.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 90);
                    using var fs = File.Create(tmp);
                    data.SaveTo(fs);
                }

                var page = doc.AddPage();
                bool landscape = bmp.Width > bmp.Height;
                page.Width = XUnit.FromPoint(landscape ? 841.89 : 595.28);
                page.Height = XUnit.FromPoint(landscape ? 595.28 : 841.89);

                var xImg = XImage.FromFile(tmp);
                ximages.Add(xImg);
                double availW = page.Width.Point - 48, availH = page.Height.Point - 48;
                double k = Math.Min(availW / xImg.PixelWidth, availH / xImg.PixelHeight);
                double w = xImg.PixelWidth * k, h = xImg.PixelHeight * k;
                using var gfx = XGraphics.FromPdfPage(page);
                gfx.DrawImage(xImg, (page.Width.Point - w) / 2, (page.Height.Point - h) / 2, w, h);
            }
            doc.Save(output);
        }
        finally
        {
            foreach (var x in ximages) x.Dispose();
            foreach (var t in temps) { try { File.Delete(t); } catch { } }
        }
    }
}
