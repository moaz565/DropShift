using DropShift.Core.Models;
using DropShift.Core.Services;

namespace DropShift.Core.Tests;

public class ParsePageRangeTests
{
    [Theory]
    [InlineData(null, 5, new[] { 0, 1, 2, 3, 4 })]
    [InlineData("", 5, new[] { 0, 1, 2, 3, 4 })]
    [InlineData("   ", 3, new[] { 0, 1, 2 })]
    [InlineData("1-3,7", 10, new[] { 0, 1, 2, 6 })]
    [InlineData("3-1", 10, new[] { 0, 1, 2 })]
    [InlineData("0-3", 10, new[] { 0, 1, 2 })]
    [InlineData("9-12", 10, new[] { 8, 9 })]
    [InlineData("5", 3, new int[0])]
    [InlineData("5", 5, new[] { 4 })]
    [InlineData("abc", 10, new int[0])]
    [InlineData("1-3,zz", 10, new[] { 0, 1, 2 })]
    [InlineData(" 1 - 3 , 7 ", 10, new[] { 0, 1, 2, 6 })]
    [InlineData("2,2,1-2", 10, new[] { 0, 1 })]   // de-duplicated and sorted
    public void ParsesRanges(string? input, int total, int[] expected)
        => Assert.Equal(expected, FormatRouter.ParsePageRange(input, total));

    [Fact]
    public void ZeroPagesGivesEmpty()
        => Assert.Empty(FormatRouter.ParsePageRange("1-3", 0));
}

public class GetValidTargetsTests
{
    private static string P(string name) => Path.Combine(Path.GetTempPath(), name);

    [Fact]
    public void SinglePdfHasNoMerge()
    {
        var targets = FormatRouter.GetValidTargets(new[] { P("a.pdf") });
        Assert.DoesNotContain(targets, t => t.Id == "pdf-merge");
        Assert.Contains(targets, t => t.Id == "pdf-split");
        Assert.Contains(targets, t => t.Id == "pdf-extract");
    }

    [Fact]
    public void TwoPdfsOfferMerge()
    {
        var targets = FormatRouter.GetValidTargets(new[] { P("a.pdf"), P("b.pdf") });
        Assert.Contains(targets, t => t.Id == "pdf-merge");
    }

    [Fact]
    public void Mp4OffersMediaTargetsAndHidesSameFormatWhenAsked()
    {
        var all = FormatRouter.GetValidTargets(new[] { P("a.mp4") });
        Assert.Contains(all, t => t.Id == "mp4-compressed");
        Assert.Contains(all, t => t.Id == "mp3");
        Assert.Contains(all, t => t.Id == "gif");

        var filtered = FormatRouter.GetValidTargets(new[] { P("a.mp4") }, excludeSameFormat: true);
        Assert.DoesNotContain(filtered, t => t.Id == "mp4-compressed");
    }

    [Fact]
    public void MixedImagesOfferPdfButNoMerge()
    {
        var targets = FormatRouter.GetValidTargets(new[] { P("a.png"), P("b.jpg") });
        Assert.Contains(targets, t => t.Id == "pdf");
        Assert.Contains(targets, t => t.Id == "jpg");
        Assert.DoesNotContain(targets, t => t.Id == "pdf-merge");
    }

    [Fact]
    public void DocxOffersPdfMarkdownHtml()
    {
        var targets = FormatRouter.GetValidTargets(new[] { P("a.docx") });
        Assert.Contains(targets, t => t.Id == "docx-md");
        Assert.Contains(targets, t => t.Id == "docx-html");
        Assert.Contains(targets, t => t.Id == "pdf");
        Assert.DoesNotContain(targets, t => t.Id == "pdf-md");
    }

    [Theory]
    [InlineData("deck.ppt")]
    [InlineData("deck.pptx")]
    [InlineData("doc.pdf")]
    public void PdfPptPptxOfferPdfMd(string fileName)
    {
        var targets = FormatRouter.GetValidTargets(new[] { P(fileName) });
        Assert.Contains(targets, t => t.Id == "pdf-md");
    }

    [Fact]
    public void NonPresentationOfficeFilesDoNotOfferPdfMd()
    {
        foreach (var f in new[] { "a.doc", "a.rtf", "a.odt", "a.odp", "a.xls", "a.xlsx" })
            Assert.DoesNotContain(FormatRouter.GetValidTargets(new[] { P(f) }), t => t.Id == "pdf-md");
    }

    [Fact]
    public void TxtOnlyOffersPdf()
    {
        var targets = FormatRouter.GetValidTargets(new[] { P("a.txt") });
        Assert.Single(targets);
        Assert.Equal("pdf", targets[0].Id);
    }

    [Fact]
    public void UnknownExtensionOffersNothing()
        => Assert.Empty(FormatRouter.GetValidTargets(new[] { P("a.xyzzy") }));

    [Fact]
    public void EmptyListOffersNothing()
        => Assert.Empty(FormatRouter.GetValidTargets(Array.Empty<string>()));
}

public class ResolveOutputPathTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dropshift-resolve-" + Guid.NewGuid().ToString("N"));
    public ResolveOutputPathTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private string F(string name) => Path.Combine(_dir, name);
    private string Resolve(string input, string ext, string suffix = "", ConflictPolicy policy = ConflictPolicy.Rename,
        OutputLocationMode mode = OutputLocationMode.SameFolder, string? custom = null)
        => FormatRouter.ResolveOutputPath(F(input), ext, suffix, policy, mode, custom);

    [Fact]
    public void Basic()
        => Assert.Equal(F("a.jpg"), Resolve("a.png", "jpg"));

    [Fact]
    public void SuffixAppended()
        => Assert.Equal(F("a-compressed.jpg"), Resolve("a.png", "jpg", "-compressed"));

    [Fact]
    public void RenamePolicyPicksNextFreeName()
    {
        File.WriteAllText(F("a.jpg"), "x");
        File.WriteAllText(F("a (1).jpg"), "x");
        Assert.Equal(F("a (2).jpg"), Resolve("a.png", "jpg", policy: ConflictPolicy.Rename));
    }

    [Fact]
    public void OverwritePolicyReturnsExistingName()
    {
        File.WriteAllText(F("a.jpg"), "x");
        Assert.Equal(F("a.jpg"), Resolve("a.png", "jpg", policy: ConflictPolicy.Overwrite));
    }

    [Fact]
    public void SkipPolicyReturnsExistingName()
    {
        File.WriteAllText(F("a.jpg"), "x");
        Assert.Equal(F("a.jpg"), Resolve("a.png", "jpg", policy: ConflictPolicy.Skip));
    }

    [Fact]
    public void NeverLandsOnTheInput()
    {
        // input a.pdf with a same-extension target and no suffix must rename away from the input itself
        File.WriteAllText(F("a.pdf"), "input");
        Assert.Equal(F("a (1).pdf"), Resolve("a.pdf", "pdf", policy: ConflictPolicy.Overwrite));
    }

    [Fact]
    public void ConvertedSubfolder()
    {
        var p = Resolve("a.png", "jpg", mode: OutputLocationMode.ConvertedSubfolder);
        Assert.Equal(Path.Combine(_dir, "converted", "a.jpg"), p);
        Assert.True(Directory.Exists(Path.Combine(_dir, "converted")));
    }

    [Fact]
    public void CustomFolder()
    {
        var custom = Path.Combine(_dir, "custom");
        var p = Resolve("a.png", "jpg", mode: OutputLocationMode.CustomFolder, custom: custom);
        Assert.Equal(Path.Combine(custom, "a.jpg"), p);
        Assert.True(Directory.Exists(custom));
    }
}
