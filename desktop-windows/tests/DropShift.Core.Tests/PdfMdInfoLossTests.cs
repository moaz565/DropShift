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

    [Fact]
    public void UserPreferences_PdfMdCombineDiagrams_DefaultsToFalse()
    {
        var prefs = new UserPreferences();
        Assert.False(prefs.PdfMdCombineDiagrams);
    }

    [Fact]
    public void CombinePdf_CreatesOnlyMdAndDiagramsPdf_InSlideOrderWithoutShrinking()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-combine-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "combine.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys

def make_png(w, h, r, g, b):
    pix = pymupdf.Pixmap(pymupdf.csRGB, pymupdf.IRect(0, 0, w, h), False)
    pix.set_rect(pix.irect, (r, g, b))
    return pix.tobytes("png")

doc = pymupdf.open()
# Slide 1: two normal images
p1 = doc.new_page(width=612, height=400)
p1.insert_text((30, 30), "Slide one with a normal diagram.", fontsize=14)
p1.insert_image(pymupdf.Rect(30, 60, 230, 180), stream=make_png(200, 120, 220, 60, 60))
# Slide 2: oversized image (> 1072 px wide at 150 dpi => 600pt * 150/72 = 1250px wide!)
p2 = doc.new_page(width=700, height=500)
p2.insert_text((30, 30), "Slide two with an oversized diagram.", fontsize=14)
p2.insert_image(pymupdf.Rect(30, 60, 630, 460), stream=make_png(1250, 833, 60, 120, 220))
# Slide 3: another small image
p3 = doc.new_page(width=612, height=400)
p3.insert_text((30, 30), "Slide three with a trailing diagram.", fontsize=14)
p3.insert_image(pymupdf.Rect(30, 60, 230, 180), stream=make_png(200, 120, 60, 180, 90))
doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir, "--combine-pdf");
            Assert.True(code == 0, stderr + stdout);

            // Output folder must contain ONLY combine.md and diagrams.pdf (no leftover PNGs)
            var files = Directory.GetFiles(outDir).Select(Path.GetFileName).OrderBy(n => n).ToList();
            Assert.Equal(new[] { "combine.md", "diagrams.pdf" }, files);
            Assert.Empty(Directory.GetDirectories(outDir));

            var md = File.ReadAllText(Path.Combine(outDir, "combine.md"));
            Assert.StartsWith("The diagrams referenced below are combined inside diagrams.pdf.", md);
            Assert.DoesNotContain("](page-", md);
            Assert.Contains("page-01-fig-1.png", md);
            Assert.Contains("page-02-fig-1.png", md);
            Assert.Contains("page-03-fig-1.png", md);

            // Verify PDF structure, labels, slide order, and that oversized image got its own unshrunk page
            var verify = """
import json, pymupdf, sys
doc = pymupdf.open(sys.argv[1])
pages = []
for i, page in enumerate(doc, 1):
    imgs = page.get_image_info()
    pages.append({
        "page": i,
        "w": round(page.rect.width),
        "h": round(page.rect.height),
        "text": page.get_text().strip().splitlines(),
        "img_sizes": [(round(im["bbox"][2] - im["bbox"][0]), round(im["bbox"][3] - im["bbox"][1])) for im in imgs],
    })
print(json.dumps(pages))
doc.close()
""";
            var (vCode, vOut, vErr) = RunPy(py, "-c", verify, Path.Combine(outDir, "diagrams.pdf"));
            Assert.True(vCode == 0, vErr);
            using var jdoc = System.Text.Json.JsonDocument.Parse(vOut);
            var pages = jdoc.RootElement.EnumerateArray().ToList();
            Assert.Equal(3, pages.Count);
            // Page 1: 1072x1072 with page-01-fig-1.png
            Assert.Equal(1072, pages[0].GetProperty("w").GetInt32());
            Assert.Contains("page-01-fig-1.png", pages[0].GetProperty("text")[0].GetString());
            // Page 2: oversized page (> 1072 wide) solo with page-02-fig-1.png unshrunk
            Assert.True(pages[1].GetProperty("w").GetInt32() > 1072, "Oversized image must get a page wider than 1072 pt so it is never shrunk");
            Assert.Equal(1, pages[1].GetProperty("img_sizes").GetArrayLength());
            Assert.True(pages[1].GetProperty("img_sizes")[0][0].GetInt32() >= 1200, "Oversized image width must not be shrunk");
            Assert.Contains("page-02-fig-1.png", pages[1].GetProperty("text")[0].GetString());
            // Page 3: slide 3 image after slide 2
            Assert.Contains("page-03-fig-1.png", pages[2].GetProperty("text")[0].GetString());
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Fact]
    public void LibreOfficeNote_AndLostBodySlide_ProduceTopNoteAndFormulaImage()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-lonote-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "slides.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys
doc = pymupdf.open()
# Slide 1: normal text
p1 = doc.new_page(width=1920, height=1080)
p1.insert_text((80, 120), "Normal introduction slide with plenty of readable body text content.", fontsize=28)
# Slide 2: lost body text like LibreOffice OMML export (title + lone bullet + drawing)
p2 = doc.new_page(width=1920, height=1080)
p2.insert_text((80, 120), "Simple Linear Regression", fontsize=36)
p2.insert_text((80, 200), "•", fontsize=28)
p2.draw_rect(pymupdf.Rect(80, 300, 900, 600), color=(0, 0, 1), fill=(0.9, 0.9, 1.0))
doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir, "--libreoffice-note");
            Assert.True(code == 0, stderr + stdout);

            var md = File.ReadAllText(Path.Combine(outDir, "slides.md"));
            Assert.StartsWith("> **Note:** Converted with LibreOffice — equations may be missing, check them against the original slides.", md);
            Assert.True(File.Exists(Path.Combine(outDir, "page-02-formula.png")), "Expected page-02-formula.png for slide with lost body text");
            Assert.Contains("page-02-formula.png", md);
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Fact]
    public void FormulaPage_DropsRedundantCrop_AndCapsAllImagesAt1568Px()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-cap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "bigslide.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys
