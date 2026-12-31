using System.Runtime.InteropServices;
using PulsePad;

internal static partial class Program
{
    private class Params : IPadParameters
    {
        internal uint[] p=[1,5,0,31,447,2,10,50,50,0,0];
        public int Writes;
        public bool Reject;
        public uint[] Read()=>p.ToArray();
        public bool Write(uint[] next)
        {
            Writes++;
            if(Reject)return false;
            p=next.ToArray();
            p[3]=(p[4]&1)==0 ? 15u : 31u;
            return true;
        }
    }
    private sealed class MockRecovery : IDisposable { public void Dispose(){} }
    private static void CheckRouting()
    {
        var s=new Params();
        var r=new PadRouting(s,()=>new MockRecovery());
        Check(r.Start()=="" && s.p[4]==446 && r.Running && r.Health()=="","touchpad routed only with external mouse present");
        s.p[6]=17;
        s.p[4]^=256;
        Check(r.Stop() && s.p[4]==(447^256) && s.p[6]==17 && !r.Running,"restore only owned flag and preserve user changes");
        s.p[3]=15;s.p[4]=446;s.Writes=0;
        Check(r.Start()=="" && r.Stop() && s.Writes==0,"respect pre-existing isolation");
        s.p[3]=27;
        Check(r.Start()!="" && !r.Running && s.Writes==0,"no external mouse, no change");
        s.p[3]=31;s.p[4]=447;
        r.Start();s.p[3]&=~4u;
        Check(r.Health()!="" && r.Stop() && s.p[4]==447,"stop on disconnect");
        s.Reject=true;
        Check(r.Start()!="" && !r.Running && !r.NeedsRestore,"rejected setting never starts remote");
        s.Reject=false;
        var failed=new PadRouting(s,()=>null);
        Check(failed.Start()!="" && !failed.Running && s.p[4]==447,"no switch if recovery unavailable");
    }
    [DllImport("user32.dll")] static extern bool GetCursorPos(out XY xy);
    [StructLayout(LayoutKind.Sequential)] private struct XY {internal int x,y;}
    static async Task Trial(MainWindow window,Func<string,Task<string>> field)
    {
        var settings=new WindowsPadParameters();
        var before=settings.Read()!;
        int changes=0,withTurn=0;
        double clockwise=0,counter=0;
        long last=0;
        window.PreviewIntent+=i=>{
            if(i.Kind!=Command.Rotate)return;
            last=Environment.TickCount64;
            if(i.Value>0)clockwise+=i.Value; else counter-=i.Value;
        };
        try
        {
            window.BeginRemote(false);
            await Task.Delay(150);
            Console.WriteLine("STATE "+await field("status"));
            Check(window.Remote && !window.SystemMode && window.ReceivingBackground,"preview background registration and guard");
            window.Hide();
            Check(!window.IsActive && !window.IsVisible,"window hidden and not foreground");
            var routed=settings.Read()!;
            Console.WriteLine($"READY touchpad flags={routed[3]} prefs={routed[4]}");
            GetCursorPos(out var prev);
            var until=Environment.TickCount64+115000;
            bool touched=false;
            while(window.Remote && Environment.TickCount64<until)
            {
                await Task.Delay(16);
                long now=Environment.TickCount64;
                if(!touched && last>0){touched=true;until=now+10000;Console.WriteLine("STARTED");}
                if(GetCursorPos(out var pos) && (pos.x!=prev.x || pos.y!=prev.y)){
                    ++changes;if(now-last<100)++withTurn;
                }
                prev=pos;
            }
            Console.WriteLine($"RESULT backgroundFrames={window.BackgroundFrames} cw={clockwise/Math.Tau:F2} ccw={counter/Math.Tau:F2} cursorChanges={changes} whileTurning={withTurn} simulated={await field("value")}");
        }
        finally
        {
            window.Stop();
            var end=settings.Read()!;
            Console.WriteLine($"RESTORED status={end[3]} prefs={end[4]}");
            Check(!window.Remote && !window.ReceivingBackground && end[4]==before[4],"background off + settings restored");
        }
    }
}
