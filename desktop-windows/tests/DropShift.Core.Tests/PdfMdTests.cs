using DropShift.Core.Models;
using DropShift.Core.Services;
using DropShift.Core.Shell;

namespace DropShift.Core.Tests;

public class PdfMdTests
{
    private static string? FindEvalPython()
    {
        var venvPy = Path.Combine(Path.GetTempPath(), "pymupdf-eval", "Scripts", "python.exe");
        return File.Exists(venvPy) ? venvPy : null;
    }

    [Fact]
    public void BuildDryRunPlan_HidesPdfMdWhenPyMuPdf4LlmAbsent()
    {
        var prefs = new UserPreferences { PdfMdPythonPath = "" };
        if (new EngineManager(prefs).ResolvePdfMdPython() is not null) return; // skip if installed globally

        var plan = ContextMenuRegistrar.BuildDryRunPlan(prefs);
        Assert.DoesNotContain(plan.CreateKeys, k => k.SubKeyPath.EndsWith("_pdf-md"));
    }

    [Fact]
    public void BuildDryRunPlan_GatesPptAndPptxPdfMdOnBothPythonAndOffice()
    {
        var prefs = SettingsStore.Load();
        var engines = new EngineManager(prefs);
        var hasPy = engines.ResolvePdfMdPython() is not null;
        var hasOffice = engines.HasPresentationOfficeEngine();

        var plan = ContextMenuRegistrar.BuildDryRunPlan(prefs);
        foreach (var ext in new[] { "ppt", "pptx" })
        {
            var hasVerb = plan.CreateKeys.Any(k =>
                k.SubKeyPath.StartsWith($@"Software\Classes\SystemFileAssociations\.{ext}\shell\DropShift\shell\") &&
                k.SubKeyPath.EndsWith("_pdf-md"));
            Assert.Equal(hasPy && hasOffice, hasVerb);
        }
        // .docx must never get pdf-md
        Assert.DoesNotContain(plan.CreateKeys, k =>
            k.SubKeyPath.StartsWith(@"Software\Classes\SystemFileAssociations\.docx\shell\DropShift\shell\") &&
            k.SubKeyPath.EndsWith("_pdf-md"));
    }

    [Fact]
    public async Task ConvertPdfMd_LectureArabicScannedConflictsAndCancel()
    {
        var py = FindEvalPython();
        if (py is null) return; // UNVERIFIED if temp venv is missing

        var prefs = new UserPreferences { PdfMdPythonPath = py };
        var engine = new ConversionEngine(new EngineManager(prefs));
        var opts = new ConversionOptions { ConflictPolicy = ConflictPolicy.Rename };
        var work = Path.Combine(Path.GetTempPath(), "dropshift-pdfmd-ut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);

        try
        {
            // 1. Lecture 3 (if present in Downloads)
            var lec3Src = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads", "Lecture-03-Slides.pdf");
            if (File.Exists(lec3Src))
            {
                var lec3 = Path.Combine(work, "Lecture-03-Slides.pdf");
                File.Copy(lec3Src, lec3);
                var res = (await engine.ConvertAsync(new[] { lec3 }, "pdf-md", opts, prefs)).Single();
                Assert.True(res.Success, res.ErrorMessage);
                Assert.Equal(Path.Combine(work, "Lecture-03-Slides_for_ai"), res.OutputPath);
                Assert.Equal(14, res.ImageCount);
                Assert.Empty(Directory.GetDirectories(res.OutputPath)); // flat folder, no subfolders
                Assert.True(File.Exists(Path.Combine(res.OutputPath, "page-18-full.png")));
                Assert.True(File.Exists(Path.Combine(res.OutputPath, "page-14-formula.png")));
                Assert.True(File.Exists(Path.Combine(res.OutputPath, "page-16-formula.png")));
                var md = await File.ReadAllTextAsync(Path.Combine(res.OutputPath, "Lecture-03-Slides.md"));
                Assert.StartsWith("The diagrams referenced below are attached as separate image files.", md);

                // Conflict Rename creates _for_ai (1) and leaves unrelated file in _for_ai untouched
                var marker = Path.Combine(res.OutputPath, "keep-me.txt");
                await File.WriteAllTextAsync(marker, "user file");
                var res2 = (await engine.ConvertAsync(new[] { lec3 }, "pdf-md", opts, prefs)).Single();
                Assert.True(res2.Success);
                Assert.EndsWith("_for_ai (1)", res2.OutputPath);
                Assert.True(File.Exists(marker));

                // Cancel leaves no partial folder
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                var resCancel = (await engine.ConvertAsync(new[] { lec3 }, "pdf-md", opts with { OutputSuffix = "_canceltest" }, prefs, ct: cts.Token)).Single();
                Assert.False(resCancel.Success);
                Assert.False(Directory.Exists(Path.Combine(work, "Lecture-03-Slides_canceltest")));
            }

            // 2. Scanned PDF fails cleanly with no folder created
            var scanSrc = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "fixtures", "output", "pdf", "scanned-like-large.pdf");
            if (File.Exists(scanSrc))
            {
                var scan = Path.Combine(work, "scan.pdf");
                File.Copy(scanSrc, scan);
                var resScan = (await engine.ConvertAsync(new[] { scan }, "pdf-md", opts, prefs)).Single();
                Assert.False(resScan.Success);
                Assert.Contains("scanned", resScan.ErrorMessage, StringComparison.OrdinalIgnoreCase);
                Assert.False(Directory.Exists(Path.Combine(work, "scan_for_ai")));
            }
        }
        finally
        {
            try { Directory.Delete(work, true); } catch { }
        }
    }
}
