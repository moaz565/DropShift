using System.Diagnostics;
using DropShift.Core.Models;
using DropShift.Core.Services;

namespace DropShift.Core.Tests;

public class PdfMdInfoLossTests
{
    private static string? FindPython()
    {
        var prefs = SettingsStore.Load();
        return new EngineManager(prefs).ResolvePdfMdPython();
    }

    private static string FindScript()
    {
        // Locate src/DropShift.Core/Assets/pdf_to_md.py from test output dir
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "src", "DropShift.Core", "Assets", "pdf_to_md.py");
            if (File.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Could not find pdf_to_md.py");
    }

    private static (int ExitCode, string Stdout, string Stderr) RunPy(string pythonExe, params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var stdout = p.StandardOutput.ReadToEnd();
        var stderr = p.StandardError.ReadToEnd();
        p.WaitForExit(60000);
        return (p.ExitCode, stdout, stderr);
    }

    [Fact]
    public void RepeatedLargeImage_KeepsOneCopyAndLinksEverySlide()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-repimg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "repeated.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys
doc = pymupdf.open()
# Create a large (220x160) non-trivial PNG image (clearly >= 80x60)
pix = pymupdf.Pixmap(pymupdf.csRGB, pymupdf.IRect(0, 0, 220, 160), False)
for y in range(160):
    for x in range(220):
        pix.set_pixel(x, y, ((x * 2) % 256, (y * 2) % 256, 180 if (x // 20 + y // 20) % 2 == 0 else 40))
png_bytes = pix.tobytes("png")
for i in range(1, 5):
    page = doc.new_page(width=612, height=400)
    page.insert_text((40, 40), f"Slide {i} unique body text about topic {i}.", fontsize=14)
    page.insert_image(pymupdf.Rect(100, 100, 320, 260), stream=png_bytes)
doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir);
            Assert.True(code == 0, stderr + stdout);

            var md = File.ReadAllText(Path.Combine(outDir, "repeated.md"));
            var pngs = Directory.GetFiles(outDir, "*.png").Select(Path.GetFileName).ToList();

            // Must keep exactly ONE copy of the repeated large image, not delete all 4 copies
            Assert.Single(pngs);
            var keptName = pngs[0]!;
            for (int s = 1; s <= 4; s++)
            {
                var marker = $"## Slide {s}";
                var start = md.IndexOf(marker, StringComparison.Ordinal);
                Assert.True(start >= 0, $"Missing {marker}");
                var next = s < 4 ? md.IndexOf($"## Slide {s + 1}", start, StringComparison.Ordinal) : md.Length;
                var section = md[start..next];
                Assert.Contains($"({keptName})", section);
            }
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Fact]
    public void RepeatedBodyText_AndSubstrings_MustSurviveWhileHeaderFooterAreRemoved()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-nav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "bodyrepeat.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys
doc = pymupdf.open()
for i in range(1, 7):
    page = doc.new_page(width=720, height=405)
    # Real header bar at top (y=12..24, ~3-6% height)
    page.insert_text((30, 22), "Course Header Alpha Beta Gamma Delta Epsilon Zeta", fontsize=9)
    # Real body warning repeated on every slide (y=180..200, middle of page!)
    page.insert_text((30, 190), "WARNING: Do not exceed the maximum rated input voltage.", fontsize=13)
    # Unique body line that happens to be a substring of the header bar
    page.insert_text((30, 240), "Alpha Beta Gamma", fontsize=12)
    page.insert_text((30, 270), f"Unique content for slide number {i}.", fontsize=12)
    # Real footer at bottom (y=385..395, >94% height)
    page.insert_text((30, 392), "Confidential Lecture Footer Text", fontsize=8)
doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir);
            Assert.True(code == 0, stderr + stdout);

            var md = File.ReadAllText(Path.Combine(outDir, "bodyrepeat.md"));
            // Header and footer in header/footer zones must be removed
            Assert.DoesNotContain("Course Header Alpha Beta Gamma Delta Epsilon Zeta", md);
            Assert.DoesNotContain("Confidential Lecture Footer Text", md);
            // Repeated warning in BODY area must survive on every slide
            var warningCount = md.Split("WARNING: Do not exceed the maximum rated input voltage.").Length - 1;
            Assert.Equal(6, warningCount);
            // Substring of header appearing in BODY area must survive on every slide
            var subCount = md.Split("Alpha Beta Gamma").Length - 1;
            Assert.Equal(6, subCount);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Fact]
    public void StackedFraction_OnPageThatAlsoHasDiagram_IsStillFlagged()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-formula-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "diag_and_formula.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys
doc = pymupdf.open()
page = doc.new_page(width=612, height=400)
page.insert_text((40, 40), "Slide with both a diagram and a separate stacked fraction formula.", fontsize=12)

# Large diagram on the LEFT (x=40..260, y=80..240)
pix = pymupdf.Pixmap(pymupdf.csRGB, pymupdf.IRect(0, 0, 220, 160), False)
for y in range(160):
    for x in range(220):
        pix.set_pixel(x, y, (30, (x * 2) % 256, (y * 2) % 256))
page.insert_image(pymupdf.Rect(40, 80, 260, 240), stream=pix.tobytes("png"))

# Stacked fraction on the RIGHT (x=380..460, y=150) — clearly outside the diagram
page.insert_text((395, 146), "Numerator", fontsize=12)
page.draw_line((390, 152), (465, 152), width=1.0)
page.insert_text((390, 166), "Denominator", fontsize=12)

doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir);
            Assert.True(code == 0, stderr + stdout);

            var md = File.ReadAllText(Path.Combine(outDir, "diag_and_formula.md"));
            Assert.True(File.Exists(Path.Combine(outDir, "page-01-formula.png")), "Expected page-01-formula.png even though page 1 also has a diagram");
            Assert.Contains("check formulas against this image", md);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Fact]
    public void MixedDigitalAndScannedPage_SavesScannedPageAsImageWithNote()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-scanpage-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "mixed_scan.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys
doc = pymupdf.open()
# Page 1: normal digital text
p1 = doc.new_page(width=612, height=400)
p1.insert_text((40, 60), "This is page one with normal digital text content.", fontsize=14)
# Page 2: scanned-like image with NO text layer
p2 = doc.new_page(width=612, height=400)
pix = pymupdf.Pixmap(pymupdf.csRGB, pymupdf.IRect(0, 0, 300, 200), False)
for y in range(200):
    for x in range(300):
        pix.set_pixel(x, y, (200, (x * 3) % 256, (y * 3) % 256))
p2.insert_image(pymupdf.Rect(50, 50, 560, 350), stream=pix.tobytes("png"))
doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir);
            Assert.True(code == 0, stderr + stdout);

            var md = File.ReadAllText(Path.Combine(outDir, "mixed_scan.md"));
            Assert.True(File.Exists(Path.Combine(outDir, "page-02-scanned.png")), "Expected page-02-scanned.png for textless page with image content");
            var s2Start = md.IndexOf("## Slide 2", StringComparison.Ordinal);
            Assert.True(s2Start >= 0, "Missing ## Slide 2");
            var s2 = md[s2Start..];
            Assert.Contains("page-02-scanned.png", s2);
            Assert.Contains("scanned", s2, StringComparison.OrdinalIgnoreCase);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
}
