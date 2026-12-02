using Avalonia;
using DropShift.Core.Services;
using DropShift.Core.Shell;

namespace DropShift.Desktop;

internal static class StartupState
{
    public static string Mode = "settings";            // "options" | "settings"
    public static List<string> Files = new();
}

internal static class Program
{
    /// <summary>
    /// Started by:  right-click -> "Convert with options…"  (--options "%1")   or by the user opening the settings.
    /// For --options, Explorer starts one process per selected file, so we collect them into one batch BEFORE
    /// Avalonia starts (same trick as DropShift.Cli). This exe is never running during normal right-click conversions.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        var files = args.Where(a => !a.StartsWith("--")).Select(Path.GetFullPath).ToList();
        if (args.Contains("--drop"))
        {
            StartupState.Mode = "drop";
        }
        else if (args.Contains("--options") && files.Count > 0)
        {
            var prefs = SettingsStore.Load();
            if (prefs.BatchWindowMs > 0 &&
                !BatchCollector.JoinOrLeadAsync("options", files, prefs.BatchWindowMs).GetAwaiter().GetResult())
                return 0;
            StartupState.Files = files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, new NaturalComparer()).ToList();
            StartupState.Mode = "options";
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
