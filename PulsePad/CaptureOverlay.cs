using System.Drawing;
using System.Drawing.Drawing2D;
using Forms = System.Windows.Forms;

namespace PulsePad;

// Borderless, pixel-aligned editor for a single frozen desktop image.
// No hook, second screen read or input injection is needed.
internal sealed class CaptureOverlay : Forms.Form
{
    private static readonly Color Mint = Color.FromArgb(114, 250, 218);
    private static readonly Color Ink = Color.FromArgb(12, 19, 31);
    private static readonly Color White = Color.FromArgb(238, 245, 255);
    private readonly DesktopShot shot;
    internal CaptureBox Box { get; }
    internal Rectangle? Result { get; private set; }
    private Rectangle cancelButton, copyButton, toolbar;
    private Point pointer = new(-1,-1);
    private bool activated;
    private int Unit(int size) => Math.Max(1,(int)Math.Round(size*DeviceDpi/96d));

    internal CaptureOverlay(DesktopShot image)
    {
        shot = image;
        Box = new(shot.Image.Size, shot.Display);
        Text = "旋音 · 框选截图";
        FormBorderStyle = Forms.FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = Forms.FormStartPosition.Manual;
        AutoScaleMode = Forms.AutoScaleMode.None;
        Bounds = shot.Desktop;
        DoubleBuffered = true;
        SetStyle(Forms.ControlStyles.Opaque | Forms.ControlStyles.ResizeRedraw, true);
        KeyPreview = true;
        Cursor = Forms.Cursors.Cross;
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Bounds = shot.Desktop;
        Activate();
        Focus();
        pointer = PointToClient(Forms.Cursor.Position);
        UpdateCursor();
    }
    protected override void OnActivated(EventArgs e) { base.OnActivated(e); activated = true; }
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (activated && Visible && !Disposing && IsHandleCreated)
            BeginInvoke((Action)(() => { if (!IsDisposed && !ContainsFocus && Visible) Close(); }));
    }
    protected override void WndProc(ref Forms.Message m)
    {
        // A display change invalidates the mapping to physical pixels.
        if (m.Msg == 0x7e && Visible) { Close(); return; }
        base.WndProc(ref m);
    }

    internal void OnTouch(Frame frame, double widthMm, double heightMm)
    {
        var previous = Box.Area;
        Box.Touch(frame,widthMm,heightMm);
        if (Box.Area != previous) { UpdateCursor(); Invalidate(); }
    }
    internal void Confirm()
    {
        if (IsDisposed || Box.Dragging) return;
        Result = Box.Area;
        Close();
    }
    protected override bool IsInputKey(Forms.Keys keyData) => (keyData & Forms.Keys.KeyCode) is
        Forms.Keys.Escape or Forms.Keys.Enter or Forms.Keys.Left or Forms.Keys.Right or Forms.Keys.Up or Forms.Keys.Down
        || base.IsInputKey(keyData);

    protected override void OnKeyDown(Forms.KeyEventArgs e)
    {
        int step = e.Control ? 10 : 1;
        e.Handled = true;
        switch (e.KeyCode)
        {
            case Forms.Keys.Escape: Close(); return;
            case Forms.Keys.Enter: Confirm(); return;
            case Forms.Keys.Left: Box.Nudge(-step,0,e.Shift); break;
            case Forms.Keys.Right: Box.Nudge(step,0,e.Shift); break;
            case Forms.Keys.Up: Box.Nudge(0,-step,e.Shift); break;
            case Forms.Keys.Down: Box.Nudge(0,step,e.Shift); break;
            default: e.Handled = false; base.OnKeyDown(e); return;
        }
        Invalidate();
    }

    private static Forms.Cursor CursorFor(BoxPart part) => part switch
    {
        BoxPart.Left or BoxPart.Right => Forms.Cursors.SizeWE,
        BoxPart.Top or BoxPart.Bottom => Forms.Cursors.SizeNS,
        (BoxPart.Left | BoxPart.Top) or (BoxPart.Right | BoxPart.Bottom) => Forms.Cursors.SizeNWSE,
        (BoxPart.Left | BoxPart.Bottom) or (BoxPart.Right | BoxPart.Top) => Forms.Cursors.SizeNESW,
        BoxPart.Inside => Forms.Cursors.SizeAll,
        _ => Forms.Cursors.Cross
    };
    private void UpdateCursor()
    {
        Cursor = Box.Dragging ? CursorFor(Box.Part) :
            copyButton.Contains(pointer) || cancelButton.Contains(pointer) ? Forms.Cursors.Hand :
            toolbar.Contains(pointer) ? Forms.Cursors.Default : CursorFor(Box.Hit(pointer,Unit(7)));
    }
    protected override void OnMouseDown(Forms.MouseEventArgs e)
    {
        if (e.Button == Forms.MouseButtons.Right) { Close(); return; }
        if (e.Button != Forms.MouseButtons.Left) return;
        if (cancelButton.Contains(e.Location)) { Close(); return; }
        if (copyButton.Contains(e.Location)) { Confirm(); return; }
        if (toolbar.Contains(e.Location)) return;
        if (e.Clicks == 2 && Box.Area.Contains(e.Location)) { Confirm(); return; }
        Box.Begin(e.Location,Unit(7));
        Capture = true;
        Invalidate();
    }
    protected override void OnMouseMove(Forms.MouseEventArgs e)
    {
        bool dirty = Box.Dragging || copyButton.Contains(pointer) != copyButton.Contains(e.Location)
            || cancelButton.Contains(pointer) != cancelButton.Contains(e.Location);
        pointer = e.Location;
        if (Box.Dragging) Box.Drag(pointer);
        UpdateCursor();
        if (dirty) Invalidate();
    }
    protected override void OnMouseUp(Forms.MouseEventArgs e)
    {
        if (e.Button != Forms.MouseButtons.Left || !Box.Dragging) return;
        Box.Drag(e.Location);
        Box.End();
        Capture = false;
        UpdateCursor();
        Invalidate();
    }
    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        if (!Capture && Box.Dragging) { Box.End(); Invalidate(); }
    }

    private static void Panel(Graphics g, Rectangle r, int radius, Color background, Color border)
    {
        int d = radius*2;
        using var path = new GraphicsPath();
        path.AddArc(r.Left, r.Top, d, d, 180,90);
        path.AddArc(r.Right-d, r.Top, d, d, 270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90);
        path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        path.CloseFigure();
        using var fill = new SolidBrush(background);
        g.FillPath(fill,path);
        if (border.A > 0)
        {
            using var edge = new Pen(border);
            g.DrawPath(edge,path);
        }
    }

    protected override void OnPaint(Forms.PaintEventArgs e) => Render(e.Graphics);

    internal void Render(Graphics g)
    {
        var r = Box.Area;
        var screen = Box.Bounds;
        g.DrawImageUnscaled(shot.Image, 0, 0);
        using var shade = new SolidBrush(Color.FromArgb(146, 3, 8, 20));
        g.FillRectangle(shade, 0, 0, screen.Width, r.Top);
        g.FillRectangle(shade, 0, r.Bottom, screen.Width, screen.Height-r.Bottom);
        g.FillRectangle(shade, 0, r.Top, r.Left, r.Height);
        g.FillRectangle(shade, r.Right, r.Top, screen.Width-r.Right, r.Height);

        using var glow = new Pen(Color.FromArgb(55,Mint),Unit(5));
        using var stroke = new Pen(Mint,Unit(1));
        using var ink = new Pen(Ink,Unit(1));
        g.DrawRectangle(glow,r);
        g.DrawRectangle(stroke,r);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using var dot = new SolidBrush(White);
        int radius = Unit(4);
        foreach (int y in new [] {r.Top, r.Top+r.Height/2, r.Bottom})
        foreach (int x in new [] {r.Left, r.Left+r.Width/2, r.Right})
        {
            if (x != r.Left && x != r.Right && y != r.Top && y != r.Bottom) continue;
            var handle = new Rectangle(x-radius,y-radius,radius*2,radius*2);
            g.FillEllipse(dot,handle);
            g.DrawEllipse(ink,handle);
        }

        using var font = new Font("Microsoft YaHei UI",Unit(13),FontStyle.Regular,GraphicsUnit.Pixel);
        using var emphasis = new Font("Microsoft YaHei UI",Unit(13),FontStyle.Bold,GraphicsUnit.Pixel);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        using var centered = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            FormatFlags = StringFormatFlags.NoWrap
        };
        void Label(Rectangle b, string label, Color color, bool bold = false)
        {
            using var text = new SolidBrush(color);
            g.DrawString(label, bold ? emphasis : font, text, b, centered);
        }

        var view = shot.Display;
        // Keep controls on the monitor containing the lower selection corner, even
        // if a monitor to the left or above the primary starts at negative coordinates.
        if (Visible)
        {
            var screenPoint = new Point(shot.Desktop.X + r.Right - 1, shot.Desktop.Y + r.Bottom - 1);
            view = Forms.Screen.FromPoint(screenPoint).Bounds;
            view.Offset(-shot.Desktop.X,-shot.Desktop.Y);
        }
        int gap = Unit(12), width = Unit(302), height = Unit(46);
        int xBar = Math.Clamp(r.Right-width,view.Left+gap,Math.Max(view.Left+gap,view.Right-width-gap));
        int yBar = r.Bottom + gap;
        if (yBar+height+gap > view.Bottom)
            yBar = r.Top-height-gap >= view.Top+gap ? r.Top-height-gap : Math.Max(view.Top+gap,view.Bottom-height-gap);
        toolbar = new Rectangle(xBar,yBar,width,height);
        var border = Color.FromArgb(90,139,167,199);
        Panel(g, toolbar,Unit(13),Ink,border);
        Label(new Rectangle(xBar,yBar,Unit(141),height),$"{r.Width} × {r.Height} px",White,true);
        var lineX = xBar+Unit(139);
        using var divider = new Pen(Color.FromArgb(80,White));
        g.DrawLine(divider,lineX,yBar+Unit(14),lineX,yBar+height-Unit(14));
        cancelButton = new Rectangle(xBar+Unit(146),yBar+Unit(6),Unit(49),height-Unit(12));
        copyButton = new Rectangle(xBar+Unit(198),yBar+Unit(6),width-Unit(204),height-Unit(12));
        if (cancelButton.Contains(pointer)) Panel(g,cancelButton,Unit(9),Color.FromArgb(38,White),Color.Transparent);
        Label(cancelButton,"取消",White);
        Panel(g,copyButton,Unit(9),copyButton.Contains(pointer) ? Color.FromArgb(168,255,235) : Mint,Color.Transparent);
        Label(copyButton,"复制  Enter",Ink,true);

        int guideWidth = Unit(460);
        var guide = new Rectangle(view.X+(view.Width-guideWidth)/2,view.Y+Unit(22),guideWidth,Unit(38));
        if (!Rectangle.Inflate(r, gap, gap).IntersectsWith(guide) && !toolbar.IntersectsWith(guide) && view.Contains(guide))
        {
            Panel(g,guide,Unit(18),Ink,border);
            Label(guide,"单指移动   ·   双指或五指缩放   ·   拖动边角调整   ·   Esc 取消",White);
        }
    }
}
