using System.IO.Compression;
using DropShift.Core.Models;
using DropShift.Core.Services;
using PdfSharpCore.Drawing;
using PdfSharpCore.Pdf;

namespace DropShift.Core.Tests;

/// <summary>
/// Rasterize tests need mutool (ArtifexSoftware.mutool). They return early (pass silently) when mutool is not
/// installed, so a green run does NOT prove the route works: check the console output / STATUS note that mutool was found.
/// </summary>
public class PdfRasterizeTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dropshift-raster-" + Guid.NewGuid().ToString("N"));

    public PdfRasterizeTests()
    {
        Directory.CreateDirectory(_dir);
        PdfSharpCore.Fonts.GlobalFontSettings.FontResolver ??= new PdfSharpCore.Utils.FontResolver();
    }

    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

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
        var path = Path.Combine(_dir, name);
        doc.Save(path);
        return path;
    }

    private static bool MutoolMissing() => new EngineManager(new UserPreferences()).ResolveMutool() is null;

    private async Task<ConversionResult> Run(string pdf, string target)
    {
        var prefs = new UserPreferences();
        var engine = new ConversionEngine(new EngineManager(prefs));
        var results = await engine.ConvertAsync(new[] { pdf }, target, prefs.Defaults, prefs);
        return Assert.Single(results);
    }

    [Theory]
    [InlineData("pdf-pages-png", ".png")]
    [InlineData("pdf-pages-jpg", ".jpg")]
    public async Task ThreePagePdf_ProducesOneImagePerPageInZip(string target, string ext)
    {
        if (MutoolMissing()) return; // mutool not installed on this PC, see class comment
        var pdf = MakePdf("three.pdf", 3);
        var before = File.ReadAllBytes(pdf);

        var res = await Run(pdf, target);

        Assert.True(res.Success, res.ErrorMessage);
        Assert.EndsWith(".zip", res.OutputPath, StringComparison.OrdinalIgnoreCase);
        using var zip = ZipFile.OpenRead(res.OutputPath);
        Assert.Equal(3, zip.Entries.Count);
        Assert.All(zip.Entries, e => Assert.EndsWith(ext, e.Name, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(before, File.ReadAllBytes(pdf)); // input untouched
    }

    [Fact]
    public async Task OnePagePdf_Png_ProducesSingleEntry()
    {
        if (MutoolMissing()) return;
        var res = await Run(MakePdf("one.pdf", 1), "pdf-pages-png");
        Assert.True(res.Success, res.ErrorMessage);
        using var zip = ZipFile.OpenRead(res.OutputPath);
        Assert.Single(zip.Entries);
    }

    [Fact]
    public async Task Rasterize_LeavesNoTempFoldersBehind()
    {
        if (MutoolMissing()) return;
        var before = Directory.GetDirectories(Path.GetTempPath(), "dropshift-pages-*").Length;
        await Run(MakePdf("clean.pdf", 2), "pdf-pages-png");
        Assert.Equal(before, Directory.GetDirectories(Path.GetTempPath(), "dropshift-pages-*").Length);
    }

    [Fact]
    public void PdfCompress_IsNotInDefaultHiddenTargets_SoGhostscriptDetectionAloneDecidesVisibility()
    {
        Assert.DoesNotContain("pdf-compress", new UserPreferences().HiddenTargets);
    }

    [Fact]
    public void PdfPages_AreUnhiddenOnceVerified()
    {
        var hidden = new UserPreferences().HiddenTargets;
        Assert.DoesNotContain("pdf-pages-png", hidden);
        Assert.DoesNotContain("pdf-pages-jpg", hidden);
    }
}
