using System.Diagnostics;
using System.IO.Compression;
using System.Text.RegularExpressions;
using DropShift.Core.Models;

namespace DropShift.Core.Services;

public sealed class ConversionEngine
{
    private readonly EngineManager _engines;
    private readonly PdfExporter _pdfExporter;

    public ConversionEngine(EngineManager engines)
    {
        _engines = engines;
        _pdfExporter = new PdfExporter(engines);
    }

    /// <summary>
    /// Converts every input. Targets that combine files (pdf-merge, several images -> one PDF) produce ONE result;
    /// everything else loops over the files (the old engine silently converted only the first file).
    /// </summary>
    public async Task<IReadOnlyList<ConversionResult>> ConvertAsync(
        IReadOnlyList<string> inputs,
        string targetId,
        ConversionOptions options,
        UserPreferences prefs,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken ct = default)
    {
        var results = new List<ConversionResult>();
        var target = FormatRouter.Targets.FirstOrDefault(t => t.Id.Equals(targetId, StringComparison.OrdinalIgnoreCase));
        if (target is null) return new[] { Failure($"Unknown target format '{targetId}'.") };

        var files = new List<string>();
        foreach (var raw in inputs)
        {
            var full = Path.GetFullPath(raw);
            if (File.Exists(full)) files.Add(full);
            else results.Add(Failure($"File not found: {raw}"));
        }
        if (files.Count == 0) return results.Count > 0 ? results : new[] { Failure("No input files.") };

        bool combine = target.Id == "pdf-merge"
            || (target.Id == "pdf" && files.Count > 1 && files.All(f => FormatRouter.DetectCategory(f) == FileCategory.Image));

        if (combine)
        {
            results.Add(await RunOneAsync(files, target, 1, 1, options, prefs, progress, ct));
        }
        else
        {
            for (int i = 0; i < files.Count; i++)
            {
                if (ct.IsCancellationRequested) { results.Add(Failure("Cancelled.")); break; }
                results.Add(await RunOneAsync(new[] { files[i] }, target, i + 1, files.Count, options, prefs, progress, ct));
            }
        }
        return results;
    }

    public static string FormatFailureSummary(IReadOnlyList<ConversionResult> results, string logFile, int maxErrors = 5)
    {
        var failures = results.Where(r => !r.Success).ToList();
        var lines = new List<string> { $"{failures.Count} of {results.Count} failed:" };
        lines.AddRange(failures.Select(f => f.ErrorMessage).Where(m => !string.IsNullOrWhiteSpace(m)).Take(maxErrors)!);
        if (failures.Count > maxErrors)
            lines.Add($"...and {failures.Count - maxErrors} more.");
        lines.Add($"Log: {logFile}");
        return string.Join("\n\n", lines);
    }