def make_png(w, h, r, g, b):
    pix = pymupdf.Pixmap(pymupdf.csRGB, pymupdf.IRect(0, 0, w, h), False)
    pix.set_rect(pix.irect, (r, g, b))
    return pix.tobytes("png")

doc = pymupdf.open()
# Slide 1: large 1920x1080 pt slide with a large diagram (>1568px at 150dpi) AND a stacked fraction outside it
p1 = doc.new_page(width=1920, height=1080)
p1.insert_text((80, 120), "Large slide with diagram and stacked fraction.", fontsize=36)
p1.insert_image(pymupdf.Rect(80, 220, 980, 820), stream=make_png(900, 600, 40, 100, 200))
p1.insert_text((1150, 470), "Numerator", fontsize=36)
p1.draw_rect(pymupdf.Rect(1140, 488, 1380, 491), color=(0, 0, 0), fill=(0, 0, 0))
p1.insert_text((1140, 535), "Denominator", fontsize=36)

# Slide 2: large 1920x1080 pt slide with a huge diagram (>1568px at 150dpi) and NO formula
p2 = doc.new_page(width=1920, height=1080)
p2.insert_text((80, 120), "Second large slide with huge diagram only.", fontsize=36)
p2.insert_image(pymupdf.Rect(80, 220, 1840, 980), stream=make_png(1760, 760, 200, 90, 40))
doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir);
            Assert.True(code == 0, stderr + stdout);

            var pngs = Directory.GetFiles(outDir, "*.png").Select(Path.GetFileName).OrderBy(n => n).ToList();
            // Slide 1 must have ONLY page-01-formula.png (no redundant page-01-fig-1.png)
            Assert.DoesNotContain(pngs, n => n!.StartsWith("page-01-fig-"));
            Assert.Contains("page-01-formula.png", pngs);
            // Slide 2 keeps its diagram crop
            Assert.Contains("page-02-fig-1.png", pngs);

            var md = File.ReadAllText(Path.Combine(outDir, "bigslide.md"));
            Assert.DoesNotContain("page-01-fig-", md);

            // Every saved PNG must have longest side <= 1568 px
            var check = """
import json, pymupdf, pathlib, sys
dims = {}
for p in sorted(pathlib.Path(sys.argv[1]).glob("*.png")):
    pm = pymupdf.Pixmap(str(p))
    dims[p.name] = [pm.width, pm.height]
    pm = None
print(json.dumps(dims))
""";
            var (cCode, cOut, cErr) = RunPy(py, "-c", check, outDir);
            Assert.True(cCode == 0, cErr);
            using var jdoc = System.Text.Json.JsonDocument.Parse(cOut);
            foreach (var prop in jdoc.RootElement.EnumerateObject())
            {
                var w = prop.Value[0].GetInt32();
                var h = prop.Value[1].GetInt32();
                Assert.True(Math.Max(w, h) <= 1568, $"{prop.Name} exceeded 1568 px: {w}x{h}");
            }
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }

    [Fact]
    public void DroppedSlideTitle_IsRestoredFirstAsHeading_WithoutDuplicatesOrHeaders()
    {
        var py = FindPython();
        if (py is null) return;

        var work = Path.Combine(Path.GetTempPath(), "dropshift-tdd-titles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            var pdf = Path.Combine(work, "dropped_titles.pdf");
            var outDir = Path.Combine(work, "out");
            var gen = """
import pymupdf, sys
doc = pymupdf.open()
for idx in range(1, 3):
    p = doc.new_page(width=1920, height=1080)
    # Large bold title above a big diagram (exact layout that causes pymupdf4llm to drop Page 1 title)
    p.insert_text((139, 235), f"Information Gain of Feature {idx}", fontsize=66, fontname="hebo")
    pix = pymupdf.Pixmap(pymupdf.csRGB, pymupdf.IRect(0, 0, 1200, 560), False)
    for y in range(560):
        for x in range(1200):
            pix.set_pixel(x, y, (235, 240, 245))
    p.insert_image(pymupdf.Rect(140, 300, 1700, 960), stream=pix.tobytes("png"))
doc.save(sys.argv[1])
doc.close()
""";
            var (gCode, _, gErr) = RunPy(py, "-c", gen, pdf);
            Assert.True(gCode == 0, gErr);

            var (code, stdout, stderr) = RunPy(py, FindScript(), pdf, outDir);
            Assert.True(code == 0, stderr + stdout);

            var md = File.ReadAllText(Path.Combine(outDir, "dropped_titles.md"));

            for (int i = 1; i <= 2; i++)
            {
                var title = $"Information Gain of Feature {i}";
                var marker = $"## Slide {i}";
                var start = md.IndexOf(marker, StringComparison.Ordinal);
                Assert.True(start >= 0, $"Missing {marker}");
                var next = i < 2 ? md.IndexOf($"## Slide {i + 1}", start, StringComparison.Ordinal) : md.Length;
                var section = md[start..next];

                // Title must be present exactly ONCE, as a heading, before the image
                var occurrences = section.Split(title).Length - 1;
                Assert.Equal(1, occurrences);
                var lines = section.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                var firstContent = lines.Skip(1).FirstOrDefault()?.Trim() ?? "";
                Assert.StartsWith("#", firstContent);
                Assert.Contains(title, firstContent);
            }
        }
        finally { try { Directory.Delete(work, true); } catch { } }
    }
}
