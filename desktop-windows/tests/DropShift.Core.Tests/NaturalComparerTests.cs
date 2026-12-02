using DropShift.Core.Shell;

namespace DropShift.Core.Tests;

public class NaturalComparerTests
{
    private static string[] Sorted(params string[] paths)
        => paths.OrderBy(p => p, new NaturalComparer()).ToArray();

    [Fact]
    public void NumericOrder()
    {
        var result = Sorted("file10.txt", "file2.txt", "file1.txt");
        Assert.Equal(new[] { "file1.txt", "file2.txt", "file10.txt" }, result);
    }

    [Fact]
    public void SamePrefixDifferentExtensions()
    {
        var result = Sorted("a2.png", "a10.jpg", "a1.png");
        Assert.Equal(new[] { "a1.png", "a2.png", "a10.jpg" }, result);
    }

    [Fact]
    public void StableForEqualKeys()
    {
        var result = Sorted("b.pdf", "a.pdf", "c.pdf");
        Assert.Equal(new[] { "a.pdf", "b.pdf", "c.pdf" }, result);
    }
}
