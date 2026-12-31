using System.Drawing;

namespace PulsePad;

[Flags]
internal enum BoxPart { Left = 1, Top = 2, Right = 4, Bottom = 8, Inside = 16, Outside = 32 }

// All selection coordinates are physical pixels relative to the frozen virtual
// desktop. Only the top-level window and the screen copy use global coordinates.
internal sealed class CaptureBox
{
    internal Size Bounds { get; }
    internal Rectangle Area { get; private set; }
    internal BoxPart Part { get; private set; }
    internal bool Dragging => Part != 0;
    private readonly Rectangle monitor;
    private Rectangle initial;
    private Point anchor;
    private Finger[]? padStart;
    private bool lifting = true;

    internal CaptureBox(Size bounds, Rectangle display)
    {
        Bounds = bounds;
        monitor = display;
        int w = Math.Max(1, display.Width * 3 / 5), h = Math.Max(1, display.Height * 3 / 5);
        Set(display.X + (display.Width - w) / 2, display.Y + (display.Height - h) / 2, w, h);
    }
    private void Set(int x, int y, int w, int h)
    {
        w = Math.Clamp(w, 1, Bounds.Width);
        h = Math.Clamp(h, 1, Bounds.Height);
        Area = new(Math.Clamp(x, 0, Bounds.Width - w), Math.Clamp(y, 0, Bounds.Height - h), w, h);
    }

    internal BoxPart Hit(Point p, int margin)
    {
        var r = Area;
        if (p.X < r.Left-margin || p.X > r.Right+margin || p.Y < r.Top-margin || p.Y > r.Bottom+margin)
            return BoxPart.Outside;
        BoxPart edges = 0;
        int l = Math.Abs(p.X-r.Left), t = Math.Abs(p.Y-r.Top), rgt = Math.Abs(p.X-r.Right), b = Math.Abs(p.Y-r.Bottom);
        if (Math.Min(l, rgt) <= margin) edges |= l < rgt ? BoxPart.Left : BoxPart.Right;
        if (Math.Min(t, b) <= margin) edges |= t < b ? BoxPart.Top : BoxPart.Bottom;
        return edges == 0 ? BoxPart.Inside : edges;
    }
    internal void Begin(Point point, int margin)
    {
        lifting = true;
        padStart = null;
        initial = Area;
        anchor = point;
        Part = Hit(point, margin);
    }
    internal void Drag(Point point)
    {
        if (!Dragging) return;
        int x = Math.Clamp(point.X, 0, Bounds.Width), y = Math.Clamp(point.Y, 0, Bounds.Height);
        if (Part == BoxPart.Outside)
        {
            if (Math.Abs(x-anchor.X) < 3 || Math.Abs(y-anchor.Y) < 3) return;
            Set(Math.Min(anchor.X,x), Math.Min(anchor.Y,y), Math.Abs(x-anchor.X), Math.Abs(y-anchor.Y));
        }
        else if (Part == BoxPart.Inside)
            Set(initial.X + point.X-anchor.X, initial.Y + point.Y-anchor.Y, initial.Width, initial.Height);
        else
        {
            int left = Part.HasFlag(BoxPart.Left) ? Math.Min(x,initial.Right-1) : initial.Left;
            int top = Part.HasFlag(BoxPart.Top) ? Math.Min(y,initial.Bottom-1) : initial.Top;
            int right = Part.HasFlag(BoxPart.Right) ? Math.Max(x,initial.Left+1) : initial.Right;
            int bottom = Part.HasFlag(BoxPart.Bottom) ? Math.Max(y,initial.Top+1) : initial.Bottom;
            Set(left, top, right-left, bottom-top);
        }
    }
    internal void End() => Part = 0;

    internal void Nudge(int x, int y, bool resize)
    {
        if (Dragging) return;
        padStart = null;
        if (resize)
            Set(Area.X, Area.Y, Math.Min(Bounds.Width-Area.X, Area.Width+x), Math.Min(Bounds.Height-Area.Y, Area.Height+y));
        else Set(Area.X+x, Area.Y+y, Area.Width, Area.Height);
    }

    // The five fingers that opened the picker may continue to zoom. Ignore
    // staggered lift reports, then allow single-finger movement and two-finger zoom.
    internal void Touch(Frame frame, double widthMm, double heightMm)
    {
        if (Dragging) return;
        var tips = frame.Fingers;
        if (frame.Rejected > 0 || tips.Length == 0)
        {
            lifting = frame.Rejected > 0;
            padStart = null;
            return;
        }
        if (tips.Length == 5 && padStart == null) lifting = false;
        if (lifting) return;
        if (tips.Length is not (1 or 2 or 5) || (padStart != null && tips.Length < padStart.Length))
        {
            lifting = true;
            padStart = null;
            return;
        }
        if (padStart == null || tips.Length != padStart.Length)
        {
            padStart = tips;
            initial = Area;
            return;
        }
        for (int i = 0; i < tips.Length; i++)
            if (padStart[i].Id != tips[i].Id) { lifting = true; padStart = null; return; }

        (double x, double y, double radius) Measure(Finger[] points)
        {
            double x = 0, y = 0, sum = 0;
            foreach (var p in points) { x += p.X; y += p.Y; }
            x /= points.Length; y /= points.Length;
            foreach (var p in points)
            {
                double dx = (p.X-x)*widthMm, dy = (p.Y-y)*heightMm;
                sum += dx*dx + dy*dy;
            }
            return (x,y,Math.Sqrt(sum / points.Length));
        }
        var start = Measure(padStart);
        var current = Measure(tips);
        double zoom = start.radius < 3 || Math.Abs(current.radius-start.radius) < .32 ? 1 :
            Math.Clamp(current.radius / start.radius, .06, Math.Min((double)Bounds.Width/initial.Width, (double)Bounds.Height/initial.Height));
        int w = Math.Max(1, (int)Math.Round(initial.Width*zoom)), h = Math.Max(1, (int)Math.Round(initial.Height*zoom));
        double dx = current.x-start.x, dy = current.y-start.y;
        int offsetX = Math.Abs(dx)*widthMm < .25 ? 0 : (int)Math.Round(dx*monitor.Width*1.25);
        int offsetY = Math.Abs(dy)*heightMm < .25 ? 0 : (int)Math.Round(dy*monitor.Height*1.25);
        Set(initial.X + (initial.Width-w)/2 + offsetX, initial.Y + (initial.Height-h)/2 + offsetY, w, h);
    }
}
