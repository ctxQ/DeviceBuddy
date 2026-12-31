using System.Runtime.CompilerServices;
using System.Windows;

[assembly: InternalsVisibleTo("PulsePad.Checks")]
namespace PulsePad;

public partial class App : Application
{
    private EventWaitHandle? showEvent;
    private RegisteredWaitHandle? showRegistration;
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if(RecoveryGuard.Handle(e.Args)){Shutdown();return;}
        showEvent=new(false,EventResetMode.AutoReset,@"Local\PulsePad.RemoteWindow.v11",out bool first);
        if(!first) { showEvent.Set();Shutdown();return; }
        var background=e.Args.Contains("--background");
        var window=new MainWindow {StartInTray=background, ShowActivated=!background, Opacity=background?0:1};
        MainWindow=window;
        showRegistration=ThreadPool.RegisterWaitForSingleObject(showEvent,
            (_,_)=>Dispatcher.BeginInvoke(window.RestoreWindow),null,Timeout.Infinite,false);
        window.Show();
    }
    protected override void OnExit(ExitEventArgs e)
    {
        showRegistration?.Unregister(null);
        showEvent?.Dispose();
        base.OnExit(e);
    }
}
