using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using DropShift.Core.Services;
using PdfSharpCore.Drawing;
using PdfSharpCore.Fonts;
using PdfSharpCore.Pdf;
using PdfSharpCore.Utils;
using SkiaSharp;

// Generates the small deterministic test fixtures documented in tests/fixtures/README.md.
// Usage: DropShift.FixtureGen <outputRoot>
// Media fixtures (mp4/mp3/wav/gif) are only produced when ffmpeg is installed;
// word-export.pdf is only produced when LibreOffice (or Word) is installed. Everything is tiny and deterministic.

GlobalFontSettings.FontResolver ??= new FontResolver();

var root = args.Length > 0 ? Path.GetFullPath(args[0]) : Path.Combine(Directory.GetCurrentDirectory(), "output");
var notes = new List<(string Path, string Note)>();

void Note(string rel, string note) => notes.Add((rel, note));

var imgDir = Path.Combine(root, "img"); Directory.CreateDirectory(imgDir);
WriteTransparentPng(imgDir); Note(@"img\transparent.png", "64x48 PNG, half transparent checkerboard");
WritePhoto(imgDir); Note(@"img\photo.jpg", "60x30 JPG, no EXIF"); Note(@"img\photo-exif-rotated.jpg", "60x30 JPG, EXIF orientation=6 (RightTop)");
WriteWebp(imgDir); Note(@"img\webp.webp", "96x64 WebP");
var noise = WriteNoise(imgDir); Note(@"img\noise-large.png", "2000x1500 seeded-noise PNG (~12 MP), 'scanned-like' input");

var pdfDir = Path.Combine(root, "pdf"); Directory.CreateDirectory(pdfDir);
WriteSimplePdf(pdfDir); Note(@"pdf\simple-3pages.pdf", "PdfSharpCore-generated, 3 pages of text");
WriteEncryptedPdf(pdfDir); Note(@"pdf\encrypted.pdf", "user password 'secret123' (expected: clear failure message)");
WriteScannedLikePdf(pdfDir, noise); Note(@"pdf\scanned-like-large.pdf", "noise image -> A4 PDF, image-based (large)");
await WriteBrowserPdfAsync(pdfDir); Note(@"pdf\printed-from-browser.pdf", "Edge headless print of HTML (table + Arabic), real-browser PDF");
TryWordExport(pdfDir);

var offDir = Path.Combine(root, "office"); Directory.CreateDirectory(offDir);
WriteDocxTableImage(offDir); Note(@"office\table-image.docx", "minimal OOXML: 2x2 table + embedded PNG");
WriteDocxArabic(offDir); Note(@"office\arabic.docx", "minimal OOXML: Arabic RTL + mixed English paragraph");
WritePptx(offDir); Note(@"office\presentation.pptx", "minimal OOXML: 1 slide, title text");
WriteXlsx(offDir); Note(@"office\spreadsheet.xlsx", "minimal OOXML: 1 sheet, 3 rows, numbers + text");

var mkDir = Path.Combine(root, "markup"); Directory.CreateDirectory(mkDir);
WriteMarkup(mkDir); Note(@"markup\table.md", "markdown with table, list, blockquote"); Note(@"markup\with-image.html", "HTML with <img> (relative), table, Arabic"); Note(@"markup\plain.txt", "plain UTF-8 text");

WriteNames(root);

await WriteMediaAsync(root);

Console.WriteLine("Fixtures written to: " + root);
foreach (var (p, n) in notes) Console.WriteLine("  " + p + "  -- " + n);
return 0;

// ---------------------------------------------------------------- images

static void SaveBmp(SKBitmap bmp, SKEncodedImageFormat fmt, int q, string path)
{
    using var img = SKImage.FromBitmap(bmp);
    using var data = img.Encode(fmt, q) ?? throw new InvalidOperationException("encode failed: " + path);
    using var fs = File.Create(path);
    data.SaveTo(fs);
}

