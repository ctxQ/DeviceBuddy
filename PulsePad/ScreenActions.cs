using System.Drawing;
using System.Windows.Threading;
using Forms=System.Windows.Forms;

namespace PulsePad;

public partial class MainWindow
{
    private bool takingShot;
    private int shotGeneration;
    private CaptureOverlay? selector;
    private ShotFeedback? feedback;
    private CancellationTokenSource? windowCapture;

    private void ShotNotice(string text)
    {
        if (closing) return;
        if (IsVisible && IsActive) Info(text,true);
        else tray?.Notify(text);
    }

    private void ShowResult(string title,string subtitle,Rectangle target,bool copied)
    {
        if (closing || !systemMode || !Remote) return;
        try
        {
            feedback?.Close();
            var display = target.IsEmpty ? Forms.Screen.FromPoint(Forms.Cursor.Position) :
                Forms.Screen.FromRectangle(target);
            var notice = new ShotFeedback(display.Bounds, target.IsEmpty ? display.Bounds : target,title,subtitle,copied);
            if (Host!=null) notice.Title="设备助手 · 截图提示";
            feedback = notice;
            notice.Closed += (_,_) => { if (feedback==notice) feedback=null; };
            notice.Present();
        }
        catch (Exception)
        {
            feedback?.Close();
            feedback=null;
            ShotNotice(title+" · "+subtitle);
        }
    }

    private void CancelShot()
    {
        ++shotGeneration;
        windowCapture?.Cancel();
        windowCapture=null;
        takingShot = false;
        var open = selector;
        selector = null;
        open?.Close();
        feedback?.Close();
        feedback=null;
    }

    private void RequestShot(Command kind)
    {
        if (takingShot || closing || !Remote || !ReceivingBackground) return;
        if (!systemMode || TrialOnly)
        {
            ShotNotice(kind switch {
                Command.SelectArea => "框选截图 · 试触模式不截屏",
                Command.CopyWindow => "复制窗口 · 试触模式不截屏",
                _ => "复制整屏 · 试触模式不截屏"
            });
            return;
        }
        // Remember the foreground window at gesture time, before posting UI work.
        nint target=kind==Command.CopyWindow ? WindowShot.Foreground() : 0;
        takingShot = true;
        gesture.Reset();
        waitForLift = contact;
        remainder = 0;
        _=RunShotAsync(kind,target,++shotGeneration);
    }

    private async Task RunShotAsync(Command kind,nint target,int ticket)
    {
        DesktopShot? snapshot = null;
        bool Live() => ticket==shotGeneration && !closing && systemMode && Remote;
        try
        {
            // Leave the raw input callback before accessing the compositor or OLE.
            await Dispatcher.Yield(DispatcherPriority.Normal);
            if (!Live()) return;
            if (routing.Health() is { Length: > 0 } problem) { Stop(problem+"，遥控已停止"); return; }
            feedback?.DismissBeforeCapture();
            if (kind==Command.CopyWindow)
            {
                using var cancel = new CancellationTokenSource();
                windowCapture=cancel;
                try { snapshot=await WindowShot.GrabAsync(target,cancel.Token); }
                finally { if (windowCapture==cancel) windowCapture=null; }
                if (!Live()) return;
            }
            else snapshot=DesktopShot.Grab();
            if (kind!=Command.SelectArea)
            {
                CopyShot(snapshot, new Rectangle(Point.Empty,snapshot.Image.Size),kind);
                return;
            }
            var editor = new CaptureOverlay(snapshot);
            if (Host!=null) editor.Text="设备助手 · 框选截图";
            selector = editor;
            var frozen = snapshot;
            editor.FormClosed += (_,_) =>
            {
                try
                {
                    if (Live() && editor.Result is {} area)
                        CopyShot(frozen,area,kind);
                }
                finally
                {
                    frozen.Dispose();
                    if (selector == editor) { selector = null; takingShot = false; }
                }
            };
            if (!contact) editor.OnTouch(new Frame([],false,null),gesture.WidthMm,gesture.HeightMm);
            editor.Show();
            snapshot = null;
        }
        catch (Exception)
        {
            if (!Live()) return;
            selector?.Dispose();
            selector = null;
            if (kind==Command.CopyWindow)
                ShowResult("未能截取活动窗口","请先选中一个可截图的窗口",Rectangle.Empty,false);
            else ShowResult("截图未完成","当前屏幕不可用，请重试",Rectangle.Empty,false);
        }
        finally
        {
            snapshot?.Dispose();
            if (ticket == shotGeneration && selector == null) takingShot = false;
        }
    }

    private void CopyShot(DesktopShot image, Rectangle area, Command kind)
    {
        try { image.Copy(area); }
        catch (Exception)
        {
            ShowResult("无法复制截图","剪贴板暂不可用，请重试",Rectangle.Empty,false);
            return;
        }
        string title=kind switch {
            Command.CopyWindow => "活动窗口已复制",
            Command.SelectArea => "选区截图已复制",
            _ => "整屏截图已复制"
        };
        Rectangle target=kind switch {
            Command.CopyWindow => image.Desktop,
            Command.SelectArea => new Rectangle(area.X+image.Desktop.X,area.Y+image.Desktop.Y,area.Width,area.Height),
            _ => Rectangle.Empty
        };
        ShowResult(title,$"{area.Width} × {area.Height} px    ·    Ctrl+V 粘贴",target,true);
    }
}
