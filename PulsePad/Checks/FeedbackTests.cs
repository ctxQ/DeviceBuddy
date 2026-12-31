using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PulsePad;
using Forms=System.Windows.Forms;
using PixelRect=System.Drawing.Rectangle;

internal static partial class Program
{
    [DllImport("user32",EntryPoint="GetWindowLongPtrW")] private static extern nint FeedbackStyle(nint hwnd,int index);

    private static async Task CheckShotFeedback(string? path,bool live)
    {
        var monitor=new PixelRect(-1920,0,1920,1080);
        var target=new PixelRect(-1680,120,1200,720);
        var test=new ShotFeedback(monitor,target,"活动窗口已复制","1200 × 720 px    ·    Ctrl+V 粘贴",true);
        test.Scene.Measure(new Size(960,540));
        test.Scene.Arrange(new Rect(0,0,960,540));
        test.Scene.UpdateLayout();
        Check(test.Glow.Width==600 && test.Glow.Height==360 && test.Glow.Margin.Left==120 && test.Glow.Margin.Top==60,
            "feedback frame follows the target on a scaled display with a negative origin");
        test.Close();
        var error=new ShotFeedback(monitor,target,"未能截取活动窗口","请先选中一个可截图的窗口",false);
        Check(error.Glow.Visibility==Visibility.Collapsed && !error.Headline.Text.Contains("已复制"),
            "feedback for failures cannot show a green success ring");
        error.Close();

        if(path!=null)
        {
            var sample=BitmapFrame.Create(new Uri(path),BitmapCreateOptions.IgnoreImageCache,BitmapCacheOption.OnLoad);
            var rect=new PixelRect(0,0,sample.PixelWidth,sample.PixelHeight);
            var preview=new ShotFeedback(rect,rect,"整屏截图已复制",$"{rect.Width} × {rect.Height} px    ·    Ctrl+V 粘贴",true);
            var size=new Size(rect.Width/1.5,rect.Height/1.5);
            preview.Scene.Background=new ImageBrush(sample){Stretch=Stretch.Fill};
            preview.Scene.Measure(size);
            preview.Scene.Arrange(new Rect(size));
            preview.Scene.UpdateLayout();
            var image=new RenderTargetBitmap(rect.Width,rect.Height,144,144,PixelFormats.Pbgra32);
            image.Render(preview.Scene);
            var png=new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var file=File.Create(Path.Combine(Path.GetDirectoryName(path)!,Path.GetFileNameWithoutExtension(path)+"-feedback.png"));
            png.Save(file);
            preview.Close();
        }
        if(!live) return;
        var screen=Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
        nint original=WindowShot.Foreground();
        var toast=new ShotFeedback(screen,screen,"截图反馈演示","仅演示效果，未写入剪贴板",true);
        toast.Present();
        try
        {
            await Task.Delay(185);
            var hwnd=new WindowInteropHelper(toast).Handle;
            long flags=FeedbackStyle(hwnd,-20);
            Check((flags&0x08000020)==0x08000020 && !toast.IsActive && WindowShot.Foreground()==original,
                "feedback cannot activate or take mouse clicks, foreground window unchanged");
            var dpi = VisualTreeHelper.GetDpi(toast);
            double w=toast.Scene.ActualWidth*dpi.DpiScaleX, h=toast.Scene.ActualHeight*dpi.DpiScaleY;
            Check(Math.Abs(w-screen.Width)<2 && Math.Abs(h-screen.Height)<2 && toast.Banner.ActualWidth>140,
                $"feedback covers the native monitor ({w} x {h}) and has a visible badge");
            await Task.Delay(1630);
            Check(!toast.IsVisible,"feedback closes automatically after success");
        }
        finally { if(toast.IsVisible)toast.DismissBeforeCapture(); }
    }
}
