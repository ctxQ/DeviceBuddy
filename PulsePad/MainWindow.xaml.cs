using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;

namespace PulsePad;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer pulse = new() { Interval = TimeSpan.FromMilliseconds(65) };
    private readonly Audio audio = new();
    private readonly Media media = new();
    private readonly Gesture gesture = new();
    private readonly PadRouting routing=new(new WindowsPadParameters(),RecoveryGuard.Start);
    private Tray? tray;
    private bool beginning, stopping;
    private long lastCheck, lastGuard, acceptFrom;
    private string reason="";
    internal bool Remote => routing.Running;
    internal event Action<Intent>? PreviewIntent;
    internal bool ReceivingBackground => raw?.Background==true;
    internal int BackgroundFrames => raw?.BackgroundFrames ?? 0;
    internal bool TrialOnly {get; init;}
    internal bool StartInTray {get; init;}
    internal IPadHost? Host {get; init;}
    private bool hostClosing;
    internal void CloseFromHost() { hostClosing=true; Close(); }
    private RawTouch? raw;
    private HwndSource? source;
    private bool closing, systemMode, busy, contact, waitForLift;
    private long lastFrame, lastPoll, lastAction;
    private long lastVisual;
    private Frame? lastShown;
    private long? stalledAt;
    private double remainder;
    internal bool Ready { get; private set; }
    internal bool SystemMode => systemMode;
    internal bool PadReady => raw?.Registered==true && raw.Device!=null;
    internal string StartupStage { get; private set; }="Start";

    public MainWindow()
    {
        InitializeComponent();
        if (SystemParameters.WorkArea.Height < Height) Height = SystemParameters.WorkArea.Height-10;
        if (SystemParameters.WorkArea.Width < Width) Width = SystemParameters.WorkArea.Width-10;
        Loaded += Load;
        pulse.Tick += Tick;
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)ClearContacts();};
        Deactivated+=(_,_)=>{if(!Remote)ClearContacts();};
        StateChanged += (_,_) => {
            if(WindowState==WindowState.Minimized && Remote && tray!=null) Hide();
        };
        Closing += (_,e) =>
        {
            if(Host!=null && !hostClosing && Remote && systemMode)
            {
                e.Cancel=true;
                if(editingGestures){SetEditing(false);Send(new {type="dismiss"});}
                Hide();
                return;
            }
            Stop();
        };
        Closed += (_,_) => Shutdown();
        PreviewKeyDown += KeyboardEvent;
        Dispatcher.UnhandledException += Emergency;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd,int attribute,ref int value,int size);
    private static string ReadResource(string name)
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("PulsePad."+name);
        using var reader = new StreamReader(s!);
        return reader.ReadToEnd();
    }

    private async void Load(object sender, RoutedEventArgs e)
    {
        Loaded -= Load;
        gesture.Profile=GestureProfile.Load(ProfilePath,out profileError);
        try
        {
            source=(HwndSource)PresentationSource.FromVisual(this);
            int dark=1;
            DwmSetWindowAttribute(source.Handle,20,ref dark,4);
            raw=new(source);
            tray=new Tray(source,RestoreWindow,()=>BeginRemote(true),()=>Stop(),()=>Close(),Host);
            Microsoft.Win32.SystemEvents.SessionSwitch+=SessionChanged;
            raw.Changed+=DeviceChanged;
            raw.Received+=OnFrame;
            DeviceChanged();
            var location = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Host==null?"PulsePad":"BthBuddy", Host==null?"WebView":"TouchpadWebView");
            StartupStage="WebView2 environment";
            var env = await CoreWebView2Environment.CreateAsync(null,location);
            if(closing) return;
            StartupStage="WebView2 controller";
            await Web.EnsureCoreWebView2Async(env);
            if(closing) return;
            var view=Web.CoreWebView2;
            var settings=view.Settings;
            settings.AreDevToolsEnabled=false;
            settings.AreHostObjectsAllowed=false;
            settings.IsZoomControlEnabled=false;
            settings.IsPinchZoomEnabled=false;
            settings.AreBrowserAcceleratorKeysEnabled=false;
            settings.AreDefaultContextMenusEnabled=false;
            settings.IsStatusBarEnabled=false;
            settings.IsSwipeNavigationEnabled=false;
            bool initial=true;
            view.NavigationStarting += (_,a)=>{
                StartupStage="Navigation "+a.Uri[..Math.Min(32,a.Uri.Length)];
                if(!initial || (a.Uri!="about:blank" && !a.Uri.StartsWith("data:text/html",StringComparison.OrdinalIgnoreCase))) a.Cancel=true;
                initial=false;
            };
            view.NavigationCompleted += (_,a)=> StartupStage+=" / "+a.WebErrorStatus.ToString();
            view.NewWindowRequested += (_,a)=>a.Handled=true;
            view.PermissionRequested += (_,a)=>a.State=CoreWebView2PermissionState.Deny;
            view.ProcessFailed += (_,_) => { if(!closing) Fail("界面进程已停止。请重新打开旋音。"); };
            view.WebMessageReceived+=Message;
            var page=ReadResource("Desktop.html").Replace("/*PAD_CSS*/",ReadResource("Pad.css"))
                .Replace("/*TRAILS_JS*/",ReadResource("Trails.js")).Replace("/*CONTROLS_JS*/",ReadResource("Controls.js"));
            StartupStage="Loading";
            view.NavigateToString(page);
            stalledAt=Environment.TickCount64+15000;
            pulse.Start();
        }
        catch(Exception ex)
        {
            if(!closing) Fail("无法启动界面。请检查 WebView2 运行时。\n"+ex.Message);
        }
    }

    private void Emergency(object sender, DispatcherUnhandledExceptionEventArgs e) => routing.Stop();
    private void SessionChanged(object sender,Microsoft.Win32.SessionSwitchEventArgs e)
    {
        if(e.Reason is Microsoft.Win32.SessionSwitchReason.SessionLock or Microsoft.Win32.SessionSwitchReason.RemoteDisconnect
            or Microsoft.Win32.SessionSwitchReason.ConsoleDisconnect or Microsoft.Win32.SessionSwitchReason.SessionLogoff)
            Dispatcher.BeginInvoke(()=>Stop("会话切换，已停止后台遥控"));
    }

    internal void RestoreWindow()
    {
        if(closing)return;
        Show();
        WindowState=WindowState.Normal;
        Activate();
        UpdateState();
        if(systemMode)_=Poll();
    }
    private void Fail(string message)
    {
        Ready=false;
        Stop();
        pulse.Stop();
        Web.Visibility=Visibility.Collapsed;
        Opacity=1;
        if(!IsVisible && !closing)Show();
        Fallback.Text=message;
        Fallback.Visibility=Visibility.Visible;
        Host?.Failed(message);
    }
    private void Shutdown()
    {
        closing=true;
        CancelShot();
        Ready=false;
        pulse.Stop();
        Dispatcher.UnhandledException-=Emergency;
        Microsoft.Win32.SystemEvents.SessionSwitch-=SessionChanged;
        routing.Stop();
        tray?.Dispose();
        raw?.Dispose();
        audio.Dispose();
        Web.Dispose();
    }
    private void DeviceChanged()
    {
        ClearContacts();
        if(Remote)Stop("触摸板连接发生变化");
        reason=routing.Availability();
        gesture.WidthMm = raw?.Device?.WidthMm is > 20 and < 500 ? raw.Device.WidthMm.Value : 120;
        gesture.HeightMm = raw?.Device?.HeightMm is > 15 and < 400 ? raw.Device.HeightMm.Value : 78;
        UpdateState();
    }
    private void Send(object data)
    {
        if (!Ready||closing) return;
        try { Web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(data)); }
        catch(Exception ex) when(ex is InvalidOperationException or COMException)
        { Fail("界面连接已中断，请重新打开旋音。"); }
    }

    private void Info(string text, bool clear=false)=>Send(new {type="feedback",text,clear});
    private void UpdateState()
    {
        if(!Ready) return;
        var pad=raw?.Device;
        var device=!PadReady?"触摸板不可用":raw!.Maximum>0?$"已识别 {raw.Maximum} 点触摸板":"触摸板已识别";
        string description=pad==null?"可用鼠标在画面中试画":
            $"HID  {pad.Vendor:X4} : {pad.Product:X4}\n坐标  {pad.Slots[0].X.Max} × {pad.Slots[0].Y.Max}\n"+
            (pad.WidthMm.HasValue && pad.HeightMm.HasValue?$"尺寸  {pad.WidthMm:F1} × {pad.HeightMm:F1} mm\n":"")+
            $"单指压力  {(pad.Pressure?"已上报":"未上报")}    总受力  {(pad.Force.HasValue?"已上报":"未上报")}\n"+
            $"接触面积  {(pad.Area?"已上报":"未上报")}    按键  {(pad.Click.HasValue?"已上报":"未上报")}";
        Send(new { type="state", hosted=Host!=null, system=systemMode,remote=Remote, shortcut=tray?.HasShortcut==true, device, description,ready=PadReady,
            reason=Host!=null && TrialOnly?"示例模式只显示光轨，不接管触摸板。":reason,
            widthMm=pad?.WidthMm,heightMm=pad?.HeightMm,ratio=pad?.Ratio??1.55,maximum=raw?.Maximum??0,gain=gesture.Profile.Gain,
            volume=audio.Level, muted=audio.Muted, title=media.Title,artist=media.Artist,
            playing=media.Playing,session=media.Available,time=media.Position,duration=media.Duration,canSeek=media.CanSeek });
    }

    private async void Message(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (closing) return;
        if(!Ready) StartupStage+=" / Message from "+e.Source[..Math.Min(32,e.Source.Length)];
        if(e.Source!="about:blank") return;
        try
        {
            using var payload=JsonDocument.Parse(e.WebMessageAsJson);
            var obj=payload.RootElement;
            if(Ready && HandleProfile(obj)) return;
            if(!obj.TryGetProperty("action",out var name) || !obj.TryGetProperty("value",out var arg) ||
                !arg.TryGetDouble(out var value) || !double.IsFinite(value)) return;
            var action=name.GetString();
            if (action=="ready")
            {
                if(Ready)return;
                Ready=true;
                SendProfile();
                Fallback.Visibility=Visibility.Collapsed;
                UpdateState();
                if(Host!=null)
                {
                    Host.Ready();
                    if(Opacity>0) Send(new{type="intro"});
                }
                else if(StartInTray) _=Dispatcher.BeginInvoke(()=>
                {
                    if(closing)return;
                    BeginRemote(true);
                    if(Remote && systemMode)
                    {
                        Hide();
                        tray?.Notify("遥控已开启，可在「手势设置」中更改操作。"+(tray.HasShortcut?"按 Ctrl+Alt+F10 停止遥控。":"右击此图标可停止遥控。"));
                    }
                    Opacity=1;
                });
                else if(!TrialOnly)Send(new{type="intro"});
                return;
            }
            if(!Ready || !IsActive) return;
            if(action=="escape"){Stop();return;}
            if(action=="capture")
            {
                if(Remote && systemMode)Stop();
                else BeginRemote(true);
                return;
            }
            if(action=="space") { if(Remote)Stop();else BeginRemote(false);return; }

            if(action=="tray" && Remote){WindowState=WindowState.Minimized;return;}
            if(action=="system")
            {
                if(systemMode && Remote){WindowState=WindowState.Minimized;return;}
                if(Remote)Stop();else BeginRemote(false);
                return;
            }
            if(!systemMode) return;
            switch(action)
            {
                case "rotate": Adjust((int)Math.Clamp(value,-5,5)); break;
                case "mute": Mute(); break;
                case "toggle": await Transport(Command.Toggle);break;
                case "next": await Transport(Command.Next);break;
                case "previous": await Transport(Command.Previous);break;
                case "seek": await Transport(Command.Seek,value);break;
            }
        }
        catch (Exception) { Stop(); Info("操作未完成，请重试"); }
    }

    private void KeyboardEvent(object sender,KeyEventArgs e)
    {
        if(editingGestures)return;
        if(e.Key==Key.F && Keyboard.Modifiers==ModifierKeys.None && Ready)
        {
            e.Handled=true;
            if(!e.IsRepeat)Send(new {type="focus"});
            return;
        }
        if(e.Key==Key.Escape && Remote) {e.Handled=true;Stop();return;}
        if(e.Key==Key.Space && Keyboard.Modifiers==ModifierKeys.None)
        {
            e.Handled=true;
            if(!e.IsRepeat) {if(Remote)Stop();else BeginRemote(false);}
        }
    }

    internal void BeginRemote(bool real)
    {
        if(!Ready || closing || beginning || stopping || takingShot || (TrialOnly && (real || Host!=null)))return;
        if(!PadReady){Info("未能读取触摸板，可使用鼠标试画");return;}
        beginning=true;
        try
        {
            if(!Remote)
            {
                reason=routing.Availability();
                if(reason!=""){Warn(reason);return;}
                if(!raw!.SetBackground(true)){Warn("Windows 未允许接收后台触点");return;}
                var error=routing.Start();
                if(error!=""){raw.SetBackground(false);Warn(error);return;}
            }
            waitForLift=contact && Environment.TickCount64-lastFrame<150;
            acceptFrom=Environment.TickCount64+220;
            lastFrame=Environment.TickCount64;
            remainder=0;
            ClearContacts();
            gesture.Reset(); raw?.Reset();
            systemMode=real;
            tray?.Set(true,systemMode);
            if(real)audio.Read();
            UpdateState();
            var message=real?"后台遥控已开启":"独立试触中 · 不改变实际音量";
            Info(message,true);
            if(!IsVisible)tray?.Notify(message);
            if(real)_=Poll();
        }
        catch(Exception)
        {
            Stop("无法启动后台遥控");
            Warn("无法启动后台遥控");
        }
        finally{beginning=false;}
    }
    private void Warn(string text)
    {
        UpdateState();Info(text,true);
        if(!IsVisible)tray?.Notify(text);
    }
    internal void Stop(string message="已停止 · 触摸板设置已还原")
    {
        if(stopping || (!Remote && !routing.NeedsRestore && !ReceivingBackground))return;
        stopping=true;
        try
        {
            var wasLive=systemMode;
            systemMode=false;
            CancelShot();
            raw?.SetBackground(false);
            var restored=routing.Stop();
            tray?.Set(false,false);
            gesture.Reset();
            waitForLift=contact=false;
            remainder=0;
            ClearContacts();
            if(wasLive){media.Reset();audio.Dispose();}
            reason=routing.Availability();
            if(!restored)message="无法恢复触摸板，正在重试";
            Warn(message);
        }
        finally {stopping=false;}
    }

    private async void Tick(object? sender,EventArgs e)
    {
        if(closing) return;
        long now=Environment.TickCount64;
        if(!Ready)
        {
            if(stalledAt is {} timeout && now>timeout)
                Fail("界面加载超时，请关闭窗口后重试。");
            return;
        }
        if(now-lastCheck>=400)
        {
            lastCheck=now;
            if(Remote)
            {
                var problem=routing.Health();
                if(problem!=""){Stop(problem+"，遥控已停止");return;}
            }
            else if(routing.NeedsRestore)Stop();
            else if(IsVisible)
            {
                var value=routing.Availability();
                if(value!=reason){reason=value;UpdateState();}
            }
        }
        if(lastShown!=null && now-lastVisual>850) ClearContacts();
        if(Remote && !takingShot && (gesture.Active || waitForLift) && now-lastFrame>850)
        {
            gesture.Reset();raw?.Reset();
            waitForLift=contact=false;
            remainder=0;
            Send(new {type="feedback",clear=true});
        }
        if(Remote && !takingShot && !waitForLift && gesture.Tick(now) is {} timeoutIntent)
            Apply(timeoutIntent);
        if(systemMode && now-lastPoll>(IsVisible?850:3500)) await Poll();
    }

    private async Task Poll()
    {
        if(busy || closing || !systemMode) return;
        busy=true; lastPoll=Environment.TickCount64;
        try
        {
            audio.Read();
            await media.Poll();
            if(systemMode && !closing)
            {
                tray?.Level(audio.Level,audio.Muted);
                if(IsVisible)UpdateState();
            }
        }
        finally { busy=false; }
    }

    private void OnFrame(Frame frame)
    {
        var now=Environment.TickCount64;
        contact=frame.Fingers.Length>0;
        lastFrame=now;
        if(takingShot)
        {
            waitForLift=contact || frame.Rejected != 0;
            selector?.OnTouch(frame,gesture.WidthMm,gesture.HeightMm);
            return;
        }
        if(Ready && IsVisible && WindowState!=WindowState.Minimized && (IsActive || Remote))
            ShowContacts(frame,now);
        if(!Remote || !ReceivingBackground || stopping) return;
        if(editingGestures) { waitForLift=contact; return; }
        if(now<acceptFrom){waitForLift=contact;return;}
        if((!gesture.Active && contact) || now-lastGuard>=100)
        {
            lastGuard=now;
            string error=routing.Health();
            if(error!=""){Stop(error+"，已停止遥控");return;}
        }
        if(waitForLift)
        {
            if(!contact) waitForLift=false;
            return;
        }
        if(!gesture.Active && contact) remainder=0;
        var intent=gesture.Feed(frame,now);
        if(intent.HasValue) Apply(intent.Value);
    }

    // Show every contact independently of gesture recognition. Only coalesce
    // movement, never press, lift, a change of contact IDs or a button edge.
    internal void ShowContacts(Frame frame,long now)
    {
        var tips=frame.Fingers;
        if(lastShown==null && tips.Length==0 && !frame.Click)return;
        if(lastShown is {} previous && previous.Click==frame.Click && previous.Fingers.Length==tips.Length)
        {
            bool same=true, moved=false;
            for(int i=0;i<tips.Length;i++)
            {
                same &= tips[i].Id==previous.Fingers[i].Id;
                moved |= tips[i]!=previous.Fingers[i];
            }
            if(same && now-lastVisual < (moved?7:120))return;
        }
        lastVisual=now;
        lastShown=tips.Length==0 && !frame.Click ? null : frame;
        Send(new {type="contacts",click=frame.Click,force=frame.Force,
            tips=tips.Select(f=>new {id=f.Id,x=f.X,y=f.Y,p=f.RawPressure})});
    }

    private void ClearContacts()
    {
        lastShown=null;
        Send(new {type="clear"});
    }

    internal void Apply(Intent intent)
    {
        if(editingGestures) return;
        if(!systemMode)PreviewIntent?.Invoke(intent);
        switch(intent.Kind)
        {
            case Command.PinchReady:
                if(!systemMode && IsVisible && intent.Value==5) Info("五指已捏合 · 抬手或保持 0.55 秒");
                break;
            case Command.CopyScreen: case Command.SelectArea: case Command.CopyWindow:
                RequestShot(intent.Kind);
                break;
            case Command.Rotate:
                remainder+=intent.Value*gesture.Profile.Gain/Math.Tau;
                int steps=(int)Math.Round(remainder,MidpointRounding.AwayFromZero);
                if(steps!=0) { remainder-=steps; Adjust(steps); }
                break;
            case Command.VolumeUp:case Command.VolumeDown:
                if(!Debounced()) Adjust((int)intent.Value);
                break;
            case Command.Back:case Command.BrowseForward:case Command.PrevTab:case Command.NextTab:
            case Command.TaskView:case Command.ShowDesktop:case Command.PrevDesktop:case Command.NextDesktop:
                if(Debounced())break;
                if(!systemMode || TrialOnly) Info("模拟 · "+GestureProfile.Actions.First(a=>a.Id==intent.Kind).Name);
                else if(Remote && ReceivingBackground && !PadShortcuts.Send(intent.Kind))
                    ShotNotice("快捷键未发送，请松开修饰键后重试。");
                break;
            case Command.Toggle:case Command.Next:case Command.Previous:
                _=Transport(intent.Kind);break;
            case Command.Mute:Mute();break;
            case Command.PreviewSeek:case Command.Seek:
                bool commit=intent.Kind==Command.Seek;
                if(systemMode && !media.CanSeek){Info("此播放器不支持调整进度",true);break;}
                Send(new {type="seek",seconds=intent.Value,done=commit});
                if(commit && systemMode) _=Transport(Command.Seek,media.Position+intent.Value);
                break;
            case Command.Ignore:Send(new{type="feedback",clear=true});break;
            case Command.Cancel:Send(new{type="feedback",clear=true});break;
        }
    }
    private void Adjust(int steps)
    {
        if(steps==0) return;
        if(systemMode && !audio.Execute(false,steps)){Info("未找到可用的音频输出");return;}
        if(systemMode)tray?.Level(audio.Level,audio.Muted);
        if(systemMode && IsVisible) UpdateState();
        var text=steps>0?"增大音量":"减小音量";
        if(systemMode && audio.Muted) text+="（静音中）";
        if(IsVisible || !systemMode) Send(new {type="action",action="rotate",value=steps,text});
    }

    private bool Debounced()
    {
        var now=Environment.TickCount64;
        if(now-lastAction<260)return true;
        lastAction=now;
        return false;
    }
    private void Mute()
    {
        if(Debounced())return;
        if(!systemMode){Send(new{type="action",action="mute"});return;}
        if(!audio.Execute(true,0)) {Info("未找到可用的音频输出");return;}
        tray?.Level(audio.Level,audio.Muted);
        UpdateState();
        Info(audio.Muted?"已静音":"已取消静音");
    }
    private async Task Transport(Command command,double? target=null)
    {
        if(source==null || closing || (command!=Command.Seek && Debounced()))return;
        if(!systemMode){Send(new {type="action",action=command.ToString().ToLowerInvariant()});return;}
        var result=await media.Perform(source.Handle,command,target);
        if(closing || !systemMode)return;
        Info(result);
        await Poll();
    }
}
