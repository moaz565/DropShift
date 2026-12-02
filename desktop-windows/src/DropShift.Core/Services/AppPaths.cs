namespace DropShift.Core.Services;

public static class AppPaths
{
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static string SettingsDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DropShift");
    public static string SettingsFile => Path.Combine(SettingsDir, "settings.json");
    public static string DataDir => Path.Combine(Local, "DropShift");
    public static string LogDir => Path.Combine(DataDir, "logs");
    public static string EnginesRoot => Path.Combine(DataDir, "engines");
    public static string LibreOfficeProfile => Path.Combine(DataDir, "lo-profile");

    /// <summary>Folder that contains DropShift.Cli.exe and DropShift.App.exe (they are published side by side).</summary>
    public static string InstallDir => Path.GetFullPath(AppContext.BaseDirectory).TrimEnd('\\', '/');
    public static string CliExe => Path.Combine(InstallDir, "DropShift.Cli.exe");
    public static string AppExe => Path.Combine(InstallDir, "DropShift.App.exe");
}
