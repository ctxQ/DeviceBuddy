using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using PulsePad;
using Forms = System.Windows.Forms;

internal static partial class Program
{
    private static readonly Frame Up = new([], false, null);
    private static Frame Hand(double scale=1, int count=5, double x=0, double y=0, double rotate=0)
    {
        (int X,int Y)[] points = [(-35,20), (-22,-12), (-3,-22), (17,-15), (32,1)];
        var tips = points.Take(count).Select((p,i) => new Finger(i,
            (63+x+(p.X*Math.Cos(rotate)-p.Y*Math.Sin(rotate))*scale)/126.9,
            (41+y+(p.X*Math.Sin(rotate)+p.Y*Math.Cos(rotate))*scale)/82)).ToArray();
        return new(tips,false,null);
    }

    private static void CheckPinch()
    {
        var g = new Gesture { WidthMm=126.9, HeightMm=82 };
        bool Arm()
        {
            g.Reset();
            g.Feed(Hand(count:1),0);
            g.Feed(Hand(count:3),20);
            g.Feed(Hand(),55);
            g.Feed(Hand(.90),100);
            return g.Feed(Hand(.63),180)?.Kind == Command.PinchReady;
        }
        Check(Arm() && g.Feed(Up,240)?.Kind == Command.CopyScreen && g.Feed(Up,245)==null &&
              g.Tick(850)==null && !g.Active, "quick five-finger pinch copies only once");
        Check(Arm() && g.Feed(Hand(.64,4),692)==null && g.Feed(Hand(.62,2),729)==null &&
              g.Tick(760)==null && g.Feed(Hand(.62,1),767)==null &&
              g.Feed(Up,810)?.Kind == Command.CopyScreen, "staggered lift across hold deadline still copies full screen");
        Check(Arm() && g.Tick(729)==null && g.Tick(730)?.Kind==Command.SelectArea && g.Tick(810)==null &&
              g.Feed(Hand(.62),840)==null && g.Feed(Up,860)==null, "resting five-finger pinch opens the picker once without new reports");
        Check(Arm() && g.Feed(Hand(.59),750)?.Kind==Command.SelectArea &&
              g.Feed(Up,760)==null, "held pinch with continuous reports does not also copy the screen");
        Check(Arm() && g.Feed(Hand(.98),222)==null && g.Tick(880)==null && g.Feed(Up,900)==null,
              "opening the hand cancels a pending capture");
        Check(Arm() && g.Feed(Hand(.65,4) with {Rejected=1},260)==null && g.Feed(Up,310)==null,
              "rejected skin contact cancels capture");
        Check(Arm() && g.Tick(1150)==null && g.Feed(Up,1160)==null, "stale packet sequence cannot take a screenshot");
        Check(Arm() && g.Feed(Hand(.62,2),330)==null && g.Feed(Up,810)==null, "lingering fingers after partial release cancel");
        var swapped = Hand(.60);
        swapped.Fingers[4]=swapped.Fingers[4] with {Id=6};
        Check(Arm() && g.Feed(swapped,241)==null && g.Feed(Up,263)==null,"contact ID reuse is not a pinch");
        foreach (var sample in new[] {Hand(), Hand(.95), Hand(.5,4), Hand(.4,3), Hand(1,x:12,y:8), Hand(1,rotate:.52), Hand(1.36)})
        {
            g.Feed(Hand(),0);
            Check(g.Feed(sample,110)==null && g.Tick(675)==null && g.Feed(Up,741)==null,
                "tap, slight compression, fewer fingers, translation, rotation or spreading ignored");
        }
        g.Feed(Hand(),0);
        var thumb = Hand();
        thumb.Fingers[0]=thumb.Fingers[0] with {X=.5,Y=.5};
        Check(g.Feed(thumb,90)==null && g.Feed(Up,130)==null, "one moving thumb suppressed");
        Arm(); g.Reset();
        Check(g.Tick(810)==null && g.Feed(Up,820)==null, "session reset cancels the pending screenshot");
        g.Feed(Hand(count:1),890);
        Check(g.Feed(Up,940)?.Kind==Command.Toggle,"next single tap still controls media");
    }

