using DropShift.Core.Models;
using DropShift.Core.Services;
using DropShift.Core.Shell;

namespace DropShift.Cli;

/// <summary>
/// The right-click entry point. Explorer starts this exe, it converts and EXITS. No tray icon, no service,
/// no startup entry, nothing stays in memory afterwards. Keep it that way (see ANTIGRAVITY_HANDOFF.md, rule P0).
///
///   DropShift.Cli.exe --to <targetId> <files...>
///   DropShift.Cli.exe --preset <presetId> <files...>
///   DropShift.Cli.exe --install-menu [--dry-run] | --uninstall-menu | --classic-menu on|off | --probe   [--quiet]
/// </summary>
internal static class Program
{
    private static double _startMs;

    [STAThread]
    private static int Main(string[] args)
    {
        _startMs = (DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);
        try
        {
            return Run(CliArgs.Parse(args));
        }
        catch (Exception ex)
        {
            Log.Error("Fatal", ex);
            Ui.Error($"DropShift crashed:\n{ex.Message}\n\nLog: {Log.CurrentFile}");
            return 2;
        }
    }

    private static int Run(CliArgs a)
    {
        var totalSw = System.Diagnostics.Stopwatch.StartNew();
        // ---- maintenance commands (used by install.ps1 and the settings app) ----
        if (a.InstallMenu)
        {
            if (a.DryRun)
            {
                AttachParentConsoleIfNeeded();
                Console.Write(ContextMenuRegistrar.FormatDryRun(SettingsStore.Load()));
                return 0;
            }
            SettingsStore.EnsureExists();
            ContextMenuRegistrar.Apply(SettingsStore.Load());
            if (!a.Quiet) Ui.Info("Right-click menu registered.");
            return 0;
        }
        if (a.UninstallMenu)
        {
            ContextMenuRegistrar.Remove();
            if (!a.Quiet) Ui.Info("Right-click menu removed.");
            return 0;
        }
        if (a.ClassicMenu is not null)
        {
            ContextMenuRegistrar.SetClassicWindows11Menu(a.ClassicMenu.Equals("on", StringComparison.OrdinalIgnoreCase));
            if (!a.Quiet) Ui.Info("Done. Restart Explorer (or sign out/in) for this to take effect.");
            return 0;
        }
        if (a.Probe)
        {
            var lines = new EngineManager().ProbeAll().Select(s => $"{(s.Available ? "[x]" : "[ ]")} {s.Name}\n      {s.Path ?? s.InstallHint}");
            Ui.Info(string.Join("\n", lines));
            return 0;
        }

        // ---- conversion ----
        var settingsSw = System.Diagnostics.Stopwatch.StartNew();
        var prefs = SettingsStore.Load();
        var settingsMs = settingsSw.ElapsedMilliseconds;
        var files = a.Files.Select(Path.GetFullPath).ToList();
        if (files.Count == 0)
        {
            if (!a.Quiet) Ui.Info("Usage: DropShift.Cli.exe --to <format> <files...>   or   --preset <id> <files...>");
            return 0;
        }

        // Explorer starts one process per selected file; the first one becomes the leader and collects the rest.
        var batchSw = System.Diagnostics.Stopwatch.StartNew();
        var batchKey = a.Preset ?? a.To ?? "pdf";
        if (prefs.BatchWindowMs > 0 &&
            !BatchCollector.JoinOrLeadAsync(batchKey, files, prefs.BatchWindowMs).GetAwaiter().GetResult())
            return 0; // handed our files to the leader
        var batchMs = batchSw.ElapsedMilliseconds;

        files = files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(f => f, new NaturalComparer()).ToList();

        string target;
        var options = prefs.Defaults;
        if (a.Preset is not null)
        {
            var preset = prefs.Presets.FirstOrDefault(p => p.Id == a.Preset)
                         ?? PresetCatalog.Defaults().FirstOrDefault(p => p.Id == a.Preset);
            if (preset is null) { Ui.Error($"Unknown preset '{a.Preset}'."); return 1; }
            target = preset.TargetFormat;
            options = PresetCatalog.Apply(options, preset.Overrides);
        }
        else target = a.To ?? "pdf";

        var engines = new EngineManager(prefs);
        var convSw = System.Diagnostics.Stopwatch.StartNew();
        var results = RunBatch(files, target, options, prefs, engines);
        var convMs = convSw.ElapsedMilliseconds;
        Log.Info($"TIMING target={target} files={files.Count} startMs={_startMs:0} settingsMs={settingsMs} batchMs={batchMs} convertMs={convMs} totalMs={totalSw.ElapsedMilliseconds}");

        // A tool is missing (ffmpeg, Ghostscript, LibreOffice...): offer winget once, then retry.
        var missing = results.FirstOrDefault(r => r.MissingEngineId is not null);
        if (missing is not null)
        {
            if (!Ui.Ask($"{missing.ErrorMessage}\n\nInstall it now with winget? (takes a minute or two)")) return 1;
            using var cts = new CancellationTokenSource();
            var install = Task.Run(() => engines.InstallViaWingetAsync(missing.MissingEngineId!, cts.Token));
            ProgressForm.Show("DropShift", install, cts, () => ($"Installing {missing.MissingEngineId} with winget…", null), () => !install.IsFaulted, 0);
            if (install.IsFaulted)
            {
                Log.Error("winget install failed", install.Exception);
                Ui.Error($"winget install failed:\n{install.Exception?.GetBaseException().Message}\n\nLog: {Log.CurrentFile}");
                return 1;
            }
            engines = new EngineManager(prefs); // re-detect
            results = RunBatch(files, target, options, prefs, engines);
        }

        if (results.Any(r => !r.Success))
        {
            Ui.Error(ConversionEngine.FormatFailureSummary(results, Log.CurrentFile));
            return 1;
        }
        if (target == "pdf-md" && !a.Quiet)
        {
            var ok = results.FirstOrDefault(r => r.Success && Directory.Exists(r.OutputPath));
            if (ok is not null)
            {
                try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{ok.OutputPath}\"") { UseShellExecute = true }); } catch { }
                var totalImgs = results.Where(r => r.Success).Sum(r => r.ImageCount);
                var msg = prefs.PdfMdCombineDiagrams && totalImgs > 0
                    ? $"Saved Markdown + diagrams.pdf ({totalImgs} {(totalImgs == 1 ? "diagram" : "diagrams")}) to:\n{ok.OutputPath}"
                    : $"Saved Markdown + {totalImgs} {(totalImgs == 1 ? "diagram image" : "diagram images")} to:\n{ok.OutputPath}";
                if (!prefs.PdfMdCombineDiagrams && totalImgs > 15) msg += "\n\nWarning: More than 15 images were saved. Check the folder before attaching everything to an AI chat.";
                var warnings = results.Where(r => r.Success && !string.IsNullOrWhiteSpace(r.WarningMessage))
                    .Select(r => r.WarningMessage!).Distinct().ToList();
                if (warnings.Count > 0) msg += "\n\nNote: " + string.Join(" ", warnings);
                Ui.Info(msg);
            }
        }
        return 0;
    }

    private sealed class LatestProgress : IProgress<ConversionProgress>
    {
        public volatile ConversionProgress? Value;
        public void Report(ConversionProgress value) => Value = value;
    }

    private static IReadOnlyList<ConversionResult> RunBatch(
        List<string> files, string target, ConversionOptions options, UserPreferences prefs, EngineManager engines)
    {
        using var cts = new CancellationTokenSource();
        var latest = new LatestProgress();
        var engine = new ConversionEngine(engines);
        var task = Task.Run(() => engine.ConvertAsync(files, target, options, prefs, latest, cts.Token));

        // Quick jobs finish silently; only slow ones get a window.
        if (!task.Wait(prefs.ShowProgressAfterMs))
        {
            ProgressForm.Show("DropShift", task, cts,
                () =>
                {
                    var p = latest.Value;
                    if (p is null) return ("Working…", null);
                    var who = p.FileCount > 1 ? $"[{p.FileIndex}/{p.FileCount}] {p.FileName}" : p.FileName;
                    return ($"{p.Stage}: {who}", p.Fraction);
                },
                () => task.IsCompletedSuccessfully && task.Result.All(r => r.Success),
                prefs.AutoCloseResultSeconds,
                () => task.IsCompletedSuccessfully ? task.Result.FirstOrDefault(r => r.Success && !string.IsNullOrEmpty(r.OutputPath))?.OutputPath : null);
        }
        return task.GetAwaiter().GetResult();
    }
    private static void AttachParentConsoleIfNeeded()
    {
        if (!Console.IsOutputRedirected)
            AttachConsole(-1);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int dwProcessId);
}

