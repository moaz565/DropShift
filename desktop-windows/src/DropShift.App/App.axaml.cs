using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using DropShift.Desktop.Views;

namespace DropShift.Desktop;

public sealed class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = StartupState.Mode switch
            {
                "options" => new OptionsWindow(StartupState.Files.ToArray()),
                "drop" => new DropWindow(),
                _ => new SettingsWindow()
            };
        }
        base.OnFrameworkInitializationCompleted();
    }
}
