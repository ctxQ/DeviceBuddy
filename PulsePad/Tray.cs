using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Forms=System.Windows.Forms;

namespace PulsePad;

internal interface IPadHost
{
    void Ready();
    void Failed(string message);
    void Changed(bool running, bool system, bool shortcut);
    void Notify(string message);
}

internal sealed class Tray : IDisposable
{
    private const int StopId=0x5041;
    private readonly Forms.NotifyIcon? icon;
    private readonly Icon? image;
    private readonly Forms.ContextMenuStrip? menu;
    private readonly Forms.ToolStripMenuItem? toggle;
    private readonly IPadHost? host;
    private readonly HwndSource source;
    private bool active;
    private readonly Action stop;
    public bool HasShortcut { get; private set; }
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(nint window,int id,uint modifiers,uint key);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(nint window,int id);
    public Tray(HwndSource source, Action open, Action start, Action stop, Action quit, IPadHost? host=null)
    {
        this.source=source;
        this.stop=stop;
        this.host=host;
        source.AddHook(Messages);
        if(host!=null) return;
        menu=new();
        toggle=new("开启后台遥控");
        using var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("PulsePad.pulse.ico");
        using var loaded=new Icon(stream!,32,32);
        image=(Icon)loaded.Clone();
        menu.Items.Add("显示旋音",null,(_,_)=>open());
        menu.Items.Add(toggle);
        toggle.Click+=(_,_)=>{if(active)stop();else start();};
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("退出并恢复触摸板",null,(_,_)=>quit());
        icon=new Forms.NotifyIcon { Icon=image,Text="旋音 · 待机",ContextMenuStrip=menu,Visible=true };
        icon.MouseClick+=(_,e)=>{ if(e.Button==Forms.MouseButtons.Left)open(); };
    }
    public void Set(bool enabled,bool system)
    {
        if(enabled!=active)
        {
            active=enabled;
            if(active) HasShortcut=RegisterHotKey(source.Handle,StopId,0x4003,0x79); // Ctrl + Alt + F10, MOD_NOREPEAT
            else
            {
                if(HasShortcut) UnregisterHotKey(source.Handle,StopId);
                HasShortcut=false;
            }
        }
        if (host!=null) { host.Changed(active,system,HasShortcut); return; }
        icon!.Text=active?(system?"旋音 · 后台遥控中":"旋音 · 独立试触中"):"旋音 · 待机";
        toggle!.Text=active?"停止并恢复触摸板":"开启后台遥控";
        toggle.ShortcutKeyDisplayString=HasShortcut?"Ctrl+Alt+F10":"";
    }
    public void Notify(string message)
    {
        if (host!=null) host.Notify(message);
        else icon!.ShowBalloonTip(2500,"旋音 · PulsePad",message,Forms.ToolTipIcon.Info);
    }
    public void Level(int? percent, bool muted)
    {
        if(icon==null || !active || !percent.HasValue)return;
        var text=$"旋音 · 后台遥控中 · {(muted?"静音":"音量")} {percent}%";
        if(icon.Text!=text)icon.Text=text;
    }
    private nint Messages(nint hwnd,int msg,nint w,nint l,ref bool handled)
    {
        if(msg==0x0312 && w==StopId && active){handled=true;stop();}
        // Suspend or user-session shutdown. Release before Windows tears down the HWND.
        if(active && ((msg==0x218 && w==4) || msg is 0x11 or 0x16))stop();
        return 0;
    }
    public void Dispose()
    {
        Set(false,false);
        if(icon!=null) icon.Visible=false;
        icon?.Dispose();menu?.Dispose();image?.Dispose();
        source.RemoveHook(Messages);
    }
}
