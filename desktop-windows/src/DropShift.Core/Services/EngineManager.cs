using DropShift.Core.Models;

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
        Status("ghostscript", "Ghostscript (PDF compress / rasterize)", ResolveGhostscript(), "winget install --id ArtifexSoftware.GhostScript -e"),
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

    public string? ResolveGhostscript() => First(
        Override(_prefs.GhostscriptPath),
        Path.Combine(AppPaths.EnginesRoot, "ghostscript", "gswin64c.exe"),
        FindOnPath("gswin64c.exe"),
        Path.Combine(WingetLinks, "gswin64c.exe"),
        NewestGsUnder(Path.Combine(ProgramFiles, "gs")),
        NewestGsUnder(Path.Combine(ProgramFilesX86, "gs")));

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

    public string RequireFfmpeg() => ResolveFfmpeg() ?? throw new EngineMissingException("ffmpeg", "FFmpeg", "Gyan.FFmpeg");
    public string RequireGhostscript() => ResolveGhostscript() ?? throw new EngineMissingException("ghostscript", "Ghostscript", "ArtifexSoftware.GhostScript");

    /// <summary>Runs `winget install` silently. Verify the package ids with `winget search` if one ever stops resolving.</summary>
    public async Task InstallViaWingetAsync(string wingetId, CancellationToken ct = default)
    {
        var winget = FindOnPath("winget.exe") ?? Path.Combine(Local, "Microsoft", "WindowsApps", "winget.exe");
        if (!File.Exists(winget)) throw new FileNotFoundException("winget.exe was not found. Install 'App Installer' from the Microsoft Store.");
        var res = await ProcessRunner.RunAsync(winget, new[]
        {
            "install", "--id", wingetId, "-e", "--silent",
            "--accept-package-agreements", "--accept-source-agreements"
        }, ct);
        if (res.ExitCode != 0) throw new InvalidOperationException($"winget exited with {res.ExitCode}:\n{res.Tail}");
    }

    // ---- helpers ----
    private static string? Override(string path) => string.IsNullOrWhiteSpace(path) ? null : path;
    private static string? First(params string?[] paths) => paths.FirstOrDefault(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p));

    private static string? FindOnPath(string exeName)
    {
        var envPath = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(envPath)) return null;
        foreach (var dir in envPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var full = Path.Combine(dir.Trim(), exeName);
                if (File.Exists(full)) return full;
            }
            catch { /* malformed PATH entry */ }
        }
        return null;
    }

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
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .Select(d => Path.Combine(d, "bin", "gswin64c.exe"))
                .FirstOrDefault(File.Exists);
        }
        catch { return null; }
    }
}
