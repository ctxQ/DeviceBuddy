using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using PulsePad;

internal static partial class Program
{
    static void Check(bool valid, string text)
    {
        if (!valid) throw new InvalidOperationException(text);
        Console.WriteLine("PASS  " + text);
    }
    [STAThread]
    static void Main(string[] args)
    {
        if(RecoveryGuard.Handle(args))return;
        var pads = RawTouch.Enumerate().ToArray();
        Console.WriteLine($"{pads.Length} touchpad(s)");
        foreach (var (_, pad) in pads) CheckHid(pad);
        RunOtherChecks(args);
    }

    static partial void RunOtherChecks(string[] args);

    // Construct reports in memory using the operating system's descriptor.
    // HidP_SetData edits a byte array only. Nothing is sent to a device or input queue.
    [DllImport("hid.dll")] private static extern int HidP_SetData(int type, Native.Data[] items,
        ref uint count, byte[] descriptor, [In,Out] byte[] report, uint length);
    static void CheckHid(PadDescriptor pad)
    {
        Console.WriteLine($"{pad.Vendor:X4}:{pad.Product:X4}  {pad.WidthMm} x {pad.HeightMm}mm, {pad.Slots.Count} contact(s)/packet, " +
            $"pressure={pad.Pressure}, force={pad.Force.HasValue}, area={pad.Area}, button={pad.Click.HasValue}");
        var s = pad.Slots[0];
        byte[] Make(int count, int id, int time, bool down=true, bool confident=true, bool click=false, Finger? tip=null)
        {
            var report = new byte[pad.Length]; report[0] = pad.Count.Report;
            var data = new List<Native.Data>();
            void Add(PadDescriptor.Field? field, int value)
            {
                if (field.HasValue && field.Value.Page != 0 && (!field.Value.Button || value!=0)) data.Add(new() {Index=field.Value.Index, Raw=(uint)value});
            }
            Add(s.Tip, down?1:0); Add(s.Confidence, confident?1:0); Add(s.Id,id);
            Add(s.X,tip.HasValue?(int)Math.Round(s.X.Min+(s.X.Max-s.X.Min)*tip.Value.X):(s.X.Min+s.X.Max)/2);
            Add(s.Y,tip.HasValue?(int)Math.Round(s.Y.Min+(s.Y.Max-s.Y.Min)*tip.Value.Y):s.Y.Max);
            Add(pad.Scan,time); Add(pad.Count, count);
            Add(pad.Click, click?1:0);
            uint n = (uint)data.Count;
            int result = HidP_SetData(0, data.ToArray(), ref n, pad.Preparsed, report, (uint)report.Length);
            if (result != Native.Success) throw new Exception($"HidP_SetData {result:X8} length={n}");
            return report;
        }
        var one = pad.Parse(Make(1,1,100,true,true,true));
        Check(one?.Fingers.Length==1 && Math.Abs(one.Fingers[0].X-.5)<.001 && one.Fingers[0].Y==1 &&
            (!pad.Click.HasValue || one.Click), "press + single finger normalized X/Y");
        Check(pad.Parse(Make(1,1,101,false))?.Fingers.Length==0, "lift");
        if(s.Confidence.HasValue) Check(pad.Parse(Make(1,1,102,true,false))?.Rejected==1, "unintentional contact filtered");
        if(pad.Slots.Count == 1)
        {
            Check(pad.Parse(Make(2,2,103))==null && pad.Parse(Make(0,1,103))?.Fingers is [{Id:1},{Id:2}], "hybrid continuation + sorted fingers");
            Check(pad.Parse(Make(2,2,104))==null && pad.Parse(Make(1,1,105))?.Fingers.Length==1, "missing continuation does not contaminate next frame");
            var five = Enumerable.Range(0,5).Select(i=>pad.Parse(Make(i==0?5:0,i,106))).ToList();
            Check(five.Take(4).All(f=>f==null) && five[4]?.Fingers.Length==5,"five reports assembled once");
            if (five[4]?.Fingers.Length==5)
            {
                var g = new Gesture {WidthMm=pad.WidthMm??126.9,HeightMm=pad.HeightMm??82};
                Intent? Sample(double scale, int stamp, long t, bool down=true, int fingers=5)
                {
                    Frame? frame=null;
                    foreach(var tip in Hand(scale,fingers).Fingers.Reverse())
                        frame=pad.Parse(Make(tip.Id==fingers-1?fingers:0,tip.Id,stamp,down,tip:tip));
                    return g.Feed(frame!,t);
                }
                Sample(1,107,0);
                Check(Sample(.65,108,150)?.Kind==Command.PinchReady &&
                    Sample(.65,109,280,false)?.Kind==Command.CopyScreen,"native five-packet hand, contraction and lift");
                Sample(1,110,1000);
                Sample(.68,111,1240);
                Check(g.Tick(1800)?.Kind==Command.SelectArea && Sample(.65,112,1900,false)==null,
                    "native five-packet hand, hold and release without a second capture");
                Sample(1,113,2010,fingers:3);
                Check(Sample(.65,114,2120,fingers:3) is {Kind:Command.PinchReady,Value:3} &&
                    Sample(.65,115,2150,false,3)?.Kind==Command.CopyWindow,
                    "native three-packet hand, contraction and window capture");
            }
        }
        Check(pad.Parse(new byte[1]) == null, "truncated report");
    }
}
