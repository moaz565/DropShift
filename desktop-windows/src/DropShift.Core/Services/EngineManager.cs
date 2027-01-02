using DropShift.Core.Models;
using Microsoft.Win32;

namespace DropShift.Core.Services;

/// <summary>Thrown when an external tool is needed but not installed. The CLI offers to install it via winget.</summary>
public sealed class EngineMissingException : Exception
{
    public string EngineId { get; }
    public string DisplayName { get; }
    public string WingetId { get; }

    public EngineMissingException(string engineId, string displayName, string wingetId)
        : base($"{displayName} is not installed. Install it with:  winget install --id {wingetId} -e")
    {
        EngineId = engineId;
        DisplayName = displayName;
        WingetId = wingetId;
    }
}

public sealed record DetectedEngineStatus(string Id, string Name, bool Available, string? Path, string InstallHint);

/// <summary>
/// Finds ffmpeg / Ghostscript / LibreOffice / Edge / MS Office. Personal-use policy: we do NOT bundle or download
/// engines ourselves; we detect them and offer `winget install` when something is missing.
/// </summary>
public sealed class EngineManager
{
    private readonly UserPreferences _prefs;
    public EngineManager(UserPreferences? prefs = null) => _prefs = prefs ?? SettingsStore.Load();

    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    private static string ProgramFiles => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
    private static string ProgramFilesX86 => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
    private static string WingetLinks => Path.Combine(Local, "Microsoft", "WinGet", "Links");
    private static string WingetPackages => Path.Combine(Local, "Microsoft", "WinGet", "Packages");

    public IReadOnlyList<DetectedEngineStatus> ProbeAll() => new[]
    {
        Status("ffmpeg", "FFmpeg (audio/video)", ResolveFfmpeg(), "winget install --id Gyan.FFmpeg -e"),
        Status("mutool", "MuPDF mutool (PDF pages to PNG/JPG)", ResolveMutool(), "winget install --id ArtifexSoftware.mutool -e"),
        Status("ghostscript", "Ghostscript (optional, PDF compress)", ResolveGhostscript(), "Install from ghostscript.com (optional, for PDF compress)"),
        Status("pymupdf4llm", "Python + PyMuPDF4LLM (optional, PDF to Markdown)", ResolvePdfMdPython(), "Install Python and run: pip install pymupdf4llm"),
        Status("libreoffice", "LibreOffice (Office to PDF)", ResolveLibreOffice(), "winget install --id TheDocumentFoundation.LibreOffice -e"),
        Status("browser", "Edge / Chrome (HTML, Markdown, DOCX to PDF)", ResolveBrowser(), "Edge ships with Windows"),
        Status("msoffice", "Microsoft Office (Word / PowerPoint / Excel)", IsComInstalled("Word.Application") ? "COM" : null, "optional"),
    };

    private static DetectedEngineStatus Status(string id, string name, string? path, string hint) =>
        new(id, name, path is not null, path, hint);

    public string? ResolveFfmpeg() => First(
        Override(_prefs.FfmpegPath),
        Path.Combine(AppPaths.EnginesRoot, "ffmpeg", "ffmpeg.exe"),
        FindOnPath("ffmpeg.exe"),
        Path.Combine(WingetLinks, "ffmpeg.exe"),
        FindInWingetPackages("Gyan.FFmpeg", "ffmpeg.exe"));

    public string? ResolveMutool() => First(
        Path.Combine(AppPaths.EnginesRoot, "mutool", "mutool.exe"),
        FindOnPath("mutool.exe"),
        Path.Combine(WingetLinks, "mutool.exe"),
        FindInWingetPackages("ArtifexSoftware.mutool", "mutool.exe"));

    /// <summary>
    /// Detect-only probe for Ghostscript (never cached negative, never installed via winget):
    /// manual override -> gswin64c.exe on PATH -> %ProgramFiles%\gs\gs*\bin\gswin64c.exe -> HKLM\SOFTWARE\Artifex\GPL Ghostscript.
    /// </summary>
    public string? ResolveGhostscript() => First(
        Override(_prefs.GhostscriptPath),
        FindOnPath("gswin64c.exe"),
        NewestGsUnder(Path.Combine(ProgramFiles, "gs")),
        FindGhostscriptInRegistry());

    public string? ResolveLibreOffice() => First(
        Override(_prefs.LibreOfficePath),
        Path.Combine(ProgramFiles, "LibreOffice", "program", "soffice.exe"),
        Path.Combine(ProgramFilesX86, "LibreOffice", "program", "soffice.exe"));

