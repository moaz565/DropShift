using DropShift.Core.Models;

namespace DropShift.Core.Services;

public sealed record FormatTargetMeta(
    string Id,
    string Label,
    string OutputExt,
    FileCategory[] SupportedCategories)
{
    /// <summary>If set, the target is only valid for these input extensions (e.g. docx-md).</summary>
    public string[]? OnlyExtensions { get; init; }
    /// <summary>Needs parameters (page range, watermark text...) so it is not shown in the quick right-click menu.</summary>
    public bool OptionsOnly { get; init; }
    /// <summary>Appended to the output file name, e.g. "-compressed". Prevents same-extension outputs from colliding with the input.</summary>
    public string Suffix { get; init; } = "";
}

public static class FormatRouter
{
    private static readonly Dictionary<string, FileCategory> ExtMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["mp4"] = FileCategory.Video, ["mkv"] = FileCategory.Video, ["mov"] = FileCategory.Video,
        ["webm"] = FileCategory.Video, ["avi"] = FileCategory.Video, ["m4v"] = FileCategory.Video, ["wmv"] = FileCategory.Video,
        ["wav"] = FileCategory.Audio, ["flac"] = FileCategory.Audio, ["m4a"] = FileCategory.Audio,
        ["ogg"] = FileCategory.Audio, ["mp3"] = FileCategory.Audio, ["aac"] = FileCategory.Audio,
        ["opus"] = FileCategory.Audio, ["wma"] = FileCategory.Audio,
        ["png"] = FileCategory.Image, ["jpg"] = FileCategory.Image, ["jpeg"] = FileCategory.Image,
        ["webp"] = FileCategory.Image, ["bmp"] = FileCategory.Image, ["tiff"] = FileCategory.Image,
        ["tif"] = FileCategory.Image, ["gif"] = FileCategory.Image, ["ico"] = FileCategory.Image,
        ["pdf"] = FileCategory.Pdf,
        ["doc"] = FileCategory.Office, ["docx"] = FileCategory.Office, ["rtf"] = FileCategory.Office, ["odt"] = FileCategory.Office,
        ["ppt"] = FileCategory.Office, ["pptx"] = FileCategory.Office, ["odp"] = FileCategory.Office,
        ["xls"] = FileCategory.Office, ["xlsx"] = FileCategory.Office,
        ["md"] = FileCategory.Markup, ["html"] = FileCategory.Markup, ["htm"] = FileCategory.Markup, ["txt"] = FileCategory.Markup,
    };

    public static IEnumerable<string> KnownExtensions => ExtMap.Keys;

    private static readonly FileCategory[] Av = { FileCategory.Video, FileCategory.Audio };
    private static readonly FileCategory[] V = { FileCategory.Video };
    private static readonly FileCategory[] A = { FileCategory.Audio };
    private static readonly FileCategory[] Img = { FileCategory.Image };
    private static readonly FileCategory[] Pdf = { FileCategory.Pdf };
    private static readonly FileCategory[] Off = { FileCategory.Office };

    public static readonly FormatTargetMeta[] Targets =
    {
        new("mp3", "MP3 audio", "mp3", Av),
        new("wav", "WAV (lossless)", "wav", Av),
        new("flac", "FLAC audio", "flac", Av),
        new("mp4-compressed", "MP4 (compressed)", "mp4", V) { Suffix = "-compressed" },
        new("gif", "Animated GIF", "gif", V),
        new("png", "PNG image", "png", Img),
        new("jpg", "JPG image", "jpg", Img),
        new("webp", "WebP image", "webp", Img),
        new("ico", "Windows icon (.ico)", "ico", Img),
        new("pdf", "PDF document", "pdf", new[] { FileCategory.Image, FileCategory.Office, FileCategory.Markup }),
        new("pdf-compress", "Compress PDF", "pdf", Pdf) { Suffix = "-compressed" },
        new("pdf-pages-png", "PDF pages as PNG (zip)", "zip", Pdf) { Suffix = "-pages" },
        new("pdf-pages-jpg", "PDF pages as JPG (zip)", "zip", Pdf) { Suffix = "-pages" },
        new("pdf-split", "Split into single pages (zip)", "zip", Pdf) { Suffix = "-split" },
        new("pdf-rotate", "Rotate 90° clockwise", "pdf", Pdf) { Suffix = "-rotated" },
        new("pdf-extract", "Extract pages…", "pdf", Pdf) { Suffix = "-extract", OptionsOnly = true },
        new("pdf-watermark", "Add text watermark…", "pdf", Pdf) { Suffix = "-watermarked", OptionsOnly = true },
        new("pdf-text", "PDF to text (.txt)", "txt", Pdf),
        new("pdf-md", "PDF to Markdown (.md + diagrams)", "md", new[] { FileCategory.Pdf, FileCategory.Office }) { OnlyExtensions = new[] { "pdf", "ppt", "pptx" }, Suffix = "_for_ai" },
        new("pdf-merge", "Merge selected PDFs", "pdf", Pdf) { Suffix = "-merged" },
        new("docx-md", "Markdown (.md)", "md", Off) { OnlyExtensions = new[] { "docx" } },
        new("docx-html", "Clean HTML", "html", Off) { OnlyExtensions = new[] { "docx" } },
    };

    public static FileCategory DetectCategory(string filePath)
    {
        var ext = Path.GetExtension(filePath).TrimStart('.');
        return ExtMap.TryGetValue(ext, out var cat) ? cat : FileCategory.Unknown;
    }

    /// <param name="excludeSameFormat">Hide e.g. "MP3" for an .mp3 file (used for the quick right-click menu).</param>
    public static IReadOnlyList<FormatTargetMeta> GetValidTargets(IReadOnlyList<string> filePaths, bool excludeSameFormat = false)
    {
        if (filePaths.Count == 0) return Array.Empty<FormatTargetMeta>();
        var categories = filePaths.Select(DetectCategory).Distinct().ToArray();
        var exts = filePaths.Select(p => Path.GetExtension(p).TrimStart('.').ToLowerInvariant()).Distinct().ToArray();
        var allPdf = categories.Length == 1 && categories[0] == FileCategory.Pdf;

        return Targets.Where(t =>
        {
            if (t.Id == "pdf-merge") return allPdf && filePaths.Count >= 2;
            if (!categories.All(c => t.SupportedCategories.Contains(c))) return false;
            if (t.OnlyExtensions is not null && !exts.All(e => t.OnlyExtensions.Contains(e))) return false;
            if (excludeSameFormat && t.SupportedCategories.All(c => c != FileCategory.Pdf)
                && exts.All(e => e == t.OutputExt || (e == "jpeg" && t.OutputExt == "jpg"))) return false;
            return true;
        }).ToList();
    }

    public static string ResolveOutputPath(
        string inputFilePath,
        string targetExt,
        string suffix,
        ConflictPolicy policy,
        OutputLocationMode locationMode,
        string? customFolder = null)
    {
        var sourceDir = Path.GetDirectoryName(inputFilePath) ?? Environment.CurrentDirectory;
        var outDir = locationMode switch
        {
            OutputLocationMode.ConvertedSubfolder => Path.Combine(sourceDir, "converted"),
            OutputLocationMode.CustomFolder when !string.IsNullOrWhiteSpace(customFolder) => customFolder!,
            _ => sourceDir
        };

        Directory.CreateDirectory(outDir);
        var stem = Path.GetFileNameWithoutExtension(inputFilePath) + suffix;
        var cleanExt = targetExt.TrimStart('.');
        var candidate = Path.Combine(outDir, $"{stem}.{cleanExt}");

        // Never let the output land on top of the input, whatever the policy says.
        var mustRename = policy == ConflictPolicy.Rename || SamePath(candidate, inputFilePath);
        if (File.Exists(candidate) && mustRename)
        {
            int counter = 1;
            while (File.Exists(Path.Combine(outDir, $"{stem} ({counter}).{cleanExt}"))) counter++;
            candidate = Path.Combine(outDir, $"{stem} ({counter}).{cleanExt}");
        }
        return candidate;
    }

    public static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>"1-3,7" -> zero-based page indices. Empty input = all pages.</summary>
    public static int[] ParsePageRange(string? rangeInput, int totalPages)
    {
        if (totalPages <= 0) return Array.Empty<int>();
        if (string.IsNullOrWhiteSpace(rangeInput)) return Enumerable.Range(0, totalPages).ToArray();

        var indices = new SortedSet<int>();
        foreach (var rawPart in rangeInput.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (rawPart.Contains('-'))
            {
                var bounds = rawPart.Split('-', StringSplitOptions.TrimEntries);
                if (bounds.Length == 2 && int.TryParse(bounds[0], out var a) && int.TryParse(bounds[1], out var b))
                {
                    var start = Math.Max(1, Math.Min(a, b));
                    var end = Math.Min(totalPages, Math.Max(a, b));
                    for (int p = start; p <= end; p++) indices.Add(p - 1);
                }
            }
            else if (int.TryParse(rawPart, out var single) && single >= 1 && single <= totalPages)
            {
                indices.Add(single - 1);
            }
        }
        return indices.ToArray();
    }
}
