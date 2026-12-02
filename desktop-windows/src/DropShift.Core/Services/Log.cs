namespace DropShift.Core.Services;

/// <summary>Tiny file logger. The CLI has no console, so every failure must end up here.</summary>
public static class Log
{
    private static readonly object Gate = new();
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
                File.AppendAllText(CurrentFile, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch { /* logging must never crash a conversion */ }
    }
}