    /// <summary>Headless Chromium used for HTML/Markdown/DOCX to PDF (Edge is on every Windows 10/11 box).</summary>
    public string? ResolveBrowser() => First(
        Path.Combine(ProgramFilesX86, "Microsoft", "Edge", "Application", "msedge.exe"),
        Path.Combine(ProgramFiles, "Microsoft", "Edge", "Application", "msedge.exe"),
        Path.Combine(ProgramFiles, "Google", "Chrome", "Application", "chrome.exe"),
        Path.Combine(ProgramFilesX86, "Google", "Chrome", "Application", "chrome.exe"),
        Path.Combine(Local, "Google", "Chrome", "Application", "chrome.exe"));

    public static bool IsComInstalled(string progId)
    {
        try { return Type.GetTypeFromProgID(progId) is not null; } catch { return false; }
    }

    /// <summary>True when PowerPoint COM or LibreOffice is available to convert .ppt/.pptx to PDF.</summary>
    public bool HasPresentationOfficeEngine() =>
        IsComInstalled("PowerPoint.Application") || ResolveLibreOffice() is not null;

    public string RequireFfmpeg() => ResolveFfmpeg() ?? throw new EngineMissingException("ffmpeg", "FFmpeg", "Gyan.FFmpeg");
    public string RequireMutool() => ResolveMutool() ?? throw new EngineMissingException("mutool", "MuPDF (mutool)", "ArtifexSoftware.mutool");
    public string RequireGhostscript() => ResolveGhostscript()
        ?? throw new InvalidOperationException("Install Ghostscript from ghostscript.com to enable PDF compression.");

