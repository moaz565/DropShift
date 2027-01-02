using System.Runtime.InteropServices;
using System.Text;
using DropShift.Core.Models;
using DropShift.Core.Services;
using Microsoft.Win32;

namespace DropShift.Core.Shell;

public sealed record RegistryValueEntry(string Name, string Value);
public sealed record RegistryKeyPlan(string SubKeyPath, IReadOnlyList<RegistryValueEntry> Values);
public sealed record RegistryValueRemoval(string SubKeyPath, string ValueName);
public sealed record RegistryDryRunPlan(
    IReadOnlyList<string> DeleteKeyTrees,
    IReadOnlyList<RegistryValueRemoval> DeleteValues,
    IReadOnlyList<RegistryKeyPlan> CreateKeys);

/// <summary>
/// Writes the Explorer right-click menu into HKEY_CURRENT_USER (no admin). Replaces the static .reg files:
/// the menu is generated from FormatRouter + the user's presets + settings.json, with absolute exe paths.
/// One cascading "Convert with DropShift" entry per file extension, under
///   HKCU\Software\Classes\SystemFileAssociations\.ext\shell\DropShift
/// so .pdf shows PDF actions, .mp4 shows video actions, and unknown file types show nothing.
/// </summary>
public static class ContextMenuRegistrar
{
    private const string Verb = "DropShift";
    private static string ExtKey(string ext) => $@"Software\Classes\SystemFileAssociations\.{ext}\shell\{Verb}";
    private static string PerceivedKey(string perceivedType) => $@"Software\Classes\SystemFileAssociations\{perceivedType}\shell\{Verb}";

    private static readonly (string PerceivedType, string ProbeName, FileCategory Category)[] PerceivedTypes =
    {
        ("image", "x.png", FileCategory.Image),
        ("audio", "x.mp3", FileCategory.Audio),
        ("video", "x.mp4", FileCategory.Video),
    };

    private static readonly string[] LegacyKeyTrees =
    {
        @"Software\Classes\*\shell\DropShift",
        @"Software\Classes\Applications\DropShift.Cli.exe",
        @"Software\Classes\DropShift.Assoc",
        @"Software\Google\Chrome\NativeMessagingHosts\com.dropshift.host",
        @"Software\Microsoft\Edge\NativeMessagingHosts\com.dropshift.host"
    };

    private static readonly string[] LegacyOpenWithExtensions = { "pptx", "docx", "pdf", "mp4" };

    public static RegistryDryRunPlan BuildDryRunPlan(UserPreferences prefs)
    {
        var (deleteTrees, deleteValues) = BuildRemovePlan();
        var createKeys = BuildInstallPlan(prefs);
        return new RegistryDryRunPlan(deleteTrees, deleteValues, createKeys);
    }

    public static string FormatDryRun(UserPreferences prefs)
    {
        var plan = BuildDryRunPlan(prefs);
        var sb = new StringBuilder();
        sb.AppendLine("DropShift --install-menu --dry-run (HKCU; NO registry changes written)");
        sb.AppendLine();

        sb.AppendLine($"=== DELETE (Remove / cleanup: {plan.DeleteKeyTrees.Count} key trees, {plan.DeleteValues.Count} values) ===");
        foreach (var key in plan.DeleteKeyTrees)
            sb.AppendLine($"DELETE KEY TREE  HKCU\\{key}");
        foreach (var val in plan.DeleteValues)
            sb.AppendLine($"DELETE VALUE     HKCU\\{val.SubKeyPath} :: {val.ValueName}");

        sb.AppendLine();
        var extCount = FormatRouter.KnownExtensions.Count();
        var totalCreateValues = plan.CreateKeys.Sum(k => k.Values.Count);
        sb.AppendLine($"=== CREATE (Install: {plan.CreateKeys.Count} keys, {totalCreateValues} values across {extCount} extensions) ===");
        foreach (var key in plan.CreateKeys)
        {
            sb.AppendLine($"CREATE KEY       HKCU\\{key.SubKeyPath}");
            foreach (var v in key.Values)
            {
                var displayName = string.IsNullOrEmpty(v.Name) ? "(Default)" : v.Name;
                sb.AppendLine($"                 {displayName} = \"{v.Value}\"");
            }
        }

        sb.AppendLine();
        sb.AppendLine($"Summary: {extCount} extensions, {plan.DeleteKeyTrees.Count} key trees to delete, {plan.DeleteValues.Count} values to delete, {plan.CreateKeys.Count} keys to create, {totalCreateValues} values to create.");
        return sb.ToString();
    }

    public static void Apply(UserPreferences prefs)
    {
        Remove(notify: false);
        var keys = BuildInstallPlan(prefs);
        foreach (var entry in keys)
        {
            using var k = Registry.CurrentUser.CreateSubKey(entry.SubKeyPath);
            foreach (var v in entry.Values)
                k.SetValue(v.Name, v.Value);
        }
        NotifyShell();
    }

    private static (IReadOnlyList<string> DeleteKeyTrees, IReadOnlyList<RegistryValueRemoval> DeleteValues) BuildRemovePlan()
    {
        var trees = new List<string>();
        foreach (var ext in FormatRouter.KnownExtensions)
            trees.Add(ExtKey(ext));
        foreach (var (perceived, _, _) in PerceivedTypes)
            trees.Add(PerceivedKey(perceived));
        trees.AddRange(LegacyKeyTrees);

        var values = LegacyOpenWithExtensions
            .Select(ext => new RegistryValueRemoval($@"Software\Classes\.{ext}\OpenWithProgids", "DropShift.Assoc"))
            .ToList();

        return (trees, values);
    }

