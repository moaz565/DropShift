using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using DropShift.Core.Models;
using DropShift.Core.Services;

namespace DropShift.Desktop.Views;

public partial class DropWindow : Window
{
    private readonly List<string> _files = new();
    private UserPreferences _prefs = SettingsStore.Load();
    private IReadOnlyList<FormatTargetMeta> _targets = Array.Empty<FormatTargetMeta>();
    private CancellationTokenSource? _cts;
    private string? _missingWingetId;
    private string? _lastOutputPath;
    private bool? _pdfMdAvailable;

    public DropWindow()
    {
        InitializeComponent();

        BitrateCombo.ItemsSource = new[] { "128", "192", "256", "320" };
        PdfCompressCombo.ItemsSource = new[] { "screen", "ebook", "printer" };
        ConflictCombo.ItemsSource = new[] { "Rename (name (1).ext)", "Overwrite", "Skip" };
        OutputCombo.ItemsSource = new[] { "Same folder as each original", "'converted' subfolder", "Custom folder" };

        OutputCombo.SelectedIndex = (int)_prefs.OutputLocation;
        CustomFolderBox.Text = _prefs.CustomOutputFolder;
        CustomFolderRow.IsVisible = _prefs.OutputLocation == OutputLocationMode.CustomFolder;
        ApplyOptionsToControls(_prefs.Defaults);

        OutputCombo.SelectionChanged += (_, _) =>
            CustomFolderRow.IsVisible = OutputCombo.SelectedIndex == (int)OutputLocationMode.CustomFolder;
        QualitySlider.PropertyChanged += (_, _) => RefreshLabels();
        ScaleSlider.PropertyChanged += (_, _) => RefreshLabels();
        CrfSlider.PropertyChanged += (_, _) => RefreshLabels();
        FormatCombo.SelectionChanged += (_, _) => OnTargetChanged();

        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        KeyDown += OnWindowKeyDown;
    }

