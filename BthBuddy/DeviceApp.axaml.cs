using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace BthBuddy;

public partial class DeviceApp : Application
{
    private static Action<IClassicDesktopStyleApplicationLifetime> _ready;
    internal static int Start(Action<IClassicDesktopStyleApplicationLifetime> ready)
    {
        _ready = ready;
        return AppBuilder.Configure<DeviceApp>().UsePlatformDetect()
            .StartWithClassicDesktopLifetime(Array.Empty<string>(), ShutdownMode.OnExplicitShutdown);
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        DesktopIsland.Install();
    }

    public override void OnFrameworkInitializationCompleted()
    {
        base.OnFrameworkInitializationCompleted();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                Program.LogError(e.Exception);
                e.Handled = true;
            };
            _ready(desktop);
        }
    }

    internal static void Quit() => (Current.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
}