static void WriteTransparentPng(string dir)
{
    using var bmp = new SKBitmap(64, 48, SKColorType.Bgra8888, SKAlphaType.Premul);
    using var canvas = new SKCanvas(bmp);
    canvas.Clear(SKColors.Transparent);
    using var paint = new SKPaint { IsAntialias = false };
    for (int y = 0; y < 48; y += 8)
        for (int x = 0; x < 64; x += 8)
        {
            paint.Color = ((x / 8 + y / 8) % 2 == 0) ? new SKColor(220, 40, 40, 255) : new SKColor(40, 40, 220, 128);
            canvas.DrawRect(x, y, 8, 8, paint);
        }
    SaveBmp(bmp, SKEncodedImageFormat.Png, 100, Path.Combine(dir, "transparent.png"));
}

static void WritePhoto(string dir)
{
    using var bmp = new SKBitmap(60, 30, SKColorType.Bgra8888, SKAlphaType.Opaque);
    using (var canvas = new SKCanvas(bmp))
    {
        canvas.Clear(SKColors.White);
        using var left = new SKPaint { Color = new SKColor(200, 30, 30) };
        using var right = new SKPaint { Color = new SKColor(30, 30, 200) };
        canvas.DrawRect(0, 0, 30, 30, left);
        canvas.DrawRect(30, 0, 30, 30, right);
    }
    SaveBmp(bmp, SKEncodedImageFormat.Jpeg, 92, Path.Combine(dir, "photo.jpg"));
    using (var img = SKImage.FromBitmap(bmp))
    using (var data = img.Encode(SKEncodedImageFormat.Jpeg, 92))
    {
        var withExif = InjectExifOrientation(data.ToArray(), 6);
        File.WriteAllBytes(Path.Combine(dir, "photo-exif-rotated.jpg"), withExif);
        using var skd = SKData.CreateCopy(withExif);
        using var codec = SKCodec.Create(skd) ?? throw new InvalidOperationException("EXIF jpeg not decodable");
        if (codec.EncodedOrigin != SKEncodedOrigin.RightTop)
            throw new InvalidOperationException("EXIF injection failed, origin=" + codec.EncodedOrigin);
    }
}

