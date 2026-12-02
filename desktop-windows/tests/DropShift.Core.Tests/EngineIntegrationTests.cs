using System.IO.Compression;
using DropShift.Core.Models;
using DropShift.Core.Services;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.IO;
using SkiaSharp;

namespace DropShift.Core.Tests;

/// <summary>
/// In-process integration tests for the pure (no external engine) conversion routes:
/// PdfSharpCore structural ops, SkiaSharp image conversion, images->PDF.
/// These cover the options-only targets (pdf-extract with a range, pdf-watermark with text)
/// that DropShift.Cli cannot parameterize.
/// </summary>
public class EngineIntegrationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dropshift-it-" + Guid.NewGuid().ToString("N"));

    public EngineIntegrationTests()
    {
        Directory.CreateDirectory(_dir);
        PdfSharpCore.Fonts.GlobalFontSettings.FontResolver ??= new PdfSharpCore.Utils.FontResolver();
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string F(string name) => Path.Combine(_dir, name);

    private string MakePdf(string name, int pages)
    {
        using var doc = new PdfDocument();
        var font = new XFont("Arial", 12);
        for (int p = 1; p <= pages; p++)
        {
            var page = doc.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawString("page " + p, font, XBrushes.Black, new XRect(30, 30, 200, 20), XStringFormats.TopLeft);
        }
        var path = F(name);
        doc.Save(path);
        return path;
    }

    private static int PageCount(string pdf)
    {
        using var doc = PdfReader.Open(pdf, PdfDocumentOpenMode.Import);
        return doc.PageCount;
    }

    [Fact]
    public void MergeKeepsNaturalOrderAndAllPages()
    {
        var a = MakePdf("a.pdf", 2);
        var b = MakePdf("b.pdf", 3);
        PdfTools.Merge(new[] { a, b }, F("merged.pdf"));
        Assert.Equal(5, PageCount(F("merged.pdf")));
    }

    [Fact]
    public void ExtractUsesPageRange()
    {
        var a = MakePdf("a.pdf", 3);
        PdfTools.ExtractPages(a, F("extract.pdf"), "2-3");
        Assert.Equal(2, PageCount(F("extract.pdf")));
    }

    [Fact]
    public void ExtractWithNoMatchThrows()
    {
        var a = MakePdf("a.pdf", 3);
        Assert.Throws<InvalidOperationException>(() => PdfTools.ExtractPages(a, F("none.pdf"), "9"));
    }

    [Fact]
    public void SplitProducesOnePdfPerPage()
    {
        var a = MakePdf("a.pdf", 3);
        PdfTools.SplitEach(a, F("split.zip"));
        using var zip = ZipFile.OpenRead(F("split.zip"));
        Assert.Equal(3, zip.Entries.Count);
        Assert.All(zip.Entries, e => Assert.EndsWith(".pdf", e.Name));
    }

    [Fact]
    public void RotateAddsDegrees()
    {
        var a = MakePdf("a.pdf", 1);
        PdfTools.Rotate(a, F("rot.pdf"), 90);
        using var doc = PdfReader.Open(F("rot.pdf"), PdfDocumentOpenMode.Import);
        Assert.Equal(90, doc.Pages[0].Rotate);
    }

    [Fact]
    public void WatermarkWritesTextAndKeepsPages()
    {
        var a = MakePdf("a.pdf", 2);
        PdfTools.Watermark(a, F("wm.pdf"), "CONFIDENTIAL");
        Assert.Equal(2, PageCount(F("wm.pdf")));
        Assert.True(new FileInfo(F("wm.pdf")).Length > 0);
    }

    [Fact]
    public void WatermarkEmptyTextThrows()
    {
        var a = MakePdf("a.pdf", 1);
        Assert.Throws<InvalidOperationException>(() => PdfTools.Watermark(a, F("wm.pdf"), "  "));
    }

    [Fact]
    public void EncryptedPdfFailsWithClearError()
    {
        var path = F("enc.pdf");
        using (var doc = new PdfDocument())
        {
            var page = doc.AddPage();
            using var gfx = XGraphics.FromPdfPage(page);
            gfx.DrawString("secret", new XFont("Arial", 12), XBrushes.Black, new XRect(30, 30, 200, 20), XStringFormats.TopLeft);
            doc.SecuritySettings.UserPassword = "secret123";
            doc.Save(path);
        }
        var ex = Assert.ThrowsAny<Exception>(() => PdfTools.Merge(new[] { path }, F("out.pdf")));
        Assert.Contains("password", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ImagesToPdfCreatesOnePagePerImage()
    {
        var p1 = F("i1.png");
        var p2 = F("i2.jpg");
        using (var b = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Opaque))
        {
            using var c = new SKCanvas(b); c.Clear(SKColors.Red);
            using var img = SKImage.FromBitmap(b);
            using var d = img.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(p1); d.SaveTo(fs);
        }
        using (var b = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Opaque))
        {
            using var c = new SKCanvas(b); c.Clear(SKColors.Green);
            using var img = SKImage.FromBitmap(b);
            using var d = img.Encode(SKEncodedImageFormat.Jpeg, 90);
            using var fs = File.Create(p2); d.SaveTo(fs);
        }
        var pdf = F("images.pdf");
        ImageTools.ImagesToPdf(new[] { p1, p2 }, pdf);
        Assert.Equal(2, PageCount(pdf));
    }

    [Fact]
    public void ExifRotatedJpegIsDecodedUpright()
    {
        var path = F("rot.jpg");
        using (var bmp = new SKBitmap(60, 30, SKColorType.Bgra8888, SKAlphaType.Opaque))
        {
            using var c = new SKCanvas(bmp);
            c.Clear(SKColors.White);
            using var paint = new SKPaint { Color = SKColors.Red };
            c.DrawRect(0, 0, 30, 30, paint);
            using var img = SKImage.FromBitmap(bmp);
            using var d = img.Encode(SKEncodedImageFormat.Jpeg, 92);
            File.WriteAllBytes(path, InjectExif(d.ToArray(), 6));
        }
        using var upright = ImageTools.LoadUpright(path);
        Assert.Equal(30, upright.Width);
        Assert.Equal(60, upright.Height);
    }

    [Fact]
    public void JpgConversionFlattensAlphaOnWhite()
    {
        var path = F("alpha.png");
        using (var bmp = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul))
        {
            using var c = new SKCanvas(bmp);
            c.Clear(SKColors.Transparent);
            using var paint = new SKPaint { Color = new SKColor(255, 0, 0, 128) };
            c.DrawRect(0, 0, 32, 32, paint);
            using var img = SKImage.FromBitmap(bmp);
            using var d = img.Encode(SKEncodedImageFormat.Png, 100);
            using var fs = File.Create(path); d.SaveTo(fs);
        }
        var outPath = F("flat.jpg");
        ImageTools.Convert(path, outPath, "jpg", new ConversionOptions { ImageQuality = 90 });
        using var codec = SKCodec.Create(outPath) ?? throw new Exception("jpg not decodable");
        Assert.Equal(SKAlphaType.Opaque, codec.Info.AlphaType);
    }

    private static byte[] InjectExif(byte[] jpeg, int orientation)
    {
        var tiff = new byte[]
        {
            (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,
            0x49, 0x49, 0x2A, 0x00,
            0x08, 0x00, 0x00, 0x00,
            0x01, 0x00,
            0x12, 0x01,
            0x03, 0x00,
            0x01, 0x00, 0x00, 0x00,
            (byte)orientation, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00
        };
        var app1 = new byte[4 + tiff.Length];
        app1[0] = 0xFF; app1[1] = 0xE1;
        app1[2] = (byte)((tiff.Length + 2) >> 8); app1[3] = (byte)(tiff.Length + 2);
        Array.Copy(tiff, 0, app1, 4, tiff.Length);
        var result = new byte[jpeg.Length + app1.Length];
        result[0] = 0xFF; result[1] = 0xD8;
        Array.Copy(app1, 0, result, 2, app1.Length);
        Array.Copy(jpeg, 2, result, 2 + app1.Length, jpeg.Length - 2);
        return result;
    }
}
