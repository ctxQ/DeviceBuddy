using PulsePad;
using System.Windows;
using System.Windows.Threading;

namespace DeviceBuddy.Touchpad;

public enum TouchpadState { Off, Starting, Preview, Trial, Remote }

// Avalonia owns the application lifetime. WebView2, WPF, raw input, clipboard
// and the window picker stay on one STA, created only when a user opts in.
public sealed class TouchpadService : IPadHost, IDisposable
{
    private readonly object gate = new();
    private readonly Queue<Action> pending = new();
    private Thread? thread;
    private Dispatcher? ui;
    private volatile bool disposed;
    private volatile TouchpadState state;
    private MainWindow? panel;
    private EventWaitHandle? singleton;
    private RegisteredWaitHandle? listener;
    private bool enableWhenReady, showWhenReady;
    private readonly bool previewOnly;
    public TouchpadService(bool previewOnly=false) => this.previewOnly=previewOnly;

    public TouchpadState State => state;
    public event Action? StateChanged;
    public event Action<string>? Notification;
    public static bool HandleRecovery(string[] args) => RecoveryGuard.Handle(args);

    public void Show() => Post(() => Open(true));
    public void SetEnabled(bool enabled) => Post(() =>
    {
        if (enabled && !previewOnly) Open(false);
        else
        {
            enableWhenReady = false;
            panel?.Stop();
            CloseIfIdle();
        }
    });

    private void Post(Action command)
    {
        lock (gate)
        {
            if (disposed) return;
            if (ui!=null) { ui.BeginInvoke(command); return; }
            pending.Enqueue(command);
            if (thread!=null) return;
            thread = new Thread(Run) { Name="DeviceBuddy.Touchpad", IsBackground=true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    private void Run()
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        dispatcher.UnhandledException += (_,e) =>
        {
            e.Handled = true;
            dispatcher.BeginInvoke(() =>
            {
                panel?.CloseFromHost();
                Notify("触摸板模块已停止，请重新打开。");
            });
        };
        lock (gate)
        {
            if(disposed) return;
            ui=dispatcher;
            while(pending.TryDequeue(out var task)) dispatcher.BeginInvoke(task);
        }
        try { Dispatcher.Run(); }
        finally
        {
            ReleaseInstance();
            lock(gate) { ui=null; thread=null; }
        }
    }

    private void Publish(TouchpadState next)
    {
        if (state==next) return;
        state=next;
        if(!disposed) StateChanged?.Invoke();
    }
    private void Notify(string message)
    {
        if(!disposed) Notification?.Invoke(message);
    }
    void IPadHost.Notify(string message) => Notify(message);

    private void Open(bool show)
    {
        if (disposed) return;
        if (panel!=null)
        {
            if (show) { showWhenReady=true; Reveal(); }
            else if (panel.Ready) Enable();
            else enableWhenReady = true;
            return;
        }
        Publish(TouchpadState.Starting);
        // The standalone build also uses this event. Never let two controllers
        // compete for the same input or restore one another's routing changes.
        try
        {
            if (!previewOnly)
            {
                singleton = new(false, EventResetMode.AutoReset, @"Local\PulsePad.RemoteWindow.v11",out bool first);
                if(!first)
                {
                    ReleaseInstance();
                    Publish(TouchpadState.Off);
                    Notify("独立版旋音正在运行。请先从其托盘退出，再开启触摸板遥控。");
                    return;
                }
                listener=ThreadPool.RegisterWaitForSingleObject(singleton,(_,_)=>Show(),null,Timeout.Infinite,false);
            }
            showWhenReady=show;
            enableWhenReady=!show;
            var created=new MainWindow
            {
                Host=this, TrialOnly=previewOnly, ShowActivated=show, ShowInTaskbar=show, Opacity=show?1:0,
                Title=previewOnly?"触摸板预览 · 设备助手":"触摸板遥控 · 设备助手"
            };
            panel=created;
            created.Fallback.Text="正在打开触摸板遥控…";
            created.Closed+=(_,_)=>
            {
                if (panel!=created) return;
                panel=null;
                ReleaseInstance();
                Publish(TouchpadState.Off);
            };
            created.Show();
        }
        catch
        {
            panel?.CloseFromHost();
            ReleaseInstance();
            Publish(TouchpadState.Off);
            Notify("无法打开触摸板面板，请检查 WebView2 运行时。");
        }
    }

    private void ReleaseInstance()
    {
        listener?.Unregister(null);
        listener=null;
        singleton?.Dispose();
        singleton=null;
    }
    private void Reveal()
    {
        if(panel==null) return;
        panel.ShowInTaskbar=true;
        panel.Opacity=1;
        panel.RestoreWindow();
    }
    private void Enable()
    {
        if(panel is not {Ready:true} window) return;
        window.BeginRemote(true);
        if(!window.Remote) CloseIfIdle();
    }
    private void CloseIfIdle()
    {
        if(panel is {Remote:false} w && (!w.IsVisible || w.Opacity==0)) w.CloseFromHost();
    }
    void IPadHost.Ready()
    {
        var window=panel;
        window?.Dispatcher.BeginInvoke(() =>
        {
            if(disposed || panel!=window || window==null) return;
            if(!showWhenReady) { window.Hide(); window.Opacity=1; }
            Publish(TouchpadState.Preview);
            if(enableWhenReady) Enable();
            else CloseIfIdle();
        });
    }
    void IPadHost.Failed(string message)
    {
        var window=panel;
        Notify(message.Split('\n')[0]);
        window?.Dispatcher.BeginInvoke(() =>
        {
            if(panel==window) window?.CloseFromHost();
        });
    }
    void IPadHost.Changed(bool running,bool system,bool shortcut)
    {
        Publish(!running ? TouchpadState.Preview : system ? TouchpadState.Remote : TouchpadState.Trial);
        if (!running && !disposed) panel?.Dispatcher.BeginInvoke(CloseIfIdle);
        if (running && !shortcut) Notify("停止快捷键已被占用，可右击设备助手托盘关闭触摸板遥控。");
    }

    public void Dispose()
    {
        Thread? worker;
        lock(gate)
        {
            if(disposed) return;
            disposed=true;
            pending.Clear();
            worker=thread;
            if(ui!=null)
            {
                var dispatcher=ui;
                dispatcher.BeginInvoke(DispatcherPriority.Send, (Action)(() =>
                {
                    try { panel?.CloseFromHost(); }
                    finally { dispatcher.InvokeShutdown(); }
                }));
            }
        }
        if (worker!=Thread.CurrentThread) worker?.Join(TimeSpan.FromSeconds(5));
    }
}
