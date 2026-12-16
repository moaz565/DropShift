using Markdig;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace DropShift.Core.Services;

/// <summary>
/// Office / Markdown / HTML / text to PDF.
/// Order: Microsoft Office (COM) -> LibreOffice -> headless Edge/Chrome (docx via Mammoth, md via Markdig, html, txt).
/// </summary>
public sealed class PdfExporter
{
    private readonly EngineManager _engines;
    public PdfExporter(EngineManager engines) => _engines = engines;

    private sealed record OfficeApp(string ProgId, string Name, string ProcessName);

    private static OfficeApp? OfficeAppFor(string ext) => ext switch
    {
        "doc" or "docx" or "rtf" or "odt" => new("Word.Application", "Word", "WINWORD"),
        "ppt" or "pptx" or "odp" => new("PowerPoint.Application", "PowerPoint", "POWERPNT"),
        "xls" or "xlsx" => new("Excel.Application", "Excel", "EXCEL"),
        _ => null
    };

    public async Task<string> ConvertAsync(string input, string outPdf, CancellationToken ct)
    {
        var ext = Path.GetExtension(input).TrimStart('.').ToLowerInvariant();
        bool isMarkup = ext is "md" or "html" or "htm" or "txt";
        var problems = new List<string>();

        if (!isMarkup)
        {
            var app = OfficeAppFor(ext);
            if (app is not null && EngineManager.IsComInstalled(app.ProgId))
            {
                try
                {
                    await Task.Run(() => ExportWithOffice(app, input, outPdf), ct);
                    return $"Microsoft {app.Name} (COM)";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Error("Office COM export failed, trying next engine", ex);
                    problems.Add(ex.Message);
                    TryDelete(outPdf);
                }
            }

            var soffice = _engines.ResolveLibreOffice();
            if (soffice is not null)
            {
                try
                {
                    await ExportWithLibreOfficeAsync(soffice, input, outPdf, ct);
                    return "LibreOffice (headless)";
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Error("LibreOffice export failed, trying next engine", ex);
                    problems.Add(ex.Message);
                    TryDelete(outPdf);
                }
            }
        }

        if (isMarkup || ext == "docx")
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "dropshift-html-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var htmlPath = BuildHtmlFile(input, ext, tempDir);
                await PrintHtmlToPdfAsync(htmlPath, outPdf, ct);
                return ext == "docx" ? "Mammoth + Edge (basic layout)" : "Edge/Chrome headless";
            }
            finally { try { Directory.Delete(tempDir, true); } catch { } }
        }

        if (problems.Count > 0) throw new InvalidOperationException(string.Join(" | ", problems));
        throw new EngineMissingException("libreoffice", "LibreOffice (or Microsoft Office)", "TheDocumentFoundation.LibreOffice");
    }

    // ---------- Microsoft Office via late-bound COM (must run on an STA thread) ----------
    private static void ExportWithOffice(OfficeApp app, string input, string outPdf)
    {
        Exception? error = null;
        var t = new Thread(() => { try { ExportSta(app, input, outPdf); } catch (Exception ex) { error = ex; } });
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        t.Join();
        if (error is not null) throw new InvalidOperationException($"{app.Name} export failed: {error.Message}", error);
        if (!File.Exists(outPdf)) throw new InvalidOperationException($"{app.Name} did not produce a PDF.");
    }

    private static void ExportSta(OfficeApp app, string input, string outPdf)
    {
        bool wasRunning = Process.GetProcessesByName(app.ProcessName).Length > 0; // never Quit() a session the user is using
        dynamic? application = null;
        dynamic? doc = null;
        try
        {
            application = Activator.CreateInstance(Type.GetTypeFromProgID(app.ProgId)!);
            switch (app.Name)
            {
                case "Word":
                    application!.Visible = false;
                    application.DisplayAlerts = 0;
                    doc = application.Documents.Open(input, ReadOnly: true, AddToRecentFiles: false, Visible: false);
                    doc.ExportAsFixedFormat(outPdf, 17); // wdExportFormatPDF
                    doc.Close(false);
                    break;
                case "PowerPoint":
                    doc = application!.Presentations.Open(input, ReadOnly: -1, Untitled: 0, WithWindow: 0);
                    doc.SaveAs(outPdf, 32); // ppSaveAsPDF
                    doc.Close();
                    break;
                case "Excel":
                    application!.Visible = false;
                    application.DisplayAlerts = false;
                    doc = application.Workbooks.Open(input, ReadOnly: true);
                    doc.ExportAsFixedFormat(0, outPdf); // xlTypePDF
                    doc.Close(false);
                    break;
            }
            doc = null;
        }
        finally
        {
            try { if (doc is not null) doc.Close(false); } catch { }
            try { if (application is not null && !wasRunning) application.Quit(); } catch { }
            doc = null; application = null;
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    // ---------- LibreOffice ----------
    private static async Task ExportWithLibreOfficeAsync(string soffice, string input, string outPdf, CancellationToken ct)
    {
        // LibreOffice always names the file <input stem>.pdf, so convert into a temp dir and move the result.
        // Use a per-invocation profile dir so concurrent conversions never collide on the profile lockfile.
        var tempDir = Path.Combine(Path.GetTempPath(), "dropshift-lo-" + Guid.NewGuid().ToString("N"));
        var profileDir = Path.Combine(tempDir, "profile");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(profileDir);
        try
        {
            var res = await ProcessRunner.RunAsync(soffice, new[]
            {
                "-env:UserInstallation=" + new Uri(profileDir).AbsoluteUri,
                "--headless", "--norestore", "--convert-to", "pdf", "--outdir", tempDir, input
            }, ct);
            var produced = Path.Combine(tempDir, Path.GetFileNameWithoutExtension(input) + ".pdf");
            if (res.ExitCode != 0 || !File.Exists(produced))
                throw new InvalidOperationException($"LibreOffice failed (exit {res.ExitCode}). {res.Tail}");
            File.Move(produced, outPdf, overwrite: true);
        }
        finally { try { Directory.Delete(tempDir, true); } catch { } }
    }

    // ---------- Headless Edge / Chrome ----------
    private async Task PrintHtmlToPdfAsync(string htmlPath, string outPdf, CancellationToken ct)
    {
        var browser = _engines.ResolveBrowser()
            ?? throw new EngineMissingException("browser", "Microsoft Edge or Chrome", "Microsoft.Edge");
        var profile = Path.Combine(Path.GetTempPath(), "dropshift-browser-" + Guid.NewGuid().ToString("N"));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var res = await ProcessRunner.RunAsync(browser, new[]
            {
                "--headless=new", "--disable-gpu", "--no-first-run", "--no-pdf-header-footer",
                "--user-data-dir=" + profile,
                "--print-to-pdf=" + outPdf,
                new Uri(htmlPath).AbsoluteUri
            }, cts.Token);
            for (int i = 0; i < 50 && !File.Exists(outPdf); i++) await Task.Delay(100, cts.Token);
            if (!File.Exists(outPdf)) throw new InvalidOperationException("The browser did not produce a PDF. " + res.Tail);
        }
        finally { try { Directory.Delete(profile, true); } catch { } }
    }

    private const string Css =
        "body{font-family:'Segoe UI',Arial,sans-serif;font-size:11pt;line-height:1.5;max-width:800px;margin:0 auto;padding:24px}" +
        "table{border-collapse:collapse}td,th{border:1px solid #bbb;padding:4px 8px}img{max-width:100%}" +
        "pre,code{font-family:Consolas,monospace;white-space:pre-wrap}";

    private static string BuildHtmlFile(string input, string ext, string tempDir)
    {
        if (ext is "html" or "htm") return input; // print in place so relative images keep working

        string body = ext switch
        {
            "docx" => new Mammoth.DocumentConverter().ConvertToHtml(input).Value,
            "md" => Markdig.Markdown.ToHtml(File.ReadAllText(input), new Markdig.MarkdownPipelineBuilder().UseAdvancedExtensions().Build()),
            _ => "<pre>" + System.Net.WebUtility.HtmlEncode(File.ReadAllText(input)) + "</pre>"
        };
        body = AutoDir(body);
        var html = $"<!doctype html><html><head><meta charset=\"utf-8\"><style>{Css}</style></head><body>{body}</body></html>";
        var path = Path.Combine(tempDir, "doc.html");
        File.WriteAllText(path, html, new UTF8Encoding(false));
        return path;
    }

    /// <summary>dir="auto" per block so right-to-left (Arabic/Hebrew) paragraphs align correctly next to English ones.</summary>
    internal static string AutoDir(string html) =>
        Regex.Replace(html, @"<(p|li|h[1-6]|td|th|blockquote|pre)(?=[\s>])(?![^>]*\bdir=)", "<$1 dir=\"auto\"");

    private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
}