    private static void CheckBox()
    {
        var board = new CaptureBox(new Size(3200,1080),new Rectangle(1280,0,1920,1080));
        var r = board.Area;
        Check(r==new Rectangle(1664,216,1152,648),"initial rectangle on nonprimary display");
        board.Begin(new Point(r.Left,r.Top),8);board.Drag(new Point(r.Left+52,r.Top+48));board.End();
        Check(board.Area==new Rectangle(1716,264,1100,600),"upper-left handle resizes in physical pixels");
        board.Begin(new Point(2000,500),8);board.Drag(new Point(-900,-300));board.End();
        Check(board.Area==new Rectangle(0,0,1100,600),"drag clamped to virtual screen");
        board.Begin(new Point(2500,900),8);board.Drag(new Point(2140,667));board.End();
        Check(board.Area==new Rectangle(2140,667,360,233),"drag outside creates a new selection in reverse direction");
        board.Nudge(-1,1,false);board.Nudge(10,-1,true);
        Check(board.Area==new Rectangle(2139,668,370,232),"pixel nudging and sizing");
        board.Touch(Hand(.55),126.9,82);board.Touch(Hand(.825),126.9,82);
        var zoomed = board.Area;
        board.Touch(Hand(.825,2),126.9,82);board.Touch(Hand(.825,1),126.9,82);board.Touch(Up,126.9,82);
        Check(zoomed.Width==555 && zoomed.Height==348 && zoomed==board.Area, "five-finger zoom and smooth release without jumps");
        board.Touch(Hand(.55,1),126.9,82);board.Touch(Hand(.55,1,x:10),126.9,82);
        Check(board.Area.X>zoomed.X && board.Area.Size==zoomed.Size,"single finger moves the picker");
        board.Touch(Hand(.6,2),126.9,82);board.Touch(Hand(.3,2),126.9,82);
        Check(Math.Abs(board.Area.Width-zoomed.Width*.5)<=.5 && Math.Abs(board.Area.Height-zoomed.Height*.5)<=.5,
              $"two-finger zoom to half size ({board.Area.Width} x {board.Area.Height})");
        using var image = new Bitmap(125,81,PixelFormat.Format24bppRgb);
        using var test = new DesktopShot(image,new Rectangle(-70,0,125,81),new Rectangle(70,0,55,81));
        image.SetPixel(7,9,Color.Magenta);
        image.SetPixel(68,68,Color.Lime);
        bool copied = false;
        test.Copy(new Rectangle(7,9,62,60),data =>
        {
            var bitmap = data.GetImage() as Bitmap;
            if (!data.TryGetData<MemoryStream>("PNG",false,out var encoded)) throw new InvalidDataException("missing PNG");
            using var png = new Bitmap(encoded);
            copied = bitmap?.Size == new Size(62,60) && png.Size == bitmap.Size &&
                   png.GetPixel(0,0).ToArgb()==Color.Magenta.ToArgb() &&
                   bitmap.GetPixel(61,59).ToArgb()==Color.Lime.ToArgb();
        });
        Check(copied,"clipboard payload has exact original pixels, bitmap and PNG, with negative display origin");
        test.Copy(new Rectangle(Point.Empty,image.Size),data=>Check(data.GetImage()?.Size==image.Size,"full screen payload dimensions"));
    }

    [DllImport("user32.dll",EntryPoint="SendMessageW")]
    private static extern nint EditorMessage(nint hwnd,int msg,nint wParam,nint lParam);

    private static void CheckOverlay(string? path)
    {
        // The only source image here is our own off-screen preview. All mouse and
        // keyboard messages are sent directly to a hidden test form, never to the desktop.
        using var pixels = path==null ? new Bitmap(1280,840) : new Bitmap(path);
        var desktop = new Rectangle(Point.Empty,pixels.Size);
        using var shot = new DesktopShot(pixels,desktop,desktop);
        using var editor = new CaptureOverlay(shot);
        var handle=editor.Handle;
        var before=editor.Box.Area;
        using var frame = new Bitmap(pixels.Width,pixels.Height);
        using(var g=Graphics.FromImage(frame)) editor.Render(g);
        if(path!=null) frame.Save(Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path)+"-area.png"), ImageFormat.Png);
        Check(frame.GetPixel(before.Left+40,before.Top+40)==pixels.GetPixel(before.Left+40,before.Top+40),"visible crop is 1:1 in the native editor");
        static int Pos(int x,int y)=> (y<<16)|x;
        EditorMessage(handle,0x201,1,Pos(before.Left,before.Top));
        EditorMessage(handle,0x200,1,Pos(before.Left+30,before.Top+18));
        EditorMessage(handle,0x202,0,Pos(before.Left+30,before.Top+18));
        Check(editor.Box.Area==new Rectangle(before.X+30,before.Y+18,before.Width-30,before.Height-18) && !editor.Box.Dragging,
              "native resize and release leave the editor open");
        var current=editor.Box.Area;
        EditorMessage(handle,0x100,(int)Forms.Keys.Enter,0);
        Check(editor.Result==current && editor.IsDisposed,"Enter accepts the selected pixels");
        using var cancelled = new CaptureOverlay(shot);
        EditorMessage(cancelled.Handle,0x100,(int)Forms.Keys.Escape,0);
        Check(cancelled.Result==null && cancelled.IsDisposed, "Escape dismisses the native editor without accepting a screenshot");
    }
}