    private async Task<ConversionResult> RunOneAsync(
        IReadOnlyList<string> files,
        FormatTargetMeta target,
        int index,
        int count,
        ConversionOptions options,
        UserPreferences prefs,
        IProgress<ConversionProgress>? progress,
        CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var primary = files[0];
        var name = Path.GetFileName(primary);
        long originalBytes = 0;
        string? tmpPath = null;

        void Report(double? fraction, string stage) => progress?.Report(new ConversionProgress(index, count, name, fraction, stage));

        try
        {
            originalBytes = files.Sum(f => new FileInfo(f).Length);
            Report(null, "Starting");

            if (target.Id == "pdf-md")
                return await RunPdfMdAsync(primary, originalBytes, options, prefs, Report, sw, ct);

            var suffix = string.IsNullOrEmpty(options.OutputSuffix) ? target.Suffix : options.OutputSuffix;
            var outPath = FormatRouter.ResolveOutputPath(primary, target.OutputExt, suffix, options.ConflictPolicy, prefs.OutputLocation, prefs.CustomOutputFolder);

            if (options.ConflictPolicy == ConflictPolicy.Skip && File.Exists(outPath))
                return new ConversionResult(true, outPath, "Skipped (already exists)", originalBytes, new FileInfo(outPath).Length, sw.ElapsedMilliseconds);

            // Always write to a temp name next to the target, then move: no half-written files, and input != output is guaranteed.
            tmpPath = Path.Combine(Path.GetDirectoryName(outPath)!,
                $"{Path.GetFileNameWithoutExtension(outPath)}.part-{Guid.NewGuid():N}{Path.GetExtension(outPath)}");

            var engineUsed = await DispatchAsync(target.Id, files, tmpPath, options, Report, ct);

            File.Move(tmpPath, outPath, overwrite: true);
            tmpPath = null;
            Log.Info($"OK  {target.Id}  {name}  ->  {outPath}  [{engineUsed}] {sw.ElapsedMilliseconds} ms");
            return new ConversionResult(true, outPath, engineUsed, originalBytes, new FileInfo(outPath).Length, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            return new ConversionResult(false, "", "Cancelled", originalBytes, 0, sw.ElapsedMilliseconds, "Cancelled.");
        }
        catch (EngineMissingException ex)
        {
            Log.Error($"Missing engine for {target.Id}", ex);
            return new ConversionResult(false, "", "Missing engine", originalBytes, 0, sw.ElapsedMilliseconds, ex.Message, ex.WingetId);
        }
        catch (Exception ex)
        {
            Log.Error($"FAIL {target.Id} {name}", ex);
            return new ConversionResult(false, "", "Error", originalBytes, 0, sw.ElapsedMilliseconds, $"{name}: {ex.Message}");
        }
        finally
        {
            if (tmpPath is not null) { try { File.Delete(tmpPath); } catch { } }
        }
    }

    private async Task<string> DispatchAsync(
        string id,
        IReadOnlyList<string> files,
        string tmp,
        ConversionOptions o,
        Action<double?, string> report,
        CancellationToken ct)
    {
        var primary = files[0];
        switch (id)
        {
            case "mp3": case "wav": case "flac": case "gif": case "mp4-compressed":
                return await ConvertMediaAsync(primary, tmp, id, o, report, ct);

            case "png": case "jpg": case "webp":
                await Task.Run(() => ImageTools.Convert(primary, tmp, id, o), ct);
                return "SkiaSharp";
            case "ico":
                await Task.Run(() => ImageTools.ToIco(primary, tmp), ct);
                return "SkiaSharp (ico)";

            case "pdf":
                if (files.All(f => FormatRouter.DetectCategory(f) == FileCategory.Image))
                {
                    await Task.Run(() => ImageTools.ImagesToPdf(files, tmp), ct);
                    return "PdfSharpCore (images)";
                }
                report(null, "Converting to PDF");
                return await _pdfExporter.ConvertAsync(primary, tmp, ct);

            case "pdf-merge":    return await Task.Run(() => PdfTools.Merge(files, tmp), ct);
            case "pdf-extract":  return await Task.Run(() => PdfTools.ExtractPages(primary, tmp, o.PageRange), ct);
            case "pdf-split":    return await Task.Run(() => PdfTools.SplitEach(primary, tmp), ct);
            case "pdf-rotate":   return await Task.Run(() => PdfTools.Rotate(primary, tmp, o.RotateDegrees), ct);
            case "pdf-watermark":return await Task.Run(() => PdfTools.Watermark(primary, tmp, o.WatermarkText), ct);

            case "pdf-compress":
            {
                var gs = _engines.RequireGhostscript();
                report(null, "Compressing PDF");
                var preset = o.PdfCompression is "screen" or "ebook" or "printer" ? o.PdfCompression : "ebook";
                await RunToolAsync(gs, new[]
                {
                    "-sDEVICE=pdfwrite", "-dCompatibilityLevel=1.4", $"-dPDFSETTINGS=/{preset}",
                    "-dNOPAUSE", "-dQUIET", "-dBATCH", $"-sOutputFile={tmp}", primary
                }, ct);
                return $"Ghostscript (/{preset})";
            }

            case "pdf-text":
            {
                var mutool = _engines.RequireMutool();
                var fullInput = Path.GetFullPath(primary);
                if (!File.Exists(fullInput))
                    throw new FileNotFoundException($"Input file not found: {fullInput}", fullInput);
                report(null, "Extracting text");
                await RunToolAsync(mutool, new[]
                {
                    "draw", "-q", "-F", "text", "-o", tmp, fullInput
                }, ct);
                // Check if any actual text was extracted (not just page markers)
                var text = await File.ReadAllTextAsync(tmp, ct);
                var hasText = text.Split('\n').Any(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith("page ", StringComparison.OrdinalIgnoreCase));
                if (!hasText)
                {
                    try { File.Delete(tmp); } catch { }
                    throw new InvalidOperationException("No text found. This PDF looks scanned; OCR is not supported.");
                }
                // Ensure UTF-8 with BOM so Notepad shows Arabic correctly
                await File.WriteAllTextAsync(tmp, text, new System.Text.UTF8Encoding(true), ct);
                return "mutool (text)";
            }

            case "pdf-pages-png": case "pdf-pages-jpg":
                return await RasterizePdfAsync(primary, tmp, id == "pdf-pages-png", o, report, ct);

            case "docx-html":
                await File.WriteAllTextAsync(tmp, new Mammoth.DocumentConverter().ConvertToHtml(primary).Value, ct);
                return "Mammoth";
            case "docx-md":
            {
                var html = new Mammoth.DocumentConverter().ConvertToHtml(primary).Value;
                await File.WriteAllTextAsync(tmp, new ReverseMarkdown.Converter().Convert(html), ct);
                return "Mammoth + ReverseMarkdown";
            }

            default:
                throw new NotSupportedException($"Unsupported target format: {id}");
        }
    }

    // ---------------- ffmpeg ----------------
    private static readonly Regex DurationRx = new(@"Duration:\s*(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private static readonly Regex TimeRx = new(@"time=(\d+):(\d+):(\d+(?:\.\d+)?)", RegexOptions.Compiled);
    private static double Secs(Match m) =>
        int.Parse(m.Groups[1].Value) * 3600 + int.Parse(m.Groups[2].Value) * 60 +
        double.Parse(m.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);

    private async Task<string> ConvertMediaAsync(string input, string output, string id, ConversionOptions o, Action<double?, string> report, CancellationToken ct)
    {
        var ffmpeg = _engines.RequireFfmpeg();
        var args = new List<string> { "-y", "-hide_banner", "-i", input };
        switch (id)
        {
            case "mp3": args.AddRange(new[] { "-vn", "-c:a", "libmp3lame", "-b:a", $"{o.AudioBitrateKbps}k" }); break;
            case "wav": args.AddRange(new[] { "-vn", "-c:a", "pcm_s16le" }); break;
            case "flac": args.AddRange(new[] { "-vn", "-c:a", "flac" }); break;
            case "gif":
                args.AddRange(new[] { "-vf", "fps=12,scale=480:-1:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse" });
                break;
            case "mp4-compressed":
                args.AddRange(new[] { "-c:v", "libx264", "-crf", o.VideoCrf.ToString(), "-preset", "fast" });
                if (o.VideoMaxWidth is int w) args.AddRange(new[] { "-vf", $"scale='min({w},iw)':-2" });
                args.AddRange(new[] { "-c:a", "aac", "-b:a", "128k", "-movflags", "+faststart" });
                break;
        }
        args.Add(output);

        double? total = null;
        var res = await ProcessRunner.RunAsync(ffmpeg, args, ct, line =>
        {
            var d = DurationRx.Match(line);
            if (d.Success) total = Secs(d);
            var t = TimeRx.Match(line);
            if (t.Success && total is > 0) report(Math.Clamp(Secs(t) / total.Value, 0, 1), "Encoding");
        });
        if (res.ExitCode != 0) throw new InvalidOperationException($"ffmpeg exited with {res.ExitCode}:\n{res.Tail}");
        return $"FFmpeg ({id})";
    }

    // ---------------- MuPDF (mutool) ----------------
    private async Task<string> RasterizePdfAsync(string input, string outZip, bool png, ConversionOptions o, Action<double?, string> report, CancellationToken ct)
    {
        var mutool = _engines.RequireMutool();
        var fullInput = Path.GetFullPath(input);
        if (!File.Exists(fullInput))
            throw new FileNotFoundException($"Input file not found: {fullInput}", fullInput);

        var dpi = o.PdfDpi > 0 ? o.PdfDpi : 150;
        report(null, "Rendering pages");
        var tempDir = Path.Combine(Path.GetTempPath(), "dropshift-pages-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            await RunToolAsync(mutool, new[]
            {
                "draw", "-q", "-r", dpi.ToString(System.Globalization.CultureInfo.InvariantCulture),
                "-o", Path.Combine(tempDir, "page-%d.png"), fullInput
            }, ct);

            if (!png)
            {
                report(null, "Converting pages to JPG");
                foreach (var pngFile in Directory.EnumerateFiles(tempDir, "page-*.png"))
                {
                    ct.ThrowIfCancellationRequested();
                    var jpgFile = Path.ChangeExtension(pngFile, ".jpg");
                    ImageTools.Convert(pngFile, jpgFile, "jpg", o);
                    File.Delete(pngFile);
                }
            }

            if (File.Exists(outZip)) File.Delete(outZip);
            ZipFile.CreateFromDirectory(tempDir, outZip);
            return png ? $"mutool ({dpi} DPI)" : $"mutool + SkiaSharp ({dpi} DPI)";
        }
        finally { try { Directory.Delete(tempDir, true); } catch { } }
    }

    // ---------------- PDF to Markdown (PyMuPDF4LLM, detect-only) ----------------
    private async Task<ConversionResult> RunPdfMdAsync(
        string input, long originalBytes, ConversionOptions o, UserPreferences prefs,
        Action<double?, string> report, Stopwatch sw, CancellationToken ct)
    {
        var python = _engines.RequirePdfMdPython();
        var fullInput = Path.GetFullPath(input);
        if (!File.Exists(fullInput))
            throw new FileNotFoundException($"Input file not found: {fullInput}", fullInput);

        var sourceDir = Path.GetDirectoryName(fullInput) ?? Environment.CurrentDirectory;
        var baseOutDir = prefs.OutputLocation switch
        {
            OutputLocationMode.ConvertedSubfolder => Path.Combine(sourceDir, "converted"),
            OutputLocationMode.CustomFolder when !string.IsNullOrWhiteSpace(prefs.CustomOutputFolder) => prefs.CustomOutputFolder,
            _ => sourceDir
        };
        Directory.CreateDirectory(baseOutDir);

        var stem = Path.GetFileNameWithoutExtension(fullInput);
        var suffix = string.IsNullOrEmpty(o.OutputSuffix) ? "_for_ai" : o.OutputSuffix;
        var targetDir = Path.Combine(baseOutDir, stem + suffix);

        if (Directory.Exists(targetDir))
        {
            if (o.ConflictPolicy == ConflictPolicy.Skip)
                return new ConversionResult(true, targetDir, "Skipped (already exists)", originalBytes, 0, sw.ElapsedMilliseconds);
            if (o.ConflictPolicy == ConflictPolicy.Rename)
            {
                int i = 1;
                string candidate;
                do { candidate = Path.Combine(baseOutDir, $"{stem}{suffix} ({i++})"); }
                while (Directory.Exists(candidate));
                targetDir = candidate;
            }
        }

        var workDir = Path.Combine(Path.GetTempPath(), "dropshift-pdfmd-" + Guid.NewGuid().ToString("N"));
        var outTmpDir = Path.Combine(workDir, "out");
        Directory.CreateDirectory(outTmpDir);
        var scriptPath = Path.Combine(workDir, "pdf_to_md.py");

        var inputExt = Path.GetExtension(fullInput).TrimStart('.').ToLowerInvariant();
        var isPresentation = inputExt is "ppt" or "pptx";
        string pdfInput = fullInput;
        string? officeEngine = null;
        string? warningMessage = null;

        try
        {
            if (isPresentation)
            {
                report(null, "Converting presentation to temporary PDF");
                var tempPdfPath = Path.Combine(workDir, stem + ".pdf");
                officeEngine = await new PdfExporter(_engines).ConvertAsync(fullInput, tempPdfPath, ct);
                pdfInput = tempPdfPath;
                if (officeEngine.Contains("LibreOffice", StringComparison.OrdinalIgnoreCase))
                    warningMessage = "equations may be missing, check them against the original slides.";
            }

            using (var resStream = typeof(ConversionEngine).Assembly.GetManifestResourceStream("DropShift.Core.Assets.pdf_to_md.py")
                ?? throw new InvalidOperationException("Embedded pdf_to_md.py resource not found."))
            using (var fs = File.Create(scriptPath))
                await resStream.CopyToAsync(fs, ct);

            var dpi = o.PdfDpi > 0 ? o.PdfDpi : 150;
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);

            var imageCount = 0;
            string? lastError = null;
            string? formulaPagesInfo = null;
            var argsList = new List<string>
            {
                scriptPath, pdfInput, outTmpDir,
                "--dpi", dpi.ToString(System.Globalization.CultureInfo.InvariantCulture)
            };
            if (prefs.PdfMdCombineDiagrams)
                argsList.Add("--combine-pdf");
            if (warningMessage is not null)
                argsList.Add("--libreoffice-note");
            var args = argsList;

            ProcessResult res;
            try
            {
                res = await ProcessRunner.RunAsync(python, args, linkedCts.Token, line =>
                {
                    if (line.StartsWith("PROGRESS:", StringComparison.Ordinal))
                        report(null, line["PROGRESS:".Length..].Trim());
                    else if (line.StartsWith("ERROR:", StringComparison.Ordinal))
                        lastError = line["ERROR:".Length..].Trim();
                    else if (line.StartsWith("RESULT:", StringComparison.Ordinal))
                    {
                        try
                        {
                            using var doc = System.Text.Json.JsonDocument.Parse(line["RESULT:".Length..]);
                            if (doc.RootElement.TryGetProperty("images", out var imgEl))
                                imageCount = imgEl.GetInt32();
                            if (doc.RootElement.TryGetProperty("formula_pages", out var fpEl))
                                formulaPagesInfo = fpEl.GetRawText();
                        }
                        catch { }
                    }
                });
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new TimeoutException("PDF to Markdown conversion timed out after 5 minutes.");
            }

            if (res.ExitCode != 0)
                throw new InvalidOperationException(lastError ?? $"pdf_to_md.py exited with {res.ExitCode}:\n{res.Tail}");

            Directory.CreateDirectory(targetDir);
            long totalBytes = 0;
            foreach (var srcFile in Directory.EnumerateFiles(outTmpDir))
            {
                var dstFile = Path.Combine(targetDir, Path.GetFileName(srcFile));
                if (File.Exists(dstFile) && o.ConflictPolicy == ConflictPolicy.Skip) continue;
                File.Move(srcFile, dstFile, overwrite: true);
                totalBytes += new FileInfo(dstFile).Length;
            }

            var engineUsed = officeEngine is null
                ? $"PyMuPDF4LLM ({dpi} DPI)"
                : $"{officeEngine} → PyMuPDF4LLM ({dpi} DPI)";
            Log.Info($"OK  pdf-md  {Path.GetFileName(fullInput)}  ->  {targetDir}  [{engineUsed}, {imageCount} images, formula_pages={formulaPagesInfo ?? "[]"}] {sw.ElapsedMilliseconds} ms");
            return new ConversionResult(true, targetDir, engineUsed, originalBytes, totalBytes, sw.ElapsedMilliseconds, ImageCount: imageCount, WarningMessage: warningMessage);
        }
        finally
        {
            try { if (Directory.Exists(workDir)) Directory.Delete(workDir, true); } catch { }
        }
    }

    private static async Task RunToolAsync(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        var res = await ProcessRunner.RunAsync(exe, args, ct);
        if (res.ExitCode != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} exited with {res.ExitCode}:\n{res.Tail}");
    }

    private static ConversionResult Failure(string message) =>
        new(false, "", "Error", 0, 0, 0, message);
}
