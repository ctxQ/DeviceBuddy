using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using PixelRect = System.Drawing.Rectangle;

namespace PulsePad;

// One non-activating, click-through surface. It never becomes the foreground
// window, so typing Ctrl+V immediately after a pinch still goes to the app.
internal partial class ShotFeedback : Window
{
    private readonly PixelRect screen, accent;
    private readonly DispatcherTimer closeTimer = new();
    private readonly bool success;
    private const int ExStyle = -20;
    private const int Passive = 0x08000000 | 0x00000020 | 0x00000080; // NOACTIVATE, TRANSPARENT, TOOLWINDOW
    [DllImport("user32", EntryPoint="GetWindowLongPtrW")] private static extern nint GetStyle(nint hwnd,int key);
    [DllImport("user32", EntryPoint="SetWindowLongPtrW")] private static extern nint SetStyle(nint hwnd,int key,nint value);
    [DllImport("user32")] private static extern bool SetWindowPos(nint hwnd,nint order,int x,int y,int w,int h,uint flags);
    [DllImport("dwmapi")] private static extern int DwmFlush();

    internal ShotFeedback(PixelRect monitor,PixelRect target,string title,string subtitle,bool copied)
    {
        InitializeComponent();
        screen = monitor;
        accent = PixelRect.Intersect(monitor,target);
        success = copied;
        Headline.Text = title;
        Detail.Text = subtitle;
        if (!copied)
        {
            Glow.Visibility = Visibility.Collapsed;
            IconCircle.Fill = new SolidColorBrush(Color.FromRgb(255,184,132));
            StatusMark.Data = Geometry.Parse("M 17,9 L 17,18 M 17,24 L 17,24.4");
            Banner.BorderBrush = new SolidColorBrush(Color.FromArgb(155,255,167,116));
        }
        Scene.SizeChanged += (_,_)=>PositionFrame();
        SourceInitialized += (_,_) =>
        {
            var hwnd=new WindowInteropHelper(this).Handle;
            SetStyle(hwnd,ExStyle,GetStyle(hwnd,ExStyle)|Passive);
        };
        closeTimer.Interval = TimeSpan.FromMilliseconds(copied ? 1560 : 2240);
        closeTimer.Tick += (_,_)=>Close();
        Closed += (_,_)=>closeTimer.Stop();
    }

    private void PositionFrame()
    {
        if (!success || screen.Width==0 || screen.Height==0) return;
        double sx=Scene.ActualWidth/screen.Width, sy=Scene.ActualHeight/screen.Height;
        Glow.Margin=new Thickness((accent.X-screen.X)*sx,(accent.Y-screen.Y)*sy,0,0);
        Glow.Width=accent.Width*sx;
        Glow.Height=accent.Height*sy;
    }

    internal void Present()
    {
        Show();
        var hwnd=new WindowInteropHelper(this).Handle;
        if (!SetWindowPos(hwnd,-1,screen.X,screen.Y,screen.Width,screen.Height,0x10))
        {
            Close();
            throw new InvalidOperationException("Cannot display screenshot status");
        }
        if (SystemParameters.ClientAreaAnimation)
        {
            var ease=new CubicEase { EasingMode=EasingMode.EaseOut };
            Offset.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-13,0,TimeSpan.FromMilliseconds(215)) { EasingFunction=ease });
            Glow.BeginAnimation(OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(545))
                { BeginTime=TimeSpan.FromMilliseconds(115) });
            Banner.BeginAnimation(OpacityProperty,new DoubleAnimation(1,0,TimeSpan.FromMilliseconds(230))
                { BeginTime=closeTimer.Interval-TimeSpan.FromMilliseconds(250) });
        }
        closeTimer.Start();
    }

    internal void DismissBeforeCapture()
    {
        if (!IsVisible) return;
        Close();
        DwmFlush();
    }
}
