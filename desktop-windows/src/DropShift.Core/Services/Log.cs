namespace DropShift.Core.Services;

/// <summary>Tiny file logger. The CLI has no console, so every failure must end up here.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static bool _cleaned;
    public static string CurrentFile => Path.Combine(AppPaths.LogDir, $"dropshift-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Error(string message, Exception? ex = null) => Write("ERROR", ex is null ? message : $"{message}: {ex}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDir);
                if (!_cleaned)
                {
                    _cleaned = true;
                    CleanupOldLogs();
                }
                File.AppendAllText(CurrentFile, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash a conversion */ }
    }

    internal static void CleanupOldLogs(string? logDir = null, int maxFiles = 20, int maxAgeDays = 14)
    {
        try
        {
            var dir = logDir ?? AppPaths.LogDir;
            if (!Directory.Exists(dir)) return;

            var cutoff = DateTime.UtcNow.AddDays(-maxAgeDays);
            var files = new DirectoryInfo(dir)
                .GetFiles("dropshift-*.log")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            var todayName = $"dropshift-{DateTime.Now:yyyyMMdd}.log";
            for (int i = 0; i < files.Count; i++)
            {
                var f = files[i];
                if (f.Name.Equals(todayName, StringComparison.OrdinalIgnoreCase)) continue;
                if (i >= maxFiles || f.LastWriteTimeUtc < cutoff)
                {
                    try { f.Delete(); } catch { }
                }
            }
        }
        catch { }
    }
}
