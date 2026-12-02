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

        using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32");
        ClassicMenuCheck.IsChecked = k is not null;

        RefreshEngines();
    }

    private void RefreshEngines()
    {
        var lines = new EngineManager(_prefs).ProbeAll()
            .Select(s => $"{(s.Available ? "[x]" : "[ ]")} {s.Name}\n      {s.Path ?? s.InstallHint}");
        EnginesText.Text = string.Join("\n", lines);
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
