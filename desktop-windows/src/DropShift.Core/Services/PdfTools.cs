using System.IO.Compression;
using PdfSharpCore.Drawing;
using PdfSharpCore.Fonts;
using PdfSharpCore.Pdf;
using PdfSharpCore.Pdf.IO;
using PdfSharpCore.Utils;

namespace DropShift.Core.Services;

/// <summary>Structural PDF operations done in-process with PdfSharpCore (no external engine).</summary>
public static class PdfTools
{
    public static string Merge(IReadOnlyList<string> inputs, string output)
    {
        using var outDoc = new PdfDocument();
        foreach (var file in inputs)
        {
            using var src = PdfReader.Open(file, PdfDocumentOpenMode.Import);
            foreach (var page in src.Pages) outDoc.AddPage(page);
        }
        outDoc.Save(output);
        return $"PdfSharpCore merge ({inputs.Count} files)";
    }

    public static string ExtractPages(string input, string output, string pageRange)
    {
        using var src = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        var indices = FormatRouter.ParsePageRange(pageRange, src.PageCount);
        if (indices.Length == 0) throw new InvalidOperationException($"Page range '{pageRange}' matched nothing (document has {src.PageCount} pages).");
        using var outDoc = new PdfDocument();
        foreach (var i in indices) outDoc.AddPage(src.Pages[i]);
        outDoc.Save(output);
        return $"PdfSharpCore extract ({indices.Length} pages)";
    }

    public static string SplitEach(string input, string outputZip)
    {
        using var src = PdfReader.Open(input, PdfDocumentOpenMode.Import);
        var tempDir = Path.Combine(Path.GetTempPath(), "dropshift-split-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            for (int i = 0; i < src.PageCount; i++)
            {
                using var one = new PdfDocument();
                one.AddPage(src.Pages[i]);
                one.Save(Path.Combine(tempDir, $"page-{i + 1:000}.pdf"));
            }
            if (File.Exists(outputZip)) File.Delete(outputZip);
            ZipFile.CreateFromDirectory(tempDir, outputZip);
        }
        finally { try { Directory.Delete(tempDir, true); } catch { } }
        return $"PdfSharpCore split ({src.PageCount} pages)";
    }

    public static string Rotate(string input, string output, int degrees)
    {
        var d = ((degrees % 360) + 360) % 360;
        using var doc = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        foreach (var page in doc.Pages) page.Rotate = (page.Rotate + d) % 360;
        doc.Save(output);
        return $"PdfSharpCore rotate ({d}°)";
    }

    public static string Watermark(string input, string output, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException("Watermark text is empty.");
        // PdfSharpCore needs a font resolver for any text drawing. TODO(antigravity): confirm this API on the pinned version.
        GlobalFontSettings.FontResolver ??= new FontResolver();

        using var doc = PdfReader.Open(input, PdfDocumentOpenMode.Modify);
        var font = new XFont("Arial", 54, XFontStyle.Bold);
        var brush = new XSolidBrush(XColor.FromArgb(70, 128, 128, 128));
        foreach (var page in doc.Pages)
        {
            using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
            var w = page.Width.Point; var h = page.Height.Point;
            gfx.RotateAtTransform(-45, new XPoint(w / 2, h / 2));
            gfx.DrawString(text, font, brush, new XRect(0, 0, w, h), XStringFormats.Center);
        }
        doc.Save(output);
        return "PdfSharpCore watermark";
    }
}
