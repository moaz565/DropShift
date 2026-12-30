using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using DropShift.Core.Models;
using DropShift.Core.Services;
using DropShift.Core.Shell;
using Microsoft.Win32;

namespace DropShift.Desktop.Views;

public partial class SettingsWindow : Window
{
    private UserPreferences _prefs = SettingsStore.Load();
    private readonly Dictionary<string, CheckBox> _presetChecks = new();
    private CancellationTokenSource? _pdfMdCts;

    public SettingsWindow()
    {
        InitializeComponent();

        foreach (var p in _prefs.Presets)
        {
            var cb = new CheckBox { Content = p.Label, IsChecked = p.EnabledInMenu };
            _presetChecks[p.Id] = cb;
            PresetList.Children.Add(cb);
        }

        OutputCombo.ItemsSource = new[] { "Same folder as the original", "'converted' subfolder next to the original", "Custom folder" };
        OutputCombo.SelectedIndex = (int)_prefs.OutputLocation;
        CustomFolderBox.Text = _prefs.CustomOutputFolder;
        ConflictCombo.ItemsSource = new[] { "Rename (name (1).ext)", "Overwrite", "Skip" };
        ConflictCombo.SelectedIndex = (int)_prefs.Defaults.ConflictPolicy;
        BatchBox.Value = _prefs.BatchWindowMs;
        ShowAfterBox.Value = _prefs.ShowProgressAfterMs;
        PdfMdCombineDiagramsCheck.IsChecked = _prefs.PdfMdCombineDiagrams;

        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32");
        ClassicMenuCheck.IsChecked = k is not null;

        RefreshEngines();
    }

    private void RefreshEngines()
    {
        var statuses = new EngineManager(_prefs).ProbeAll();
        var lines = statuses
            .Select(s => $"{(s.Available ? "[x]" : "[ ]")} {s.Name}\n      {s.Path ?? s.InstallHint}");
        EnginesText.Text = string.Join("\n", lines);

        var pdfMdReady = statuses.Any(s => s.Id == "pymupdf4llm" && s.Available);
        InstallPdfMdButton.IsVisible = !pdfMdReady && _pdfMdCts is null;
        PdfMdInstalledText.IsVisible = pdfMdReady;
    }

    private async void OnInstallPdfMdClick(object? sender, RoutedEventArgs e)
    {
        var mgr = new EngineManager(_prefs);
        var hasPython = mgr.ResolveUsablePython() is not null;
        var message = hasPython
            ? "DropShift will run:\n  python.exe -m pip install pymupdf4llm==2.3.*\n\nThen it will verify 'import pymupdf4llm', save the path, and update the right-click menu.\n\nContinue?"
            : "No usable Python was found.\nDropShift will install:\n  1. Python.Python.3.12 via winget\n  2. pymupdf4llm==2.3.* via pip\n\nThen it will verify 'import pymupdf4llm', save the path, and update the right-click menu.\n\nContinue?";

        if (!await ConfirmAsync("Install PDF to Markdown support", message)) return;

        _pdfMdCts = new CancellationTokenSource();
        InstallPdfMdButton.IsVisible = false;
        CancelPdfMdButton.IsVisible = true;
        PdfMdBar.IsVisible = true;
        PdfMdStatusText.Text = "Starting…";

        try
        {
            var progress = new Progress<string>(msg => PdfMdStatusText.Text = msg);
            var pythonExe = await Task.Run(() =>
                new EngineManager(_prefs).InstallPdfMdSupportAsync(msg => ((IProgress<string>)progress).Report(msg), _pdfMdCts.Token));

            _prefs = _prefs with { PdfMdPythonPath = pythonExe };
            SettingsStore.Save(_prefs);
            ContextMenuRegistrar.Apply(_prefs);
            PdfMdStatusText.Text = "Installed and enabled in the right-click menu.";
        }
        catch (OperationCanceledException)
        {
            PdfMdStatusText.Text = "Cancelled. The right-click menu was not changed.";
        }
        catch (Exception ex)
        {
            Log.Error("Install PDF to Markdown support failed", ex);
            PdfMdStatusText.Text = $"Failed: {ex.Message}\nLog: {Log.CurrentFile}";
        }
        finally
        {
            _pdfMdCts.Dispose();
            _pdfMdCts = null;
            CancelPdfMdButton.IsVisible = false;
            PdfMdBar.IsVisible = false;
            RefreshEngines();
        }
    }

    private void OnCancelPdfMdClick(object? sender, RoutedEventArgs e)
    {
        _pdfMdCts?.Cancel();
        CancelPdfMdButton.IsEnabled = false;
        PdfMdStatusText.Text = "Cancelling…";
    }

    private async Task<bool> ConfirmAsync(string title, string message)
    {
        var result = false;
        var dlg = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        var yes = new Button { Content = "Yes" };
        var no = new Button { Content = "No" };
        yes.Click += (_, _) => { result = true; dlg.Close(); };
        no.Click += (_, _) => { result = false; dlg.Close(); };

        dlg.Content = new StackPanel
        {
            Margin = new Avalonia.Thickness(20),
            Spacing = 14,
            Children =
            {
                new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new StackPanel
                {
                    Orientation = Avalonia.Layout.Orientation.Horizontal,
                    HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
                    Spacing = 8,
                    Children = { no, yes }
                }
            }
        };
        await dlg.ShowDialog(this);
        return result;
    }

    private void OnRecheckClick(object? sender, RoutedEventArgs e) => RefreshEngines();

    private async void OnBrowseClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Output folder", AllowMultiple = false });
        if (folders.Count > 0) CustomFolderBox.Text = folders[0].Path.LocalPath;
    }

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            var presets = _prefs.Presets
                .Select(p => p with { EnabledInMenu = _presetChecks[p.Id].IsChecked == true })
                .ToList();
            _prefs = _prefs with
            {
                Presets = presets,
                OutputLocation = (OutputLocationMode)Math.Max(0, OutputCombo.SelectedIndex),
                CustomOutputFolder = CustomFolderBox.Text ?? "",
                Defaults = _prefs.Defaults with { ConflictPolicy = (ConflictPolicy)Math.Max(0, ConflictCombo.SelectedIndex) },
                BatchWindowMs = (int)(BatchBox.Value ?? 400),
                ShowProgressAfterMs = (int)(ShowAfterBox.Value ?? 600),
                PdfMdCombineDiagrams = PdfMdCombineDiagramsCheck.IsChecked == true,
            };
            SettingsStore.Save(_prefs);
            ContextMenuRegistrar.SetClassicWindows11Menu(ClassicMenuCheck.IsChecked == true);
            ContextMenuRegistrar.Apply(_prefs);
            StatusText.Text = "Saved. The right-click menu was updated.";
        }
        catch (Exception ex) { Log.Error("save settings", ex); StatusText.Text = ex.Message; }
    }

    private void OnOpenDropClick(object? sender, RoutedEventArgs e)
    {
        new DropWindow().Show();
    }

    private void OnRemoveClick(object? sender, RoutedEventArgs e)
    {
        try { ContextMenuRegistrar.Remove(); StatusText.Text = "Right-click menu removed."; }
        catch (Exception ex) { Log.Error("remove menu", ex); StatusText.Text = ex.Message; }
    }

    private void OnRestartExplorerClick(object? sender, RoutedEventArgs e)
    {
        // Windows restarts the shell automatically after explorer.exe is killed.
        foreach (var p in Process.GetProcessesByName("explorer")) { try { p.Kill(); } catch { } }
        StatusText.Text = "Explorer restarted.";
    }
}
