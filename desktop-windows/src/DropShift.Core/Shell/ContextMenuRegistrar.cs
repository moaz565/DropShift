using System.Runtime.InteropServices;
using DropShift.Core.Models;
using DropShift.Core.Services;
using Microsoft.Win32;

namespace DropShift.Core.Shell;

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

    public static void Apply(UserPreferences prefs)
    {
        Remove(notify: false);
        var cli = AppPaths.CliExe;
        var app = AppPaths.AppExe;

        foreach (var ext in FormatRouter.KnownExtensions)
        {
            var probe = "x." + ext;
            var category = FormatRouter.DetectCategory(probe);

            using var parent = Registry.CurrentUser.CreateSubKey(ExtKey(ext));
            parent.SetValue("MUIVerb", "Convert with DropShift");
            parent.SetValue("SubCommands", "");
            parent.SetValue("Icon", $"\"{cli}\",0");
            if (prefs.MultiSelectModel.Equals("Player", StringComparison.OrdinalIgnoreCase)) parent.SetValue("MultiSelectModel", "Player");

            int n = 0;
            AddVerb(parent, $"{n++:00}_options", "Convert with options…", $"\"{app}\" --options \"%1\"", prefs);

            foreach (var t in FormatRouter.GetValidTargets(new[] { probe }, excludeSameFormat: true))
            {
                if (t.OptionsOnly || prefs.HiddenTargets.Contains(t.Id)) continue;
                AddVerb(parent, $"{n++:00}_{t.Id}", t.Label, $"\"{cli}\" --to {t.Id} \"%1\"", prefs);
            }
            // "Merge" is only valid for 2+ files, so GetValidTargets hides it for one path; Explorer decides at click time.
            if (category == FileCategory.Pdf && !prefs.HiddenTargets.Contains("pdf-merge"))
                AddVerb(parent, $"{n++:00}_pdf-merge", "Merge selected PDFs", $"\"{cli}\" --to pdf-merge \"%1\"", prefs);

            foreach (var p in prefs.Presets.Where(p => p.EnabledInMenu && !prefs.HiddenTargets.Contains(p.TargetFormat) && p.Categories.Contains(category)))
                AddVerb(parent, $"{n++:00}_{p.Id}", p.Label, $"\"{cli}\" --preset {p.Id} \"%1\"", prefs);
        }
        NotifyShell();
    }

    private static void AddVerb(RegistryKey parent, string name, string label, string command, UserPreferences prefs)
    {
        using var verb = parent.CreateSubKey(@"shell\" + name);
        verb.SetValue("MUIVerb", label);
        if (prefs.MultiSelectModel.Equals("Player", StringComparison.OrdinalIgnoreCase)) verb.SetValue("MultiSelectModel", "Player");
        using var cmd = verb.CreateSubKey("command");
        cmd.SetValue("", command);
    }

    public static void Remove(bool notify = true)
    {
        var cu = Registry.CurrentUser;
        foreach (var ext in FormatRouter.KnownExtensions) cu.DeleteSubKeyTree(ExtKey(ext), false);

        // Leftovers from the first handoff (static .reg + Chrome native host). Safe to delete.
        cu.DeleteSubKeyTree(@"Software\Classes\*\shell\DropShift", false);
        cu.DeleteSubKeyTree(@"Software\Classes\Applications\DropShift.Cli.exe", false);
        cu.DeleteSubKeyTree(@"Software\Classes\DropShift.Assoc", false);
        cu.DeleteSubKeyTree(@"Software\Google\Chrome\NativeMessagingHosts\com.dropshift.host", false);
        cu.DeleteSubKeyTree(@"Software\Microsoft\Edge\NativeMessagingHosts\com.dropshift.host", false);
        foreach (var ext in new[] { "pptx", "docx", "pdf", "mp4" })
        {
            using var k = cu.OpenSubKey($@"Software\Classes\.{ext}\OpenWithProgids", writable: true);
            k?.DeleteValue("DropShift.Assoc", false);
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