    /// <summary>Returns true if <paramref name="path"/> is under the Microsoft Store <c>WindowsApps</c> alias directory.</summary>
    public static bool IsWindowsStorePythonStub(string path) =>
        path.Contains(@"\Microsoft\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Finds a real Python executable by checking the manual override, PATH (skipping Store stubs and continuing
    /// to subsequent entries), standard per-user/system Python install folders, and WindowsApps aliases verified
    /// by actually running them (so a real Store-installed Python still works).
    /// </summary>
    public string? ResolveUsablePython()
    {
        foreach (var py in EnumeratePythonCandidates(_prefs.PdfMdPythonPath))
        {
            if (IsRunnablePython(py)) return py;
        }
        return null;
    }

    /// <summary>
    /// Enumerates existing candidate Python executables in priority order without stopping at the first PATH hit:
    /// explicit override -> non-WindowsApps PATH entries -> standard Python install folders -> WindowsApps PATH entries.
    /// Callers must verify each candidate actually runs (and imports required modules), so a Store stub is skipped
    /// while a real Store-installed Python can still be accepted.
    /// </summary>
    public static IEnumerable<string> EnumeratePythonCandidates(
        string? configuredPath,
        string? pathValue = null,
        IEnumerable<string>? installRoots = null)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var primary = new List<string>();
        var windowsApps = new List<string>();

        void AddIfExists(string? p, bool deferIfWindowsApps = true)
        {
            if (string.IsNullOrWhiteSpace(p) || !File.Exists(p)) return;
            var full = p;
            try { full = Path.GetFullPath(p); } catch { }
            if (!seen.Add(full)) return;
            if (deferIfWindowsApps && IsWindowsStorePythonStub(full))
                windowsApps.Add(full);
            else
                primary.Add(full);
        }

        // Explicit user override is always tried first (even if Store-installed).
        AddIfExists(configuredPath, deferIfWindowsApps: false);

        foreach (var p in FindAllOnPath("python.exe", pathValue))
            AddIfExists(p);
        foreach (var p in FindAllOnPath("python3.exe", pathValue))
            AddIfExists(p);

        var roots = installRoots ?? new[] { Path.Combine(Local, "Programs", "Python"), ProgramFiles };
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.EnumerateDirectories(root, "Python3*").OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
                    AddIfExists(Path.Combine(dir, "python.exe"));
            }
            catch { }
        }

        foreach (var p in primary) yield return p;
        foreach (var p in windowsApps) yield return p;
    }

    /// <summary>
    /// Detect-only probe for a Python executable that already has <c>pymupdf4llm</c> installed.
    /// Continues past non-runnable entries (including the Microsoft Store stub) and accepts a real
    /// Store-installed Python if it runs and imports <c>pymupdf4llm</c>.
    /// </summary>
    public string? ResolvePdfMdPython()
    {
        foreach (var py in EnumeratePythonCandidates(_prefs.PdfMdPythonPath))
        {
            if (HasPyMuPdf4Llm(py)) return py;
        }
        return null;
    }

    public string RequirePdfMdPython() => ResolvePdfMdPython()
        ?? throw new InvalidOperationException("Install Python and pymupdf4llm (pip install pymupdf4llm) to enable PDF to Markdown.");

    /// <summary>
    /// Installs Python 3.12 (only if no usable Python is found) via winget and installs
    /// <c>pymupdf4llm==2.3.*</c> via pip. Verifies <c>import pymupdf4llm</c> and returns the python.exe path.
    /// </summary>
    public async Task<string> InstallPdfMdSupportAsync(Action<string>? report = null, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var effectiveTimeout = timeout ?? DefaultWingetTimeout;
        var python = ResolveUsablePython();
        if (python is null)
        {
            report?.Invoke("Installing Python 3.12 via winget…");
            await InstallViaWingetAsync("Python.Python.3.12", ct, effectiveTimeout);
            RefreshProcessPathFromRegistry();
            python = ResolveUsablePython()
                ?? throw new InvalidOperationException("Python 3.12 install completed, but a usable python.exe could not be found.");
        }

        report?.Invoke("Installing pymupdf4llm==2.3.* via pip…");
        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        ProcessResult res;
        try
        {
            res = await ProcessRunner.RunAsync(python, new[] { "-m", "pip", "install", "pymupdf4llm==2.3.*" }, linkedCts.Token);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            throw new TimeoutException($"pip install pymupdf4llm==2.3.* timed out after {effectiveTimeout.TotalMinutes:0.#} minutes.");
        }

        if (res.ExitCode != 0)
            throw new InvalidOperationException($"pip install failed (exit {res.ExitCode}):\n{res.Tail}");

        report?.Invoke("Verifying import pymupdf4llm…");
        if (!HasPyMuPdf4Llm(python))
            throw new InvalidOperationException("pip install finished, but 'import pymupdf4llm' failed.");

        return python;
    }

    private static bool IsRunnablePython(string pythonExe)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import sys");
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return false;
            if (!p.WaitForExit(10000)) { try { p.Kill(entireProcessTree: true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static bool HasPyMuPdf4Llm(string pythonExe)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = pythonExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("import pymupdf4llm");
            using var p = System.Diagnostics.Process.Start(psi);
            if (p is null) return false;
            if (!p.WaitForExit(10000)) { try { p.Kill(entireProcessTree: true); } catch { } return false; }
            return p.ExitCode == 0;
        }
        catch { return false; }
    }

    private static readonly TimeSpan DefaultWingetTimeout = TimeSpan.FromMinutes(10);

    /// <summary>Builds the silent winget install arguments for <paramref name="wingetId"/>.</summary>
    public static IReadOnlyList<string> BuildWingetInstallArgs(string wingetId) => new[]
    {
        "install", "--id", wingetId, "-e", "--silent",
        "--accept-package-agreements", "--accept-source-agreements"
    };

    /// <summary>
    /// Runs `winget install` with per-engine arguments and a timeout. On timeout, kills only the
    /// installer process tree DropShift started, re-detects, and throws without assuming success.
    /// </summary>
    public async Task InstallViaWingetAsync(string wingetId, CancellationToken ct = default, TimeSpan? timeout = null)
    {
        var winget = FindOnPath("winget.exe") ?? Path.Combine(Local, "Microsoft", "WindowsApps", "winget.exe");
        if (!File.Exists(winget)) throw new FileNotFoundException("winget.exe was not found. Install 'App Installer' from the Microsoft Store.");

        var effectiveTimeout = timeout ?? DefaultWingetTimeout;
        using var timeoutCts = new CancellationTokenSource(effectiveTimeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

        ProcessResult res;
        try
        {
            res = await ProcessRunner.RunAsync(winget, BuildWingetInstallArgs(wingetId), linkedCts.Token);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            RefreshProcessPathFromRegistry();
            throw new TimeoutException($"winget install for '{wingetId}' timed out after {effectiveTimeout.TotalMinutes:0.#} minutes. The installer was stopped; no files were modified.");
        }

        if (res.ExitCode != 0) throw new InvalidOperationException($"winget exited with {res.ExitCode}:\n{res.Tail}");
        RefreshProcessPathFromRegistry();
    }

    /// <summary>
    /// Re-reads Machine and User PATH from the registry, expands environment variables, and updates
    /// the current process PATH so newly installed engines are found without restarting.
    /// </summary>
    public static void RefreshProcessPathFromRegistry()
    {
        var (machinePath, userPath) = ReadRegistryPaths();
        var merged = MergeAndExpandPath(Environment.GetEnvironmentVariable("PATH"), machinePath, userPath);
        if (!string.IsNullOrEmpty(merged))
            Environment.SetEnvironmentVariable("PATH", merged);
    }

    public static string MergeAndExpandPath(string? processPath, string? machinePath, string? userPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var dirs = new List<string>();
        foreach (var raw in new[] { userPath, machinePath, processPath })
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var expanded = Environment.ExpandEnvironmentVariables(raw);
            foreach (var part in expanded.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = part.Trim().TrimEnd('\\', '/');
                if (trimmed.Length == 0) continue;
                if (seen.Add(trimmed))
                    dirs.Add(trimmed);
            }
        }
        return string.Join(Path.PathSeparator, dirs);
    }

    private static (string? MachinePath, string? UserPath) ReadRegistryPaths()
    {
        string? machine = null;
        string? user = null;
        try
        {
            using var hklm = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
            machine = hklm?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch { }
        try
        {
            using var hkcu = Registry.CurrentUser.OpenSubKey(@"Environment");
            user = hkcu?.GetValue("Path", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        catch { }
        return (machine, user);
    }

    // ---- helpers ----
    private static string? Override(string path) => string.IsNullOrWhiteSpace(path) ? null : path;
    private static string? First(params string?[] paths) => paths.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));

    /// <summary>Returns every existing <paramref name="exeName"/> found on PATH in search order, deduplicated case-insensitively.</summary>
    public static IEnumerable<string> FindAllOnPath(string exeName, string? pathValue = null)
    {
        var envPath = pathValue;
        if (envPath is null)
        {
            var (machinePath, userPath) = ReadRegistryPaths();
            envPath = MergeAndExpandPath(Environment.GetEnvironmentVariable("PATH"), machinePath, userPath);
        }
        if (string.IsNullOrWhiteSpace(envPath)) yield break;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string? full = null;
            try
            {
                var candidate = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(candidate)) full = Path.GetFullPath(candidate);
            }
            catch { /* malformed PATH entry */ }
            if (full is not null && seen.Add(full))
                yield return full;
        }
    }

    private static string? FindOnPath(string exeName) => FindAllOnPath(exeName).FirstOrDefault();

    private static string? FindInWingetPackages(string packagePrefix, string exeName)
    {
        try
        {
            if (!Directory.Exists(WingetPackages)) return null;
            foreach (var dir in Directory.EnumerateDirectories(WingetPackages, packagePrefix + "*"))
            {
                var hit = Directory.EnumerateFiles(dir, exeName, SearchOption.AllDirectories).FirstOrDefault();
                if (hit is not null) return hit;
            }
        }
        catch { }
        return null;
    }

    private static string? NewestGsUnder(string gsRoot)
    {
        try
        {
            if (!Directory.Exists(gsRoot)) return null;
            return Directory.EnumerateDirectories(gsRoot, "gs*")
                .OrderByDescending(d => ParseVersion(Path.GetFileName(d).TrimStart('g', 's', 'G', 'S')))
                .Select(d => Path.Combine(d, "bin", "gswin64c.exe"))
                .FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }

    private static string? FindGhostscriptInRegistry()
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                .OpenSubKey(@"SOFTWARE\Artifex\GPL Ghostscript");
            if (baseKey is null) return null;

            foreach (var subName in baseKey.GetSubKeyNames().OrderByDescending(ParseVersion))
            {
                using var sub = baseKey.OpenSubKey(subName);
                if (sub is null) continue;
                var gsDll = sub.GetValue("GS_DLL") as string;
                if (!string.IsNullOrWhiteSpace(gsDll))
                {
                    var binDir = Path.GetDirectoryName(gsDll);
                    if (binDir is not null)
                    {
                        var exe = Path.Combine(binDir, "gswin64c.exe");
                        if (File.Exists(exe)) return exe;
                    }
                }
                var dir = sub.GetValue("") as string ?? sub.GetValue("InstallDir") as string;
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    var exe = Path.Combine(dir, "bin", "gswin64c.exe");
                    if (File.Exists(exe)) return exe;
                }
            }
        }
        catch { }
        return null;
    }

    private static Version ParseVersion(string raw)
    {
        var clean = new string(raw.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(clean, out var v) ? v : new Version(0, 0);
    }
}
