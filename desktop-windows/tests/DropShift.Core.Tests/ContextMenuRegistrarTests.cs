using DropShift.Core.Models;
using DropShift.Core.Services;
using DropShift.Core.Shell;

namespace DropShift.Core.Tests;

public class ContextMenuRegistrarTests
{
    [Fact]
    public void BuildDryRunPlan_IncludesAllKnownExtensionsAndLegacyRemovals()
    {
        var prefs = new UserPreferences();
        var plan = ContextMenuRegistrar.BuildDryRunPlan(prefs);

        foreach (var ext in FormatRouter.KnownExtensions)
        {
            var expectedKey = $@"Software\Classes\SystemFileAssociations\.{ext}\shell\DropShift";
            Assert.Contains(expectedKey, plan.DeleteKeyTrees);
            Assert.Contains(plan.CreateKeys, k => k.SubKeyPath == expectedKey);
        }

        Assert.Contains(@"Software\Classes\*\shell\DropShift", plan.DeleteKeyTrees);
        Assert.Contains(@"Software\Classes\Applications\DropShift.Cli.exe", plan.DeleteKeyTrees);
        Assert.Contains(@"Software\Classes\DropShift.Assoc", plan.DeleteKeyTrees);
        Assert.Contains(@"Software\Google\Chrome\NativeMessagingHosts\com.dropshift.host", plan.DeleteKeyTrees);
        Assert.Contains(@"Software\Microsoft\Edge\NativeMessagingHosts\com.dropshift.host", plan.DeleteKeyTrees);

        foreach (var legacyExt in new[] { "pptx", "docx", "pdf", "mp4" })
        {
            Assert.Contains(plan.DeleteValues, v =>
                v.SubKeyPath == $@"Software\Classes\.{legacyExt}\OpenWithProgids" &&
                v.ValueName == "DropShift.Assoc");
        }
    }

    [Fact]
    public void BuildDryRunPlan_SetsPlayerMultiSelectOnParentAndChildVerbs()
    {
        var prefs = new UserPreferences { MultiSelectModel = "Player" };
        var plan = ContextMenuRegistrar.BuildDryRunPlan(prefs);

        var pdfParent = plan.CreateKeys.Single(k => k.SubKeyPath == @"Software\Classes\SystemFileAssociations\.pdf\shell\DropShift");
        Assert.Contains(pdfParent.Values, v => v.Name == "MUIVerb" && v.Value == "Convert with DropShift");
        Assert.Contains(pdfParent.Values, v => v.Name == "SubCommands" && v.Value == "");
        Assert.Contains(pdfParent.Values, v => v.Name == "MultiSelectModel" && v.Value == "Player");

        var pdfMergeVerb = plan.CreateKeys.Single(k => k.SubKeyPath.StartsWith(@"Software\Classes\SystemFileAssociations\.pdf\shell\DropShift\shell\") && k.SubKeyPath.EndsWith("_pdf-merge"));
        Assert.Contains(pdfMergeVerb.Values, v => v.Name == "MultiSelectModel" && v.Value == "Player");

        var pdfMergeCmd = plan.CreateKeys.Single(k => k.SubKeyPath == pdfMergeVerb.SubKeyPath + @"\command");
        Assert.Contains(pdfMergeCmd.Values, v => v.Name == "" && v.Value.Contains("--to pdf-merge \"%1\""));
    }

    [Fact]
    public void BuildDryRunPlan_RespectsHiddenTargetsAndDocumentModel()
    {
        var prefs = new UserPreferences
        {
            MultiSelectModel = "Document",
            HiddenTargets = new List<string> { "pdf-merge" }
        };
        var plan = ContextMenuRegistrar.BuildDryRunPlan(prefs);

        Assert.DoesNotContain(plan.CreateKeys, k => k.Values.Any(v => v.Name == "MultiSelectModel"));
        Assert.DoesNotContain(plan.CreateKeys, k => k.SubKeyPath.EndsWith("_pdf-merge"));
    }

    [Fact]
    public void FormatDryRun_PrintsDeletesCreatesAndSummary()
    {
        var text = ContextMenuRegistrar.FormatDryRun(new UserPreferences());

        Assert.Contains("NO registry changes written", text);
        Assert.Contains("DELETE KEY TREE  HKCU\\Software\\Classes\\*\\shell\\DropShift", text);
        Assert.Contains("DELETE VALUE     HKCU\\Software\\Classes\\.pdf\\OpenWithProgids :: DropShift.Assoc", text);
        Assert.Contains("CREATE KEY       HKCU\\Software\\Classes\\SystemFileAssociations\\.pdf\\shell\\DropShift", text);
        Assert.Contains("Summary:", text);
    }

    [Fact]
    public void BuildDryRunPlan_IncludesPerceivedTypeKeysForMixedSelections()
    {
        var plan = ContextMenuRegistrar.BuildDryRunPlan(new UserPreferences());

        foreach (var perceived in new[] { "image", "audio", "video" })
        {
            var key = $@"Software\Classes\SystemFileAssociations\{perceived}\shell\DropShift";
            Assert.Contains(key, plan.DeleteKeyTrees);
            Assert.Contains(plan.CreateKeys, k => k.SubKeyPath == key);
        }

        // Mixed image selection (.png + .jpg) must offer both png and jpg targets
        Assert.Contains(plan.CreateKeys, k => k.SubKeyPath.StartsWith(@"Software\Classes\SystemFileAssociations\image\shell\DropShift\shell\") && k.SubKeyPath.EndsWith("_png"));
        Assert.Contains(plan.CreateKeys, k => k.SubKeyPath.StartsWith(@"Software\Classes\SystemFileAssociations\image\shell\DropShift\shell\") && k.SubKeyPath.EndsWith("_jpg"));
    }
}
