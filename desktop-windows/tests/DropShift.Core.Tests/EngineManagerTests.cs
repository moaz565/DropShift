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
}
