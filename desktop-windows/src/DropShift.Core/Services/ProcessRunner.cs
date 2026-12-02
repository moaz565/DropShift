using System.Diagnostics;
using System.Text;

namespace DropShift.Core.Services;

public sealed record ProcessResult(int ExitCode, string Tail);

public static class ProcessRunner
{
    /// <summary>
    /// Runs an external tool without a window. stdout AND stderr are drained continuously
    /// (the old version only read stderr after exit, which deadlocks ffmpeg). Only the last
    /// 30 lines are kept for error messages. Arguments go through ArgumentList, so no manual quoting.
    /// </summary>
    public static async Task<ProcessResult> RunAsync(
        string exe,
        IEnumerable<string> args,
        CancellationToken ct = default,
        Action<string>? onLine = null,
        string? workingDir = null)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            StandardErrorEncoding = Encoding.UTF8,
            StandardOutputEncoding = Encoding.UTF8
        };
        if (workingDir is not null) psi.WorkingDirectory = workingDir;
        foreach (var a in args) psi.ArgumentList.Add(a);

        var tail = new Queue<string>();
        void Capture(string? line)
        {
            if (line is null) return;
            lock (tail) { tail.Enqueue(line); while (tail.Count > 30) tail.Dequeue(); }
            onLine?.Invoke(line);
        }

        using var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        proc.OutputDataReceived += (_, e) => Capture(e.Data);
        proc.ErrorDataReceived += (_, e) => Capture(e.Data);
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        using var killOnCancel = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        proc.WaitForExit(); // makes sure the async readers have flushed

        string text;
        lock (tail) text = string.Join(Environment.NewLine, tail);
        return new ProcessResult(proc.ExitCode, text);
    }
}
