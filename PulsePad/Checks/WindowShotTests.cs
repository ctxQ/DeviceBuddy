using System.Drawing;
using Forms = System.Windows.Forms;
using PulsePad;

internal static partial class Program
{
    private static void CheckThreePinch()
    {
        var g = new Gesture { WidthMm=126.9, HeightMm=82 };
        bool Ready()
        {
            g.Reset();
            g.Feed(Hand(count:1),0);
            g.Feed(Hand(count:2),10);
            g.Feed(Hand(count:3),20);
            return g.Feed(Hand(.63,3),100) is {Kind:Command.PinchReady, Value:3};
        }
        Check(Ready() && g.Tick(160)==null && g.Tick(182)?.Kind==Command.CopyWindow && g.Tick(800)==null &&
            g.Feed(Hand(.65,2),815)==null && g.Feed(Up,830)==null,
            "three fingers capture the active window exactly once even when held");
        Check(Ready() && g.Feed(Up,128)?.Kind==Command.CopyWindow && g.Tick(740)==null,"quick three-finger release");
        Check(Ready() && g.Feed(Hand(.65,2),130)?.Kind==Command.CopyWindow &&
            g.Feed(Hand(.64,1),148)==null && g.Feed(Up,170)==null, "three-finger partial release does not play or mute");
        Check(Ready() && g.Feed(Hand(count:4),115)==null && g.Feed(Hand(),133)==null &&
            g.Tick(200)==null && g.Feed(Hand(.6),258) is {Kind:Command.PinchReady,Value:5} &&
            g.Feed(Hand(.6,3),300)==null && g.Feed(Up,340)?.Kind==Command.CopyScreen,
            "late fourth and fifth fingers replace pending three-finger capture");
        foreach (int n in new[]{4,5})
        {
            g.Feed(Hand(count:n),0);
            Check(g.Feed(Hand(count:3),66)==null && g.Feed(Hand(.55,3),144)==null &&
                g.Tick(500)==null && g.Feed(Up,550)==null,"larger hand cannot downgrade to active window");
        }
        foreach (var p in new[] {Hand(count:3),Hand(.92,3),Hand(1.2,3),Hand(1,3,x:15,y:12),Hand(1,3,rotate:.55)})
        {
            g.Feed(Hand(count:3),0);
            Check(g.Feed(p,140)==null && g.Tick(700)==null && g.Feed(Up,745)==null,
                "three-finger rest, jitter, spread, swipe or rotation ignored");
        }
        g.Feed(Hand(count:3),0);
        var moved = Hand(count:3);
        moved.Fingers[0]=moved.Fingers[0] with {X=.38,Y=.40};
        Check(g.Feed(moved,132)==null && g.Feed(Up,188)==null,"one moving finger in a tripod ignored");
        Check(Ready() && g.Feed(Hand(.67,2) with {Rejected=1},125)==null &&
            g.Feed(Up,150)==null,"palm rejection cancels armed three-finger pinch");
        Frame Row(double d) => new(new[] {new Finger(1,.5-d,.52),new Finger(2,.5,.48),new Finger(7,.5+d,.52)},false,null);
        g.Feed(Row(.175),0);
        Check(g.Feed(Row(.118),150) is {Kind:Command.PinchReady, Value:3} && g.Feed(Up,210)?.Kind==Command.CopyWindow,
            "three adjacent fingers work with stationary middle finger");
    }

    private sealed class TestTarget : Forms.Form
    {
        protected override bool ShowWithoutActivation => true;
        public TestTarget()
        {
            ShowInTaskbar = false;
            FormBorderStyle = Forms.FormBorderStyle.None;
            AutoScaleMode = Forms.AutoScaleMode.None;
            BackColor = Color.FromArgb(38,190,160);
            StartPosition = Forms.FormStartPosition.Manual;
            // Keep a tiny client area visible to the compositor without activation.
            var desk=Forms.Screen.PrimaryScreen!.WorkingArea;
            Bounds = new Rectangle(desk.Right-256,desk.Top+12,224,68);
            TopMost=true;
        }
        protected override void OnPaint(Forms.PaintEventArgs e)
        {
            base.OnPaint(e);
            using var brush = new SolidBrush(Color.FromArgb(35,61,233));
            e.Graphics.FillRectangle(brush,new Rectangle(Width/2,0,Width/2,Height));
        }
    }
    private static async Task CheckWindowShot()
    {
        using var target=new TestTarget();
        target.Show();
        target.Refresh();
        await Task.Delay(90);
        using var paintTimer = new Forms.Timer { Interval=40 };
        paintTimer.Tick += (_,_)=>target.Invalidate();
        paintTimer.Start();
        using var shot=await WindowShot.GrabAsync(target.Handle,CancellationToken.None);
        var img=shot.Image;
        var left=img.GetPixel(img.Width/4,img.Height/2);
        var right=img.GetPixel(img.Width*3/4,img.Height/2);
        Console.WriteLine($"Window test pixels {img.Size} left={left} right={right}, origin={img.GetPixel(2,2)}, bounds={target.Bounds}");
        Check(img.Width==target.Width && img.Height==target.Height &&
            left.G>left.R+65 && right.B>right.G+70, "system window capture returns both colored regions of our own test window");
        bool clipboardOk=false;
        shot.Copy(new Rectangle(Point.Empty,img.Size), data => clipboardOk=data.GetImage()?.Size==img.Size);
        Check(clipboardOk,"captured window fits the clipboard package without reading or changing the system clipboard");
        target.Hide();
        bool rejected=false;
        try { using var invalid=await WindowShot.GrabAsync(target.Handle,CancellationToken.None); }
        catch (InvalidOperationException) { rejected=true; }
        Check(rejected,"a hidden target cannot trigger a desktop capture");
    }
}