    private static IReadOnlyList<RegistryKeyPlan> BuildInstallPlan(UserPreferences prefs)
    {
        var keys = new List<RegistryKeyPlan>();
        var cli = AppPaths.CliExe;
        var app = AppPaths.AppExe;
        var isPlayer = prefs.MultiSelectModel.Equals("Player", StringComparison.OrdinalIgnoreCase);

        var engines = new EngineManager(prefs);
        var gsAvailable = engines.ResolveGhostscript() is not null;
        var pdfMdAvailable = engines.ResolvePdfMdPython() is not null;
        var officePptAvailable = engines.HasPresentationOfficeEngine();
        bool IsTargetHidden(string targetId, FileCategory category = FileCategory.Unknown) =>
            prefs.HiddenTargets.Contains(targetId)
            || (targetId == "pdf-compress" && !gsAvailable)
            || (targetId == "pdf-md" && (!pdfMdAvailable || (category == FileCategory.Office && !officePptAvailable)));

        void AddMenuTree(string parentKey, string probe, FileCategory category, bool excludeSameFormat)
        {
            var parentValues = new List<RegistryValueEntry>
            {
                new("MUIVerb", "Convert with DropShift"),
                new("SubCommands", ""),
                new("Icon", $"\"{cli}\",0")
            };
            if (isPlayer) parentValues.Add(new("MultiSelectModel", "Player"));
            keys.Add(new RegistryKeyPlan(parentKey, parentValues));

            int n = 0;
            AddVerbPlan(keys, parentKey, $"{n++:00}_options", "Convert with options…", $"\"{app}\" --options \"%1\"", isPlayer);

            foreach (var t in FormatRouter.GetValidTargets(new[] { probe }, excludeSameFormat))
            {
                if (t.OptionsOnly || IsTargetHidden(t.Id, category)) continue;
                AddVerbPlan(keys, parentKey, $"{n++:00}_{t.Id}", t.Label, $"\"{cli}\" --to {t.Id} \"%1\"", isPlayer);
            }
            // "Merge" is only valid for 2+ files, so GetValidTargets hides it for one path; Explorer decides at click time.
            if (category == FileCategory.Pdf && !IsTargetHidden("pdf-merge", category))
                AddVerbPlan(keys, parentKey, $"{n++:00}_pdf-merge", "Merge selected PDFs", $"\"{cli}\" --to pdf-merge \"%1\"", isPlayer);

            foreach (var p in prefs.Presets.Where(p => p.EnabledInMenu && !IsTargetHidden(p.TargetFormat, category) && p.Categories.Contains(category)))
                AddVerbPlan(keys, parentKey, $"{n++:00}_{p.Id}", p.Label, $"\"{cli}\" --preset {p.Id} \"%1\"", isPlayer);
        }

        foreach (var ext in FormatRouter.KnownExtensions)
        {
            var probe = "x." + ext;
            AddMenuTree(ExtKey(ext), probe, FormatRouter.DetectCategory(probe), excludeSameFormat: true);
        }

        // Perceived-type keys so mixed-extension selections (e.g. .png + .jpg) keep the right-click menu.
        foreach (var (perceived, probe, category) in PerceivedTypes)
            AddMenuTree(PerceivedKey(perceived), probe, category, excludeSameFormat: false);

        return keys;
    }

    private static void AddVerbPlan(List<RegistryKeyPlan> keys, string parentKey, string name, string label, string command, bool isPlayer)
    {
        var verbKey = $@"{parentKey}\shell\{name}";
        var verbValues = new List<RegistryValueEntry> { new("MUIVerb", label) };
        if (isPlayer) verbValues.Add(new("MultiSelectModel", "Player"));
        keys.Add(new RegistryKeyPlan(verbKey, verbValues));
        keys.Add(new RegistryKeyPlan($@"{verbKey}\command", new[] { new RegistryValueEntry("", command) }));
    }

    public static void Remove(bool notify = true)
    {
        var cu = Registry.CurrentUser;
        var (trees, values) = BuildRemovePlan();

        foreach (var tree in trees)
            cu.DeleteSubKeyTree(tree, false);

        foreach (var val in values)
        {
            using var k = cu.OpenSubKey(val.SubKeyPath, writable: true);
            k?.DeleteValue(val.ValueName, false);
        }
        if (notify) NotifyShell();
    }

    /// <summary>
    /// Windows 11 hides classic verbs under "Show more options". This per-user tweak brings the full classic menu back
    /// as the first-level right-click menu. Takes effect after Explorer restarts.
    /// </summary>
    public static void SetClassicWindows11Menu(bool enable)
    {
        const string clsid = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";
        if (enable)
        {
            using var k = Registry.CurrentUser.CreateSubKey(clsid + @"\InprocServer32");
            k.SetValue("", "");
        }
        else
        {
            Registry.CurrentUser.DeleteSubKeyTree(clsid, false);
        }
    }

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    private static void NotifyShell() => SHChangeNotify(0x08000000 /*SHCNE_ASSOCCHANGED*/, 0, IntPtr.Zero, IntPtr.Zero);
}
