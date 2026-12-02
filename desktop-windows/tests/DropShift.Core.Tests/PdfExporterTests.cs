using DropShift.Core.Services;

namespace DropShift.Core.Tests;

public class AutoDirTests
{
    [Theory]
    [InlineData("<p>hi</p>", "<p dir=\"auto\">hi</p>")]
    [InlineData("<li>x</li>", "<li dir=\"auto\">x</li>")]
    [InlineData("<h2>t</h2>", "<h2 dir=\"auto\">t</h2>")]
    [InlineData("<td>c</td>", "<td dir=\"auto\">c</td>")]
    [InlineData("<th>h</th>", "<th dir=\"auto\">h</th>")]
    [InlineData("<blockquote>q</blockquote>", "<blockquote dir=\"auto\">q</blockquote>")]
    [InlineData("<pre>p</pre>", "<pre dir=\"auto\">p</pre>")]
    public void AddsDirToBlockElements(string input, string expected)
        => Assert.Equal(expected, PdfExporter.AutoDir(input));

    [Fact]
    public void LeavesOtherElementsAlone()
    {
        const string input = "<img src=\"x.png\"/><span>s</span><div>d</div><a href=\"#\">a</a>";
        Assert.Equal(input, PdfExporter.AutoDir(input));
    }

    [Fact]
    public void DoesNotDoubleAddWhenDirAlreadyPresent()
    {
        const string input = "<p dir=\"rtl\">مرحبا</p><td dir=\"ltr\">c</td>";
        Assert.Equal(input, PdfExporter.AutoDir(input));
    }

    [Fact]
    public void AddsBeforeOtherAttributes()
    {
        Assert.Equal("<p dir=\"auto\" class=\"x\">t</p>", PdfExporter.AutoDir("<p class=\"x\">t</p>"));
    }
}