static byte[] InjectExifOrientation(byte[] jpeg, int orientation)
{
    if (jpeg.Length < 4 || jpeg[0] != 0xFF || jpeg[1] != 0xD8) throw new InvalidOperationException("not a jpeg");
    var tiff = new byte[]
    {
        (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0,       // Exif\0\0
        0x49, 0x49, 0x2A, 0x00,                                 // II*\0 little-endian
        0x08, 0x00, 0x00, 0x00,                                 // IFD0 offset
        0x01, 0x00,                                             // 1 entry
        0x12, 0x01,                                             // tag 0x0112 Orientation
        0x03, 0x00,                                             // type SHORT
        0x01, 0x00, 0x00, 0x00,                                 // count 1
        (byte)orientation, 0x00, 0x00, 0x00,                    // value
        0x00, 0x00, 0x00, 0x00                                  // next IFD
    };
    var app1 = new byte[4 + tiff.Length];
    app1[0] = 0xFF; app1[1] = 0xE1;
    app1[2] = (byte)((tiff.Length + 2) >> 8); app1[3] = (byte)(tiff.Length + 2);
    Array.Copy(tiff, 0, app1, 4, tiff.Length);
    var result = new byte[jpeg.Length + app1.Length];
    result[0] = 0xFF; result[1] = 0xD8;
    Array.Copy(app1, 0, result, 2, app1.Length);
    Array.Copy(jpeg, 2, result, 2 + app1.Length, jpeg.Length - 2);
    return result;
}

static void WriteWebp(string dir)
{
    using var bmp = new SKBitmap(96, 64, SKColorType.Bgra8888, SKAlphaType.Opaque);
    using (var canvas = new SKCanvas(bmp))
    {
        using var p = new SKPaint();
        for (int x = 0; x < 96; x += 8)
        {
            p.Color = new SKColor((byte)(x * 2 % 255), 90, 180);
            canvas.DrawRect(x, 0, 8, 64, p);
        }
    }
    SaveBmp(bmp, SKEncodedImageFormat.Webp, 85, Path.Combine(dir, "webp.webp"));
}

static string WriteNoise(string dir)
{
    const int w = 2000, h = 1500;
    using var bmp = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
    var rng = new Random(12345);
    var pixels = new int[w * h];
    for (int i = 0; i < pixels.Length; i++)
        pixels[i] = unchecked((int)((uint)rng.Next() | 0xFF000000u));
    Marshal.Copy(pixels, 0, bmp.GetPixels(), pixels.Length);
    var path = Path.Combine(dir, "noise-large.png");
    SaveBmp(bmp, SKEncodedImageFormat.Png, 100, path);
    return path;
}

// ---------------------------------------------------------------- pdfs

static void WriteSimplePdf(string dir)
{
    using var doc = new PdfDocument();
    var font = new XFont("Arial", 14);
    for (int p = 1; p <= 3; p++)
    {
        var page = doc.AddPage();
        using var gfx = XGraphics.FromPdfPage(page);
        gfx.DrawString($"Simple fixture page {p} of 3", font, XBrushes.Black, new XRect(40, 40, 400, 30), XStringFormats.TopLeft);
        gfx.DrawLine(XPens.DarkBlue, 40, 70, 200, 70);
    }
    doc.Save(Path.Combine(dir, "simple-3pages.pdf"));
}

static void WriteEncryptedPdf(string dir)
{
    using var doc = new PdfDocument();
    var page = doc.AddPage();
    using var gfx = XGraphics.FromPdfPage(page);
    gfx.DrawString("Encrypted fixture (password: secret123)", new XFont("Arial", 12), XBrushes.Black, new XRect(40, 40, 400, 30), XStringFormats.TopLeft);
    doc.SecuritySettings.UserPassword = "secret123";
    doc.Save(Path.Combine(dir, "encrypted.pdf"));
}

static void WriteScannedLikePdf(string dir, string noisePng)
    => ImageTools.ImagesToPdf(new[] { noisePng }, Path.Combine(dir, "scanned-like-large.pdf"));

static async Task WriteBrowserPdfAsync(string dir)
{
    var edge = new EngineManager().ResolveBrowser() ?? throw new InvalidOperationException("Edge/Chrome not found");
    var tmp = Path.Combine(Path.GetTempPath(), "dropshift-fixture-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(tmp);
    try
    {
        var html = Path.Combine(tmp, "page.html");
        File.WriteAllText(html, "<!doctype html><html><head><meta charset=\"utf-8\"></head><body>" +
            "<h1>Printed from Edge</h1>" +
            "<table border=\"1\"><tr><td>A</td><td>B</td></tr><tr><td>1</td><td>2</td></tr></table>" +
            "<p dir=\"auto\">نص عربي تجريبي داخل مستند HTML</p></body></html>", new UTF8Encoding(false));
        var outPdf = Path.Combine(dir, "printed-from-browser.pdf");
        var res = await ProcessRunner.RunAsync(edge, new[]
        {
            "--headless=new", "--disable-gpu", "--no-first-run", "--no-pdf-header-footer",
            "--user-data-dir=" + Path.Combine(tmp, "profile"),
            "--print-to-pdf=" + outPdf,
            new Uri(html).AbsoluteUri
        });
        for (int i = 0; i < 50 && !File.Exists(outPdf); i++) await Task.Delay(100);
        if (!File.Exists(outPdf)) throw new InvalidOperationException("Edge did not produce a PDF. " + res.Tail);
    }
    finally { try { Directory.Delete(tmp, true); } catch { } }
}

static void TryWordExport(string dir)
{
    var lo = new EngineManager().ResolveLibreOffice();
    if (lo is null)
    {
        Console.WriteLine("NOTE: pdf\\word-export.pdf SKIPPED (no LibreOffice/Word yet; generate in M4).");
        return;
    }
    // Reuse table-image.docx as the source once an Office engine exists.
    Console.WriteLine("NOTE: word-export.pdf generation via LibreOffice is wired in M4.");
}

// ---------------------------------------------------------------- office (minimal OOXML)

static void ZipEntry(ZipArchive zip, string name, string content)
{
    var e = zip.CreateEntry(name, CompressionLevel.Optimal);
    using var s = e.Open();
    var bytes = new UTF8Encoding(false).GetBytes(content);
    s.Write(bytes, 0, bytes.Length);
}

static void ZipEntryBytes(ZipArchive zip, string name, byte[] content)
{
    var e = zip.CreateEntry(name, CompressionLevel.Optimal);
    using var s = e.Open();
    s.Write(content, 0, content.Length);
}

static string ContentTypesXml() =>
    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
    "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
    "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
    "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
    "<Default Extension=\"png\" ContentType=\"image/png\"/>" +
    "{0}</Types>";

static string DocRel() =>
    "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
    "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
    "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"{0}\"/>" +
    "</Relationships>";

static void WriteDocxTableImage(string dir)
{
    var path = Path.Combine(dir, "table-image.docx");
    using var fs = File.Create(path);
    using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
    ZipEntry(zip, "[Content_Types].xml", string.Format(ContentTypesXml(),
        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"));
    ZipEntry(zip, "_rels/.rels", string.Format(DocRel(), "word/document.xml"));
    ZipEntry(zip, "word/_rels/document.xml.rels",
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rIdImg1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/image\" Target=\"media/image1.png\"/>" +
        "</Relationships>");
    ZipEntry(zip, "word/document.xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\" " +
        "xmlns:wp=\"http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing\" " +
        "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:pic=\"http://schemas.openxmlformats.org/drawingml/2006/picture\"><w:body>" +
        "<w:p><w:r><w:t>Fixture document</w:t></w:r></w:p>" +
        "<w:tbl><w:tr><w:tc><w:p><w:r><w:t>Cell A1</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Cell B1</w:t></w:r></w:p></w:tc></w:tr>" +
        "<w:tr><w:tc><w:p><w:r><w:t>Cell A2</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>Cell B2</w:t></w:r></w:p></w:tc></w:tr></w:tbl>" +
        "<w:p><w:r><w:drawing><wp:inline distT=\"0\" distB=\"0\" distL=\"0\" distR=\"0\">" +
        "<wp:extent cx=\"914400\" cy=\"685800\"/><wp:docPr id=\"1\" name=\"Picture 1\"/>" +
        "<a:graphic><a:graphicData uri=\"http://schemas.openxmlformats.org/drawingml/2006/picture\">" +
        "<pic:pic><pic:nvPicPr><pic:cNvPr id=\"0\" name=\"image1.png\"/><pic:cNvPicPr/></pic:nvPicPr>" +
        "<pic:blipFill><a:blip r:embed=\"rIdImg1\"/><a:stretch><a:fillRect/></a:stretch></pic:blipFill>" +
        "<pic:spPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"914400\" cy=\"685800\"/></a:xfrm>" +
        "<a:prstGeom prst=\"rect\"><a:avLst/></a:prstGeom></pic:spPr></pic:pic>" +
        "</a:graphicData></a:graphic></wp:inline></w:drawing></w:r></w:p>" +
        "</w:body></w:document>");
    using var bmp = new SKBitmap(160, 120, SKColorType.Bgra8888, SKAlphaType.Opaque);
    using (var canvas = new SKCanvas(bmp)) { canvas.Clear(new SKColor(60, 120, 200)); }
    using (var img = SKImage.FromBitmap(bmp))
    using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
        ZipEntryBytes(zip, "word/media/image1.png", data.ToArray());
}

static void WriteDocxArabic(string dir)
{
    var path = Path.Combine(dir, "arabic.docx");
    using var fs = File.Create(path);
    using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
    ZipEntry(zip, "[Content_Types].xml", string.Format(ContentTypesXml(),
        "<Override PartName=\"/word/document.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml\"/>"));
    ZipEntry(zip, "_rels/.rels", string.Format(DocRel(), "word/document.xml"));
    ZipEntry(zip, "word/document.xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body>" +
        "<w:p><w:pPr><w:bidi/></w:pPr><w:r><w:t>مرحبا بالعالم، هذا مستند اختبار باللغة العربية.</w:t></w:r></w:p>" +
        "<w:p><w:r><w:t>Mixed English and عربي text in one line.</w:t></w:r></w:p>" +
        "</w:body></w:document>");
}

static void WritePptx(string dir)
{
    var path = Path.Combine(dir, "presentation.pptx");
    using var fs = File.Create(path);
    using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
    ZipEntry(zip, "[Content_Types].xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/ppt/presentation.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml\"/>" +
        "<Override PartName=\"/ppt/slides/slide1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.presentationml.slide+xml\"/>" +
        "</Types>");
    ZipEntry(zip, "_rels/.rels", string.Format(DocRel(), "ppt/presentation.xml"));
    ZipEntry(zip, "ppt/_rels/presentation.xml.rels",
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide\" Target=\"slides/slide1.xml\"/>" +
        "</Relationships>");
    ZipEntry(zip, "ppt/presentation.xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<p:presentation xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" " +
        "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
        "<p:sldIdLst><p:sldId id=\"256\" r:id=\"rId1\"/></p:sldIdLst>" +
        "<p:sldSz cx=\"9144000\" cy=\"6858000\"/></p:presentation>");
    ZipEntry(zip, "ppt/slides/slide1.xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<p:sld xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" " +
        "xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><p:cSld><p:spTree>" +
        "<p:nvGrpSpPr><p:cNvPr id=\"1\" name=\"\"/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr>" +
        "<p:grpSpPr><a:xfrm><a:off x=\"0\" y=\"0\"/><a:ext cx=\"0\" cy=\"0\"/><a:chOff x=\"0\" y=\"0\"/><a:chExt cx=\"0\" cy=\"0\"/></a:xfrm></p:grpSpPr>" +
        "<p:sp><p:nvSpPr><p:cNvPr id=\"2\" name=\"Title\"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr>" +
        "<p:spPr><a:xfrm><a:off x=\"914400\" y=\"914400\"/><a:ext cx=\"7315200\" cy=\"914400\"/></a:xfrm></p:spPr>" +
        "<p:txBody><a:bodyPr/><a:p><a:r><a:t>Fixture presentation</a:t></a:r></a:p></p:txBody></p:sp>" +
        "</p:spTree></p:cSld></p:sld>");
}

static void WriteXlsx(string dir)
{
    var path = Path.Combine(dir, "spreadsheet.xlsx");
    using var fs = File.Create(path);
    using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
    ZipEntry(zip, "[Content_Types].xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">" +
        "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
        "<Default Extension=\"xml\" ContentType=\"application/xml\"/>" +
        "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>" +
        "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>" +
        "</Types>");
    ZipEntry(zip, "_rels/.rels", string.Format(DocRel(), "xl/workbook.xml"));
    ZipEntry(zip, "xl/_rels/workbook.xml.rels",
        "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">" +
        "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/>" +
        "</Relationships>");
    ZipEntry(zip, "xl/workbook.xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" " +
        "xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">" +
        "<sheets><sheet name=\"Sheet1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
    ZipEntry(zip, "xl/worksheets/sheet1.xml",
        "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" +
        "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>" +
        "<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>Name</t></is></c><c r=\"B1\" t=\"inlineStr\"><is><t>Value</t></is></c></row>" +
        "<row r=\"2\"><c r=\"A2\" t=\"inlineStr\"><is><t>Alpha</t></is></c><c r=\"B2\"><v>42</v></c></row>" +
        "<row r=\"3\"><c r=\"A3\" t=\"inlineStr\"><is><t>Beta</t></is></c><c r=\"B3\"><v>3.14</v></c></row>" +
        "</sheetData></worksheet>");
}

// ---------------------------------------------------------------- markup / names / media

static void WriteMarkup(string dir)
{
    File.WriteAllText(Path.Combine(dir, "table.md"),
        "# Fixture heading\n\nA paragraph with **bold** and *italic*.\n\n" +
        "| Name | Qty | Price |\n|------|-----|-------|\n| Apple | 3 | 1.50 |\n| Orange | 5 | 2.00 |\n\n" +
        "- one\n- two\n\n> A quote block.\n",
        new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(dir, "with-image.html"),
        "<!doctype html><html><head><meta charset=\"utf-8\"></head><body>" +
        "<h1>HTML fixture</h1><img src=\"image-sibling.png\" width=\"160\" alt=\"sibling\"/>" +
        "<table border=\"1\"><tr><td>X</td><td>Y</td></tr></table>" +
        "<p dir=\"auto\">نص عربي مع English mixed.</p></body></html>",
        new UTF8Encoding(false));
    using (var bmp = new SKBitmap(80, 60, SKColorType.Bgra8888, SKAlphaType.Opaque))
    {
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(230, 180, 60));
        SaveBmp(bmp, SKEncodedImageFormat.Png, 100, Path.Combine(dir, "image-sibling.png"));
    }
    File.WriteAllText(Path.Combine(dir, "plain.txt"), "Line one.\nLine two.\nLine three.\n", new UTF8Encoding(false));
}

static void WriteNames(string root)
{
    var dir = Path.Combine(root, "names"); Directory.CreateDirectory(dir);
    File.WriteAllText(Path.Combine(dir, "spaces & ampersand (paren) [bracket] 'quote'.txt"), "torture 1", new UTF8Encoding(false));
    File.WriteAllText(Path.Combine(dir, "ملف عربي.txt"), "torture 2", new UTF8Encoding(false));
    var longName = new string('n', 120) + ".txt";
    File.WriteAllText(Path.Combine(dir, longName), "torture 3", new UTF8Encoding(false));
    Directory.CreateDirectory(Path.Combine(dir, "sub1"));
    Directory.CreateDirectory(Path.Combine(dir, "sub2"));
    File.WriteAllText(Path.Combine(dir, "sub1", "same.png"), "x", new UTF8Encoding(false)); // placeholder text (not a real image; tests use real files)
    File.WriteAllText(Path.Combine(dir, "sub2", "same.txt"), "y", new UTF8Encoding(false));
}

static async Task WriteMediaAsync(string root)
{
    var ff = new EngineManager().ResolveFfmpeg();
    if (ff is null)
    {
        Console.WriteLine("NOTE: media fixtures SKIPPED (ffmpeg not found; generate in M4 after winget install).");
        return;
    }
    var dir = Path.Combine(root, "media"); Directory.CreateDirectory(dir);
    async Task Run(string name, string[] args)
    {
        var res = await ProcessRunner.RunAsync(ff, args);
        if (res.ExitCode != 0) throw new InvalidOperationException("ffmpeg failed for " + name + ": " + res.Tail);
        Console.WriteLine("  media/" + name);
    }
    await Run("sample-video-70s.mp4", new[]
    {
        "-y", "-f", "lavfi", "-i", "testsrc=duration=70:size=320x240:rate=24",
        "-f", "lavfi", "-i", "sine=frequency=440:duration=70",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", "-shortest",
        Path.Combine(dir, "sample-video-70s.mp4")
    });
    await Run("sample.mp3", new[] { "-y", "-f", "lavfi", "-i", "sine=frequency=660:duration=3", "-c:a", "libmp3lame", Path.Combine(dir, "sample.mp3") });
    await Run("sample.wav", new[] { "-y", "-f", "lavfi", "-i", "sine=frequency=880:duration=2", "-c:a", "pcm_s16le", Path.Combine(dir, "sample.wav") });
    await Run("animated.gif", new[]
    {
        "-y", "-f", "lavfi", "-i", "testsrc=duration=2:size=160x120:rate=10",
        "-vf", "fps=10,scale=160:-1:flags=lanczos,split[s0][s1];[s0]palettegen[p];[s1][p]paletteuse",
        Path.Combine(dir, "animated.gif")
    });
}
