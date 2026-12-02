namespace DropShift.Cli;

/// <summary>
/// Small always-on-top progress window. Shown only when a job takes longer than ShowProgressAfterMs.
/// It polls the worker task on a timer (no cross-thread callbacks), supports Cancel, and closes itself.
/// </summary>
internal sealed class ProgressForm : Form
{
    private readonly Label _text = new() { AutoSize = false, Left = 16, Top = 16, Width = 392, Height = 38 };
    private readonly ProgressBar _bar = new() { Left = 16, Top = 60, Width = 392, Height = 18 };
    private readonly Button _cancel = new() { Text = "Cancel", Left = 328, Top = 90, Width = 80 };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 200 };
    private readonly Task _work;
    private readonly CancellationTokenSource? _cts;
    private readonly Func<(string Text, double? Fraction)> _poll;
    private readonly Func<bool> _succeeded;
    private readonly int _autoCloseSeconds;
    private int _remainingMs = -1;
    private bool _marquee;

    public static void Show(
        string title, Task work, CancellationTokenSource? cts,
        Func<(string Text, double? Fraction)> poll, Func<bool> succeeded, int autoCloseSeconds)
    {
        using var form = new ProgressForm(title, work, cts, poll, succeeded, autoCloseSeconds);
        Application.Run(form);
    }

    private ProgressForm(string title, Task work, CancellationTokenSource? cts,
        Func<(string Text, double? Fraction)> poll, Func<bool> succeeded, int autoCloseSeconds)
    {
        _work = work; _cts = cts; _poll = poll; _succeeded = succeeded; _autoCloseSeconds = autoCloseSeconds;

        Text = title;
        ClientSize = new Size(424, 126);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        Controls.AddRange(new Control[] { _text, _bar, _cancel });

        _bar.Style = ProgressBarStyle.Marquee;
        _marquee = true;
        _cancel.Click += (_, _) => { if (_work.IsCompleted) Close(); else RequestCancel(); };
        _timer.Tick += OnTick;
        Shown += (_, _) => _timer.Start();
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
            _cancel.Enabled = true; _cancel.Text = "Close";
            _remainingMs = _autoCloseSeconds * 1000;
        }
        _remainingMs -= _timer.Interval;
        if (_remainingMs <= 0) Close();
    }
}
