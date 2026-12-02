using DropShift.Core.Models;

namespace DropShift.Core.Tests;

public class PresetCatalogTests
{
    private static readonly ConversionOptions Base = new();

    [Fact]
    public void NullOverridesKeepEverything()
    {
        var applied = PresetCatalog.Apply(Base, null);
        Assert.Equal(Base.AudioBitrateKbps, applied.AudioBitrateKbps);
        Assert.Equal(Base.VideoCrf, applied.VideoCrf);
        Assert.Equal(Base.ImageQuality, applied.ImageQuality);
    }

    [Fact]
    public void PartialOverridesApplyOnlyWhatIsSet()
    {
        var applied = PresetCatalog.Apply(Base, new PresetOverrides { AudioBitrateKbps = 320, OutputSuffix = "-half" });
        Assert.Equal(320, applied.AudioBitrateKbps);
        Assert.Equal("-half", applied.OutputSuffix);
        Assert.Equal(Base.VideoCrf, applied.VideoCrf);
        Assert.Equal(Base.ImageScalePercent, applied.ImageScalePercent);
    }

    [Fact]
    public void DefaultsContainTheFiveDocumentedPresets()
    {
        var ids = PresetCatalog.Defaults().Select(p => p.Id).ToArray();
        Assert.Contains("preset-mp3-320", ids);
        Assert.Contains("preset-video-small", ids);
        Assert.Contains("preset-pdf-email", ids);
        Assert.Contains("preset-webp-web", ids);
        Assert.Contains("preset-img-half", ids);
    }
}
