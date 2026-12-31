using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace PulsePad;

internal interface IPadParameters
{
    uint[]? Read();
    bool Write(uint[] state);
}

internal sealed class WindowsPadParameters : IPadParameters
{
    public uint[]? Read()
    {
        uint[] state=new uint[11];
        state[0]=1; // TOUCHPAD_PARAMETERS_V1
        return Native.SystemParametersInfoW(0x00AE,44,state,0) ? state : null;
    }

    // SPI_SETTOUCHPADPARAMETERS, no SPIF_UPDATEINIFILE. Never write the registry.
    public bool Write(uint[] state) => Native.SystemParametersInfoW(0x00AF,44,state,0);
}

// Use Windows' own "leave touchpad on when a mouse is connected" setting.
// This has no effect on external mouse HID collections or cursor position.
internal sealed class PadRouting(IPadParameters settings, Func<IDisposable?> createRecovery)
{
    const uint Present=1, ExternalMouse=4, Enabled=8, Active=16, StayOn=1;
    private IDisposable? recovery;
    private bool changed;
    public bool Running { get; private set; }
    public bool NeedsRestore => changed;
    internal static string Check(uint[]? p)
    {
        if(p==null) return "需要 Windows 11 24H2 或更新版本";
        if((p[3]&Present)==0) return "未检测到精确式触摸板";
        if((p[3]&ExternalMouse)==0) return "请先接入外接鼠标";
        if((p[3]&Enabled)==0) return "请先在 Windows 中启用触摸板";
        return "";
    }
    public string Availability() => Check(settings.Read());
    public string Health()
    {
        if(!Running)return "";
        var current=settings.Read();
        var error=Check(current);
        if(error!="")return error;
        if((current![3]&Active)!=0 || (current[4]&StayOn)!=0) return "系统触摸板设置已变更";
        if(recovery is RecoveryGuard guard && !guard.Alive) return "恢复助手已退出";
        return "";
    }

    public string Start()
    {
        if(Running)return "";
        if(changed && !Stop())return "请先恢复触摸板设置";
        var p=settings.Read();
        var error=Check(p);
        if(error!="")return error;
        if((p![4]&StayOn)!=0)
        {
            recovery=createRecovery();
            if(recovery==null)return "无法启动恢复助手，未更改设置";
            // Guard launch takes time. Capture fresh settings just before changing one bit.
            p=settings.Read();
            error=Check(p);
            if(error!=""){Stop();return error;}
            if((p![4]&StayOn)!=0)
            {
                p[4]&=~StayOn;
                changed=true;
                if(!settings.Write(p)){Stop();return "Windows 拒绝了触摸板分离请求";}
            }
            else {recovery.Dispose();recovery=null;}
        }
        Running=true;
        error=Health();
        if(error!=""){Stop();return error;}
        return "";
    }

    // Only restore the flag we actually changed. Preserve later changes to speed,
    // tap, zoom and scrolling options made by the user or device software.
    internal static bool Restore(IPadParameters settings)
    {
        for(int i=0;i<4;i++)
        {
            var p=settings.Read();
            if(p!=null)
            {
                if((p[4]&StayOn)!=0)return true;
                p[4]|=StayOn;
                if(settings.Write(p) && settings.Read() is {} check && (check[4]&StayOn)!=0)return true;
            }
            Thread.Sleep(45);
        }
        return false;
    }
    public bool Stop()
    {
        Running=false;
        if(changed && !Restore(settings))return false; // keep recovery armed
        changed=false;
        recovery?.Dispose(); recovery=null;
        return true;
    }
}

// Short-lived companion. It waits for normal restoration or the owning process
// to exit. It never reads input, touches audio or schedules future launches.
internal sealed class RecoveryGuard : IDisposable
{
    private readonly EventWaitHandle finished;
    private readonly Process process;
    private RecoveryGuard(EventWaitHandle stop, Process child) {finished=stop;process=child;}
    public bool Alive => !process.HasExited;
    private const string Prefix=@"Local\PulsePad.Recovery.";
    public static RecoveryGuard? Start()
    {
        var nonce=Guid.NewGuid().ToString("N");
        string name=Prefix+nonce;
        using var started=new EventWaitHandle(false,EventResetMode.ManualReset,name+".ready");
        var stop=new EventWaitHandle(false,EventResetMode.ManualReset,name+".restored");
        Process? child=null;
        try
        {
            var start=new ProcessStartInfo(Environment.ProcessPath!){UseShellExecute=false,CreateNoWindow=true,WindowStyle=ProcessWindowStyle.Hidden};
            if(string.Equals(Path.GetFileNameWithoutExtension(start.FileName),"dotnet",StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            start.ArgumentList.Add("--pad-recovery");
            start.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            start.ArgumentList.Add(nonce);
            child=Process.Start(start);
            if(child!=null && started.WaitOne(5000) && !child.HasExited)return new(stop,child);
        }
        catch(Exception) { }
        stop.Set();stop.Dispose();child?.Dispose();
        return null;
    }
    public void Dispose() {finished.Set();finished.Dispose();process.Dispose();}

    public static bool Handle(string[] args)
    {
        if(args.Length==0 || args[0]!="--pad-recovery")return false;
        if(args.Length!=3 || !int.TryParse(args[1],out int pid) || !Guid.TryParseExact(args[2],"N",out _))return true;
        try
        {
            using var parent=Process.GetProcessById(pid);
            if(!string.Equals(parent.MainModule?.FileName,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))return true;
            string name=Prefix+args[2];
            using var finished=EventWaitHandle.OpenExisting(name+".restored");
            using var started=EventWaitHandle.OpenExisting(name+".ready");
            if(parent.HasExited)return true;
            started.Set();
            while(!finished.WaitOne(450))
            {
                if(!parent.HasExited)continue;
                if(!finished.WaitOne(0))PadRouting.Restore(new WindowsPadParameters());
                break;
            }
        }
        catch(Exception){ /* owner did not arm a valid session */ }
        return true;
    }
}
