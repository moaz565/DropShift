using System.Diagnostics;

namespace DropShift.Cli;

/// <summary>
/// Small always-on-top progress window. Shown only when a job takes longer than ShowProgressAfterMs.
/// It polls the worker task on a timer (no cross-thread callbacks), supports Cancel, and closes itself.
/// </summary>
internal sealed class ProgressForm : Form
{
    private readonly Label _text = new() { AutoSize = false, Left = 16, Top = 16, Width = 392, Height = 38 };
    private readonly ProgressBar _bar = new() { Left = 16, Top = 60, Width = 392, Height = 18 };
    private readonly Button _showInFolder = new() { Text = "Show in folder", Left = 204, Top = 90, Width = 116, Visible = false };
    private readonly Button _cancel = new() { Text = "Cancel", Left = 328, Top = 90, Width = 80 };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly Task _work;
    private readonly CancellationTokenSource? _cts;
    private readonly Func<(string Text, double? Fraction)> _poll;
    private readonly Func<bool> _succeeded;
    private readonly Func<string?>? _getOutputPath;
    private readonly int _autoCloseSeconds;
    private int _remainingMs = -1;
    private bool _marquee;
    private string? _resolvedOutputPath;

    public static void Show(
        string title, Task work, CancellationTokenSource? cts,
        Func<(string Text, double? Fraction)> poll, Func<bool> succeeded, int autoCloseSeconds,
        Func<string?>? getOutputPath = null)
    {
        using var form = new ProgressForm(title, work, cts, poll, succeeded, autoCloseSeconds, getOutputPath);
        Application.Run(form);
    }

    private ProgressForm(string title, Task work, CancellationTokenSource? cts,
        Func<(string Text, double? Fraction)> poll, Func<bool> succeeded, int autoCloseSeconds,
        Func<string?>? getOutputPath)
    {
        _work = work; _cts = cts; _poll = poll; _succeeded = succeeded; _autoCloseSeconds = autoCloseSeconds; _getOutputPath = getOutputPath;

        Text = title;
        Icon = LoadAppIcon();
        ClientSize = new Size(424, 126);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        Controls.AddRange(new Control[] { _text, _bar, _showInFolder, _cancel });

        _bar.Style = ProgressBarStyle.Marquee;
        _marquee = true;
        _showInFolder.Click += (_, _) =>
        {
            RevealInExplorer(_resolvedOutputPath);
            Close();
        };
        _cancel.Click += (_, _) => { if (_work.IsCompleted) Close(); else RequestCancel(); };
        _timer.Tick += OnTick;
        Shown += (_, _) => _timer.Start();
    }

    internal static Icon? LoadAppIcon()
    {
        try
        {
            var exe = Environment.ProcessPath;
            return !string.IsNullOrEmpty(exe) && File.Exists(exe) ? Icon.ExtractAssociatedIcon(exe) : null;
        }
        catch { return null; }
    }

    private static void RevealInExplorer(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            var args = File.Exists(path) ? $"/select,\"{path}\"" : $"\"{Path.GetDirectoryName(path) ?? path}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", args) { UseShellExecute = true });
        }
        catch { }
    }

    private void RequestCancel()
    {
        _cts?.Cancel();
        _cancel.Enabled = false;
        _text.Text = "Cancelling…";
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_work.IsCompleted) { e.Cancel = true; RequestCancel(); } // closing the window = cancel, then we close when the worker stops
        base.OnFormClosing(e);
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!_work.IsCompleted)
        {
            var (text, fraction) = _poll();
            if (_cancel.Enabled) _text.Text = text;
            if (fraction is double f)
            {
                if (_marquee) { _bar.Style = ProgressBarStyle.Continuous; _marquee = false; }
                _bar.Value = Math.Clamp((int)(f * 100), 0, 100);
            }
            else if (!_marquee) { _bar.Style = ProgressBarStyle.Marquee; _marquee = true; }
            return;
        }

        if (_remainingMs < 0)
        {
            if (_autoCloseSeconds <= 0 || !_succeeded()) { Close(); return; }
            _text.Text = "Done ✓";
            _bar.Style = ProgressBarStyle.Continuous; _marquee = false; _bar.Value = 100;
            _resolvedOutputPath = _getOutputPath?.Invoke();
            _showInFolder.Visible = !string.IsNullOrWhiteSpace(_resolvedOutputPath) && (File.Exists(_resolvedOutputPath) || Directory.Exists(Path.GetDirectoryName(_resolvedOutputPath)));
            _cancel.Enabled = true; _cancel.Text = "Close";
            _remainingMs = _autoCloseSeconds * 1000;
        }
        _remainingMs -= _timer.Interval;
        if (_remainingMs <= 0) Close();
    }
}
