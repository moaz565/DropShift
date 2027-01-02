using Avalonia.Controls;
using Avalonia.Interactivity;
using DropShift.Core.Models;
using DropShift.Core.Services;

namespace DropShift.Desktop.Views;

public partial class OptionsWindow : Window
{
    private readonly string[] _files;
    private UserPreferences _prefs = SettingsStore.Load();
    private readonly IReadOnlyList<FormatTargetMeta> _targets;
    private CancellationTokenSource? _cts;
    private string? _missingWingetId;

    public OptionsWindow() : this(Array.Empty<string>()) { } // used by the XAML previewer

    public OptionsWindow(string[] files)
    {
        InitializeComponent();
        _files = files;

        FileSummaryText.Text = files.Length switch
        {
            0 => "DropShift",
            1 => Path.GetFileName(files[0]),
            _ => $"{files.Length} files selected"
        };

        _prefs = SettingsStore.Load();
        var engines = new EngineManager(_prefs);
        var gsAvailable = engines.ResolveGhostscript() is not null;

        // pdf-compress and pdf-md are offered only when their detect-only engines are installed.
        // For .ppt/.pptx, pdf-md additionally requires an Office engine (PowerPoint COM or LibreOffice).
        var allTargets = FormatRouter.GetValidTargets(files);
        var hasPresentation = files.Any(f => Path.GetExtension(f).ToLowerInvariant() is ".ppt" or ".pptx");
        var pdfMdAvailable = allTargets.Any(t => t.Id == "pdf-md")
            && engines.ResolvePdfMdPython() is not null
            && (!hasPresentation || engines.HasPresentationOfficeEngine());
        _targets = allTargets.Where(t =>
            (t.Id != "pdf-compress" || gsAvailable) &&
            (t.Id != "pdf-md" || pdfMdAvailable)).ToList();

        FormatCombo.ItemsSource = _targets.Select(t => t.Label).ToList();

        BitrateCombo.ItemsSource = new[] { "128", "192", "256", "320" };
        PdfCompressCombo.ItemsSource = new[] { "screen", "ebook", "printer" };
        ConflictCombo.ItemsSource = new[] { "Rename (name (1).ext)", "Overwrite", "Skip" };
        ApplyOptionsToControls(_prefs.Defaults);

        QualitySlider.PropertyChanged += (_, _) => RefreshLabels();
        ScaleSlider.PropertyChanged += (_, _) => RefreshLabels();
        CrfSlider.PropertyChanged += (_, _) => RefreshLabels();
        FormatCombo.SelectionChanged += (_, _) => OnTargetChanged();

        if (_targets.Count > 0) FormatCombo.SelectedIndex = 0;
        else StatusText.Text = "No conversions are available for this selection.";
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

    private void OnTargetChanged()
    {
        var id = CurrentTarget;
        if (!string.IsNullOrEmpty(id) && _prefs.LastOptionsByTarget.TryGetValue(id, out var saved))
            ApplyOptionsToControls(saved);
        else
            ApplyOptionsToControls(_prefs.Defaults);
        UpdatePanels();
    }

    private string CurrentTarget => FormatCombo.SelectedIndex >= 0 && FormatCombo.SelectedIndex < _targets.Count
        ? _targets[FormatCombo.SelectedIndex].Id : "";

    private void RefreshLabels()
    {
        QualityLabel.Text = $"Quality: {(int)QualitySlider.Value}%";
        ScaleLabel.Text = $"Size: {(int)ScaleSlider.Value}% of original";
        CrfLabel.Text = $"Quality (CRF {(int)CrfSlider.Value}, lower = better, bigger file)";
    }

    private void UpdatePanels()
    {
        var id = CurrentTarget;
        AudioPanel.IsVisible = id == "mp3";
        VideoPanel.IsVisible = id == "mp4-compressed";
        ImagePanel.IsVisible = id is "png" or "jpg" or "webp";
        ImageQualityRow.IsVisible = id is "jpg" or "webp";
        PdfCompressRow.IsVisible = id == "pdf-compress";
        PdfDpiRow.IsVisible = id is "pdf-pages-png" or "pdf-pages-jpg";
        PageRangeRow.IsVisible = id == "pdf-extract";
        WatermarkRow.IsVisible = id == "pdf-watermark";

        if (id == "pdf-compress")
        {
            var engines = new EngineManager(_prefs);
            if (engines.ResolveGhostscript() is null)
            {
                StatusText.Text = "Install Ghostscript from ghostscript.com to enable PDF compression.";
                ConvertButton.IsEnabled = false;
            }
            else
            {
                ConvertButton.IsEnabled = true;
                if (string.IsNullOrWhiteSpace(StatusText.Text) || StatusText.Text.Contains("Ghostscript"))
                    StatusText.Text = "";
            }
        }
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

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        if (_cts is not null) _cts.Cancel(); else Close();
    }

    private async void OnConvertClick(object? sender, RoutedEventArgs e)
    {
        var target = CurrentTarget;
        if (string.IsNullOrEmpty(target) || _files.Length == 0) { Close(); return; }

        var options = BuildOptions();
        var updatedMap = new Dictionary<string, ConversionOptions>(_prefs.LastOptionsByTarget, StringComparer.OrdinalIgnoreCase)
        {
            [target] = options with { OutputSuffix = "" }
        };
        _prefs = _prefs with
        {
            LastOptionsByTarget = updatedMap,
            Defaults = RememberCheck.IsChecked == true
                ? options with { PageRange = "", WatermarkText = "", OutputSuffix = "" }
                : _prefs.Defaults
        };
        try { SettingsStore.Save(_prefs); } catch (Exception ex) { Log.Error("save options", ex); }

        SetBusy(true);
        _cts = new CancellationTokenSource();
        try
        {
            var engine = new ConversionEngine(new EngineManager(_prefs));
            var progress = new Progress<ConversionProgress>(p =>
                StatusText.Text = $"{p.Stage}: {p.FileName}" + (p.Fraction is double f ? $" ({f:P0})" : ""));
            var results = await Task.Run(() => engine.ConvertAsync(_files, target, options, _prefs, progress, _cts.Token));

            var failed = results.Where(r => !r.Success).ToList();
            if (failed.Count == 0)
            {
                var warnings = results.Where(r => !string.IsNullOrWhiteSpace(r.WarningMessage))
                    .Select(r => r.WarningMessage!).Distinct().ToList();
                if (warnings.Count > 0)
                {
                    StatusText.Text = "Done. Note: " + string.Join(" ", warnings);
                    return;
                }
                Close();
                return;
            }

            StatusText.Text = string.Join("\n", failed.Select(f => f.ErrorMessage).Take(3));
            _missingWingetId = failed.FirstOrDefault(f => f.MissingEngineId is not null)?.MissingEngineId;
            InstallButton.IsVisible = _missingWingetId is not null;
        }
        catch (Exception ex)
        {
            Log.Error("Options window conversion failed", ex);
            StatusText.Text = ex.Message;
        }
        finally
        {
            _cts?.Dispose(); _cts = null;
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

    private void SetBusy(bool busy)
    {
        Bar.IsVisible = busy;
        ConvertButton.IsEnabled = !busy;
        FormatCombo.IsEnabled = !busy;
    }
}
