namespace DropShift.Core.Models;

public enum FileCategory { Video, Audio, Image, Pdf, Office, Markup, Unknown }
public enum ConflictPolicy { Rename, Overwrite, Skip }
public enum OutputLocationMode { SameFolder, ConvertedSubfolder, CustomFolder }

public sealed record ConversionOptions
{
    public int AudioBitrateKbps { get; init; } = 192;
    public int VideoCrf { get; init; } = 24;
    public int? VideoMaxWidth { get; init; } = 1280;
    public int ImageQuality { get; init; } = 85;
    public int ImageScalePercent { get; init; } = 100;
    public int PdfDpi { get; init; } = 150;
    public string PdfCompression { get; init; } = "ebook"; // screen | ebook | printer
    public string PageRange { get; init; } = "";            // "1-3,7"
    public string WatermarkText { get; init; } = "";
    public int RotateDegrees { get; init; } = 90;            // multiples of 90
    public string OutputSuffix { get; init; } = "";          // overrides the target's default suffix
    public ConflictPolicy ConflictPolicy { get; init; } = ConflictPolicy.Rename;
}

/// <summary>Only the fields a preset wants to change; null = keep the user's default.</summary>
public sealed record PresetOverrides
{
    public int? AudioBitrateKbps { get; init; }
    public int? VideoCrf { get; init; }
    public int? VideoMaxWidth { get; init; }
    public int? ImageQuality { get; init; }
    public int? ImageScalePercent { get; init; }
    public int? PdfDpi { get; init; }
    public string? PdfCompression { get; init; }
    public string? OutputSuffix { get; init; }
}

public sealed record QuickPreset(
    string Id,
    string Label,
    string TargetFormat,
    FileCategory[] Categories,
    bool EnabledInMenu,
    PresetOverrides Overrides);

public static class PresetCatalog
{
    public static List<QuickPreset> Defaults() => new()
    {
        new("preset-mp3-320", "MP3 (320 kbps)", "mp3",
            new[] { FileCategory.Video, FileCategory.Audio }, true,
            new PresetOverrides { AudioBitrateKbps = 320 }),
        new("preset-video-small", "Small MP4 (max 1280 px)", "mp4-compressed",
            new[] { FileCategory.Video }, true,
            new PresetOverrides { VideoCrf = 28, VideoMaxWidth = 1280 }),
        new("preset-pdf-email", "Compress PDF (email)", "pdf-compress",
            new[] { FileCategory.Pdf }, true,
            new PresetOverrides { PdfCompression = "ebook" }),
        new("preset-webp-web", "WebP for web (85%)", "webp",
            new[] { FileCategory.Image }, true,
            new PresetOverrides { ImageQuality = 85 }),
        new("preset-img-half", "Resize image 50% (JPG)", "jpg",
            new[] { FileCategory.Image }, true,
            new PresetOverrides { ImageScalePercent = 50, OutputSuffix = "-half" }),
    };

    public static ConversionOptions Apply(ConversionOptions b, PresetOverrides? o) => o is null ? b : b with
    {
        AudioBitrateKbps = o.AudioBitrateKbps ?? b.AudioBitrateKbps,
        VideoCrf = o.VideoCrf ?? b.VideoCrf,
        VideoMaxWidth = o.VideoMaxWidth ?? b.VideoMaxWidth,
        ImageQuality = o.ImageQuality ?? b.ImageQuality,
        ImageScalePercent = o.ImageScalePercent ?? b.ImageScalePercent,
        PdfDpi = o.PdfDpi ?? b.PdfDpi,
        PdfCompression = o.PdfCompression ?? b.PdfCompression,
        OutputSuffix = o.OutputSuffix ?? b.OutputSuffix,
    };
}

/// <summary>Persisted to %APPDATA%\DropShift\settings.json. Edited by DropShift.App, read by DropShift.Cli.</summary>
public sealed record UserPreferences
{
    public ConversionOptions Defaults { get; init; } = new();
    public OutputLocationMode OutputLocation { get; init; } = OutputLocationMode.SameFolder;
    public string CustomOutputFolder { get; init; } = "";
    public List<QuickPreset> Presets { get; init; } = PresetCatalog.Defaults();
    public List<string> HiddenTargets { get; init; } = new();   // all verified routes unhidden; pdf-compress is gated by Ghostscript detection only
    public int BatchWindowMs { get; init; } = 400;               // how long the first process waits for sibling processes
    public int ShowProgressAfterMs { get; init; } = 600;         // quick jobs never show a window
    public int AutoCloseResultSeconds { get; init; } = 2;        // 0 = close immediately when done
    public string MultiSelectModel { get; init; } = "Player";   // Document | Player (see handoff, experiment E1)
    public string FfmpegPath { get; init; } = "";                // optional manual overrides
    public string GhostscriptPath { get; init; } = "";
    public string LibreOfficePath { get; init; } = "";
    public string PdfMdPythonPath { get; init; } = "";           // optional manual override for python.exe with pymupdf4llm
    public bool PdfMdCombineDiagrams { get; init; } = false;     // pack pdf-md images into one diagrams.pdf
    public Dictionary<string, ConversionOptions> LastOptionsByTarget { get; init; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record ConversionResult(
    bool Success,
    string OutputPath,
    string EngineUsed,
    long OriginalBytes,
    long OutputBytes,
    long ElapsedMs,
    string? ErrorMessage = null,
    string? MissingEngineId = null,
    int ImageCount = 0,
    string? WarningMessage = null);

public sealed record ConversionProgress(
    int FileIndex,
    int FileCount,
    string FileName,
    double? Fraction,
    string Stage);