internal sealed record CliArgs(
    string? To, string? Preset, bool InstallMenu, bool UninstallMenu, bool DryRun, string? ClassicMenu, bool Probe, bool Quiet, List<string> Files)
{
    public static CliArgs Parse(string[] args)
    {
        string? to = null, preset = null, classic = null;
        bool install = false, uninstall = false, dryRun = false, probe = false, quiet = false;
        var files = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--to" when i + 1 < args.Length: to = args[++i]; break;
                case "--preset" when i + 1 < args.Length: preset = args[++i]; break;
                case "--classic-menu" when i + 1 < args.Length: classic = args[++i]; break;
                case "--install-menu": install = true; break;
                case "--uninstall-menu": uninstall = true; break;
                case "--dry-run": dryRun = true; break;
                case "--probe": probe = true; break;
                case "--quiet": quiet = true; break;
                default: if (!args[i].StartsWith("--")) files.Add(args[i]); break;
            }
        }
        return new CliArgs(to, preset, install, uninstall, dryRun, classic, probe, quiet, files);
    }
}

internal static class Ui
{
    public static void Info(string text) => Show(text, MessageBoxButtons.OK, MessageBoxIcon.Information);
    public static void Error(string text) => Show(text, MessageBoxButtons.OK, MessageBoxIcon.Error);
    public static bool Ask(string text) => Show(text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

    private static DialogResult Show(string text, MessageBoxButtons buttons, MessageBoxIcon icon)
    {
        using var owner = new Form
        {
            Icon = ProgressForm.LoadAppIcon(),
            ShowInTaskbar = false,
            FormBorderStyle = FormBorderStyle.None,
            Size = Size.Empty,
            StartPosition = FormStartPosition.CenterScreen,
            Opacity = 0
        };
        return MessageBox.Show(owner, text, "DropShift", buttons, icon);
    }
}
