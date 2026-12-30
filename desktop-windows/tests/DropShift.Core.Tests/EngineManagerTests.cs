using DropShift.Core.Models;
using DropShift.Core.Services;

namespace DropShift.Core.Tests;

public class EngineManagerTests
{
    [Fact]
    public void BuildWingetInstallArgs_IncludesSilentAndAgreements()
    {
        foreach (var id in new[] { "Gyan.FFmpeg", "TheDocumentFoundation.LibreOffice", "ArtifexSoftware.mutool" })
        {
            var args = EngineManager.BuildWingetInstallArgs(id);
            Assert.Contains("--silent", args);
            Assert.Contains(id, args);
            Assert.Contains("--accept-package-agreements", args);
            Assert.Contains("--accept-source-agreements", args);
        }
    }

    [Fact]
    public void RequireGhostscript_WhenMissing_ThrowsClearMessageWithoutWingetId()
    {
        var mgr = new EngineManager(new UserPreferences());
        if (mgr.ResolveGhostscript() is not null) return; // skip if Ghostscript is installed on this PC

        var ex = Assert.Throws<InvalidOperationException>(() => mgr.RequireGhostscript());
        Assert.Equal("Install Ghostscript from ghostscript.com to enable PDF compression.", ex.Message);
        Assert.IsNotType<EngineMissingException>(ex);
    }