    private string CurrentTarget => FormatCombo.SelectedIndex >= 0 && FormatCombo.SelectedIndex < _targets.Count
        ? _targets[FormatCombo.SelectedIndex].Id : "";

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = e.Data.Contains(DataFormats.Files) ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var items = e.Data.GetFiles();
        if (items is null) return;
        var paths = items.Select(i => i.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p))!;
        AddFiles(paths!);
    }

    private async void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.V && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            e.Handled = true;
            await PasteFromClipboardAsync();
        }
    }

    private async void OnPasteClick(object? sender, RoutedEventArgs e) => await PasteFromClipboardAsync();

    private async Task PasteFromClipboardAsync()
    {
        var clip = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clip is null) return;

        try
        {
            var data = await clip.GetDataAsync(DataFormats.Files);
            if (data is IEnumerable<IStorageItem> items)
            {
                AddFiles(items.Select(i => i.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p))!);
                return;
            }
        }
        catch { }

        try
        {
            var text = await clip.GetTextAsync();
            if (!string.IsNullOrWhiteSpace(text))
            {
                var lines = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(l => l.Trim().Trim('"'))
                    .Where(File.Exists);
                AddFiles(lines);
            }
        }
        catch { }
    }

    private async void OnAddFilesClick(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Select files to convert",
            AllowMultiple = true
        });
        AddFiles(files.Select(f => f.TryGetLocalPath()).Where(p => !string.IsNullOrWhiteSpace(p))!);
    }

    private async void OnBrowseOutputClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Output folder", AllowMultiple = false });
        if (folders.Count > 0) CustomFolderBox.Text = folders[0].Path.LocalPath;
    }

    private void OnClearClick(object? sender, RoutedEventArgs e)
    {
        _files.Clear();
        RefreshFileList();
    }

    private void AddFiles(IEnumerable<string> paths)
    {
        bool added = false;
        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var full = Path.GetFullPath(raw);
            if (!File.Exists(full)) continue;
            if (!_files.Any(f => f.Equals(full, StringComparison.OrdinalIgnoreCase)))
            {
                _files.Add(full);
                added = true;
            }
        }
        if (added) RefreshFileList();
    }

    private void RefreshFileList()
    {
        FileListPanel.Children.Clear();
        ClearButton.IsEnabled = _files.Count > 0;
        ShowInFolderButton.IsVisible = false;

        if (_files.Count == 0)
        {
            FileListPanel.Children.Add(new TextBlock
            {
                Text = "No files added yet.",
                Opacity = 0.6,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Avalonia.Thickness(0, 24)
            });
        }
        else
        {
            foreach (var file in _files)
            {
                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = Path.GetFileName(file), FontWeight = Avalonia.Media.FontWeight.Medium });
                info.Children.Add(new TextBlock { Text = Path.GetDirectoryName(file) ?? "", FontSize = 11, Opacity = 0.65 });
                Grid.SetColumn(info, 0);

                var removeBtn = new Button { Content = "×", Padding = new Avalonia.Thickness(8, 2), Margin = new Avalonia.Thickness(8, 0, 0, 0) };
                var captured = file;
                removeBtn.Click += (_, _) => { _files.Remove(captured); RefreshFileList(); };
                Grid.SetColumn(removeBtn, 1);

                row.Children.Add(info);
                row.Children.Add(removeBtn);
                FileListPanel.Children.Add(row);
            }
        }

        var prevTarget = CurrentTarget;
        var engines = new EngineManager(_prefs);
        var gsAvailable = engines.ResolveGhostscript() is not null;
        var allTargets = FormatRouter.GetValidTargets(_files);
        var pdfMdAvailable = false;
        if (allTargets.Any(t => t.Id == "pdf-md"))
        {
            var hasPresentation = _files.Any(f => Path.GetExtension(f).ToLowerInvariant() is ".ppt" or ".pptx");
            _pdfMdAvailable ??= engines.ResolvePdfMdPython() is not null;
            pdfMdAvailable = _pdfMdAvailable.Value && (!hasPresentation || engines.HasPresentationOfficeEngine());
        }
        _targets = allTargets.Where(t =>
            (t.Id != "pdf-compress" || gsAvailable) &&
            (t.Id != "pdf-md" || pdfMdAvailable)).ToList();
        FormatCombo.ItemsSource = _targets.Select(t => t.Label).ToList();

        if (_targets.Count > 0)
        {
            var idx = _targets.ToList().FindIndex(t => t.Id == prevTarget);
            FormatCombo.SelectedIndex = idx >= 0 ? idx : 0;
            ConvertButton.IsEnabled = true;
            StatusText.Text = "";
        }
        else
        {
            FormatCombo.SelectedIndex = -1;
            ConvertButton.IsEnabled = false;
            StatusText.Text = _files.Count == 0 ? "" : "No common conversion target for this mix of files.";
        }
        OnTargetChanged();
    }

    private void ApplyOptionsToControls(ConversionOptions o)
    {
        BitrateCombo.SelectedItem = o.AudioBitrateKbps.ToString();
        if (BitrateCombo.SelectedIndex < 0) BitrateCombo.SelectedIndex = 1;
        PdfCompressCombo.SelectedItem = o.PdfCompression;
        if (PdfCompressCombo.SelectedIndex < 0) PdfCompressCombo.SelectedIndex = 1;
        ConflictCombo.SelectedIndex = (int)o.ConflictPolicy;
        CrfSlider.Value = o.VideoCrf;
        MaxWidthBox.Value = o.VideoMaxWidth ?? 0;
        QualitySlider.Value = o.ImageQuality;
        ScaleSlider.Value = o.ImageScalePercent;
        DpiBox.Value = o.PdfDpi;
        PageRangeBox.Text = o.PageRange;
        WatermarkBox.Text = o.WatermarkText;
        RefreshLabels();
    }

    private void RefreshLabels()
    {
        QualityLabel.Text = $"Quality: {(int)QualitySlider.Value}%";
        ScaleLabel.Text = $"Size: {(int)ScaleSlider.Value}% of original";
        CrfLabel.Text = $"Quality (CRF {(int)CrfSlider.Value}, lower = better, bigger file)";
    }

    private void OnTargetChanged()
    {
        var id = CurrentTarget;
        if (!string.IsNullOrEmpty(id) && _prefs.LastOptionsByTarget.TryGetValue(id, out var saved))
            ApplyOptionsToControls(saved);
        else
            ApplyOptionsToControls(_prefs.Defaults);

        AudioPanel.IsVisible = id == "mp3";
        VideoPanel.IsVisible = id == "mp4-compressed";
        ImagePanel.IsVisible = id is "png" or "jpg" or "webp";
        ImageQualityRow.IsVisible = id is "jpg" or "webp";
        PdfCompressRow.IsVisible = id == "pdf-compress";
        PdfDpiRow.IsVisible = id is "pdf-pages-png" or "pdf-pages-jpg";
        PageRangeRow.IsVisible = id == "pdf-extract";
        WatermarkRow.IsVisible = id == "pdf-watermark";
    }

    private ConversionOptions BuildOptions()
    {
        int width = (int)(MaxWidthBox.Value ?? 0);
        return _prefs.Defaults with
        {
            AudioBitrateKbps = int.TryParse(BitrateCombo.SelectedItem?.ToString(), out var br) ? br : _prefs.Defaults.AudioBitrateKbps,
            VideoCrf = (int)CrfSlider.Value,
            VideoMaxWidth = width > 0 ? width : null,
            ImageQuality = (int)QualitySlider.Value,
            ImageScalePercent = (int)ScaleSlider.Value,
            PdfCompression = PdfCompressCombo.SelectedItem?.ToString() ?? "ebook",
            PdfDpi = (int)(DpiBox.Value ?? 150),
            PageRange = PageRangeBox.Text ?? "",
            WatermarkText = WatermarkBox.Text ?? "",
            ConflictPolicy = (ConflictPolicy)Math.Max(0, ConflictCombo.SelectedIndex),
        };
    }

    private async void OnConvertClick(object? sender, RoutedEventArgs e)
    {
        var target = CurrentTarget;
        if (string.IsNullOrEmpty(target) || _files.Count == 0) return;

        var options = BuildOptions();
        var updatedMap = new Dictionary<string, ConversionOptions>(_prefs.LastOptionsByTarget, StringComparer.OrdinalIgnoreCase)
        {
            [target] = options with { OutputSuffix = "" }
        };
        var runPrefs = _prefs with
        {
            LastOptionsByTarget = updatedMap,
            OutputLocation = (OutputLocationMode)Math.Max(0, OutputCombo.SelectedIndex),
            CustomOutputFolder = CustomFolderBox.Text ?? ""
        };
        _prefs = runPrefs;
        try { SettingsStore.Save(_prefs); } catch (Exception ex) { Log.Error("save drop options", ex); }

        SetBusy(true);
        ShowInFolderButton.IsVisible = false;
        _lastOutputPath = null;
        _cts = new CancellationTokenSource();
        try
        {
            var engine = new ConversionEngine(new EngineManager(_prefs));
            var progress = new Progress<ConversionProgress>(p =>
            {
                StatusText.Text = $"{p.Stage}: [{p.FileIndex}/{p.FileCount}] {p.FileName}";
                if (p.Fraction is double f) { Bar.IsIndeterminate = false; Bar.Value = f * 100; }
                else Bar.IsIndeterminate = true;
            });
            var results = await Task.Run(() => engine.ConvertAsync(_files.ToArray(), target, options, runPrefs, progress, _cts.Token));

            var ok = results.FirstOrDefault(r => r.Success && !string.IsNullOrEmpty(r.OutputPath));
            _lastOutputPath = ok?.OutputPath;
            ShowInFolderButton.IsVisible = _lastOutputPath is not null;

            var failed = results.Where(r => !r.Success).ToList();
            if (failed.Count == 0)
            {
                var warnings = results.Where(r => !string.IsNullOrWhiteSpace(r.WarningMessage))
                    .Select(r => r.WarningMessage!).Distinct().ToList();
                StatusText.Text = $"Done! Converted {results.Count} {(results.Count == 1 ? "file" : "files")}."
                    + (warnings.Count > 0 ? "\nNote: " + string.Join(" ", warnings) : "");
            }
            else
            {
                StatusText.Text = ConversionEngine.FormatFailureSummary(results, Log.CurrentFile, 3);
                _missingWingetId = failed.FirstOrDefault(f => f.MissingEngineId is not null)?.MissingEngineId;
                InstallButton.IsVisible = _missingWingetId is not null;
            }
        }
        catch (Exception ex)
        {
            Log.Error("Drop window conversion failed", ex);
            StatusText.Text = ex.Message;
        }
        finally
        {
            _cts?.Dispose();
            _cts = null;
            SetBusy(false);
        }
    }

    private async void OnInstallClick(object? sender, RoutedEventArgs e)
    {
        if (_missingWingetId is null) return;
        SetBusy(true);
        StatusText.Text = $"Installing {_missingWingetId} with winget…";
        try
        {
            await new EngineManager(_prefs).InstallViaWingetAsync(_missingWingetId);
            StatusText.Text = "Installed. Press Convert again.";
            InstallButton.IsVisible = false;
        }
        catch (Exception ex) { Log.Error("winget install", ex); StatusText.Text = ex.Message; }
        finally { SetBusy(false); }
    }

    private void OnShowInFolderClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastOutputPath)) return;
        try
        {
            var args = File.Exists(_lastOutputPath) ? $"/select,\"{_lastOutputPath}\"" : $"\"{Path.GetDirectoryName(_lastOutputPath) ?? _lastOutputPath}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch { }
    }

    private void OnCancelOrCloseClick(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null) _cts.Cancel(); else Close();
    }

    private void SetBusy(bool busy)
    {
        Bar.IsVisible = busy;
        ConvertButton.IsEnabled = !busy && _targets.Count > 0;
        ClearButton.IsEnabled = !busy && _files.Count > 0;
        CancelButton.Content = busy ? "Cancel" : "Close";
    }
}