    [Fact]
    public void MergeAndExpandPath_ExpandsVariablesAndDeduplicatesCaseInsensitively()
    {
        var merged = EngineManager.MergeAndExpandPath(
            processPath: @"C:\Tools\;C:\Shared",
            machinePath: @"%SystemRoot%\System32;c:\tools",
            userPath: @"C:\UserBin\;C:\Shared\");

        var parts = merged.Split(Path.PathSeparator);
        Assert.Contains(@"C:\UserBin", parts);
        Assert.Contains(@"C:\Shared", parts);
        Assert.Contains(@"C:\Tools", parts, StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(parts, p => p.Contains("%SystemRoot%"));
        Assert.Equal(parts.Length, parts.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public void FormatFailureSummary_ShowsCountsFirstErrorsAndLogPath()
    {
        var results = new List<ConversionResult>
        {
            new(true, "ok.png", "Skia", 10, 10, 5),
            new(false, "", "Error", 10, 0, 5, "a.pdf: encrypted"),
            new(false, "", "Error", 10, 0, 5, "b.pdf: locked"),
            new(false, "", "Error", 10, 0, 5, "c.pdf: read-only"),
            new(false, "", "Error", 10, 0, 5, "d.pdf: corrupt"),
            new(false, "", "Error", 10, 0, 5, "e.pdf: missing"),
            new(false, "", "Error", 10, 0, 5, "f.pdf: extra")
        };

        var summary = ConversionEngine.FormatFailureSummary(results, @"C:\logs\ds.log");

        Assert.Contains("6 of 7 failed:", summary);
        Assert.Contains("a.pdf: encrypted", summary);
        Assert.Contains("e.pdf: missing", summary);
        Assert.DoesNotContain("f.pdf: extra", summary);
        Assert.Contains("...and 1 more.", summary);
        Assert.Contains(@"Log: C:\logs\ds.log", summary);
    }

    [Theory]
    [InlineData(@"C:\Users\moaz\AppData\Local\Microsoft\WindowsApps\python.exe", true)]
    [InlineData(@"c:\users\moaz\appdata\local\microsoft\windowsapps\python3.exe", true)]
    [InlineData(@"C:\Users\moaz\AppData\Local\Programs\Python\Python312\python.exe", false)]
    [InlineData(@"C:\Python312\python.exe", false)]
    public void IsWindowsStorePythonStub_DetectsWindowsAppsAliases(string path, bool expected)
    {
        Assert.Equal(expected, EngineManager.IsWindowsStorePythonStub(path));
    }

    [Fact]
    public void RequirePdfMdPython_WhenMissing_ThrowsClearMessageWithoutWingetId()
    {
        var mgr = new EngineManager(new UserPreferences { PdfMdPythonPath = @"C:\Users\moaz\AppData\Local\Microsoft\WindowsApps\python.exe" });
        if (mgr.ResolvePdfMdPython() is not null) return; // skip if installed globally

        var ex = Assert.Throws<InvalidOperationException>(() => mgr.RequirePdfMdPython());
        Assert.Contains("pymupdf4llm", ex.Message);
        Assert.IsNotType<EngineMissingException>(ex);
    }

    [Fact]
    public void FindAllOnPath_ReturnsAllMatchesInOrderAndDeduplicates()
    {
        var root = Path.Combine(Path.GetTempPath(), "ds-path-test-" + Guid.NewGuid().ToString("N"));
        var dirA = Path.Combine(root, "a");
        var dirB = Path.Combine(root, "b");
        var dirEmpty = Path.Combine(root, "empty");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);
        Directory.CreateDirectory(dirEmpty);
        try
        {
            var pyA = Path.Combine(dirA, "python.exe");
            var pyB = Path.Combine(dirB, "python.exe");
            File.WriteAllBytes(pyA, []);
            File.WriteAllBytes(pyB, []);

            var syntheticPath = string.Join(Path.PathSeparator, dirA, dirEmpty, dirB, dirA.ToUpperInvariant());
            var hits = EngineManager.FindAllOnPath("python.exe", syntheticPath).ToList();

            Assert.Equal(new[] { pyA, pyB }, hits, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void EnumeratePythonCandidates_ChecksNonWindowsAppsBeforeWindowsApps_AndStillIncludesStorePython()
    {
        var root = Path.Combine(Path.GetTempPath(), "ds-py-test-" + Guid.NewGuid().ToString("N"));
        var winApps = Path.Combine(root, "Microsoft", "WindowsApps");
        var realDir = Path.Combine(root, "Python314");
        var storeLike = Path.Combine(winApps, "python.exe");
        var realPy = Path.Combine(realDir, "python.exe");
        Directory.CreateDirectory(winApps);
        Directory.CreateDirectory(realDir);
        try
        {
            File.WriteAllBytes(storeLike, []);
            File.WriteAllBytes(realPy, []);

            // WindowsApps appears FIRST on synthetic PATH, just like HKCU before HKLM on Windows.
            var syntheticPath = string.Join(Path.PathSeparator, winApps, realDir);
            var candidates = EngineManager.EnumeratePythonCandidates(
                configuredPath: "",
                pathValue: syntheticPath,
                installRoots: []).ToList();

            Assert.Equal(new[] { realPy, storeLike }, candidates, StringComparer.OrdinalIgnoreCase);

            // An explicit configured Store path is still tried first so a real Store-installed Python works.
            var configuredCandidates = EngineManager.EnumeratePythonCandidates(
                configuredPath: storeLike,
                pathValue: syntheticPath,
                installRoots: []).ToList();

            Assert.Equal(new[] { storeLike, realPy }, configuredCandidates, StringComparer.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    [Fact]
    public void ResolvePdfMdPython_SkipsStoreStubOnRealPathAndAcceptsWorkingPython()
    {
        // Regression test: with PdfMdPythonPath empty, PATH has WindowsApps\python.exe before any HKLM Python.
        // DropShift must skip the non-runnable Store stub and accept the next python.exe that imports pymupdf4llm.
        var mgr = new EngineManager(new UserPreferences { PdfMdPythonPath = "" });
        var firstOnPath = EngineManager.FindAllOnPath("python.exe").ToList();
        if (firstOnPath.Count < 2 || !EngineManager.IsWindowsStorePythonStub(firstOnPath[0]))
            return; // machine does not reproduce WindowsApps-before-Python layout

        var resolved = mgr.ResolvePdfMdPython();
        if (resolved is null)
            return; // no Python on PATH has pymupdf4llm installed

        Assert.False(EngineManager.IsWindowsStorePythonStub(resolved));
    }
}
