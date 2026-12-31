using YolingOS.Avalonia;
using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media;
using DeviceBuddy.Touchpad;
using Forms = System.Windows.Forms;

namespace BthBuddy;

internal partial class TrayPanel : Border
{
    internal TrayPanel()
    {
        InitializeComponent();
        ThemeButton.Click += (_, _) =>
        {
            YolingOS.Avalonia.Theme.SetTheme(YolingOS.Avalonia.Theme.CurrentKind() == ThemeKind.Dark ? ThemeKind.Light : ThemeKind.Dark);
            UpdateThemeLabel();
            ThemeChanged?.Invoke(YolingOS.Avalonia.Theme.CurrentKind());
        };
        UpdateThemeLabel();
        UpdateTouchpad(TouchpadState.Off);
    }

    internal event Action<ThemeKind> ThemeChanged;

    internal void UpdateTouchpad(TouchpadState state)
    {
        bool active = state is TouchpadState.Remote or TouchpadState.Trial;
        TouchpadToggle.IsChecked = active;
        TouchpadToggle.IsEnabled = state != TouchpadState.Starting;
        TouchpadSummary.Text = state switch
        {
            TouchpadState.Starting => "启动中",
            TouchpadState.Remote => "已开启",
            TouchpadState.Trial => "试触中",
            TouchpadState.Preview => "预览中",
            _ => "光轨面板"
        };
        ToolTip.SetTip(TouchpadToggle, active ? "停止并恢复触摸板 · Ctrl+Alt+F10" :
            "需连接外接鼠标。开启后可调节音量、控制播放和截图。");
    }

    private void UpdateThemeLabel()
    {
        bool dark = YolingOS.Avalonia.Theme.CurrentKind() == ThemeKind.Dark;
        ThemeIcon.Kind = dark ? "Sun" : "Moon";
        string label = dark ? "切换到浅色主题" : "切换到深色主题";
        ToolTip.SetTip(ThemeButton, label);
        AutomationProperties.SetName(ThemeButton, label);
    }

    internal void Update(int connected, int devices, int ports, bool scanning, bool ready)
    {
        Status.Text = ready ? $"蓝牙已连接 {connected}/{devices}  ·  串口 {ports} 个" : "正在获取设备列表…";
        ScanButton.IsEnabled = !scanning;
        ScanText.Text = scanning ? "正在扫描" : "立即扫描";
    }
}

/// <summary>仅右击托盘时出现。使用光标所在显示器的工作区，避开任务栏。</summary>
internal sealed class TrayPopup : Window
{
    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    internal TrayPanel Panel { get; } = new();
    private System.Drawing.Point _anchor;

    internal TrayPopup()
    {
        Title = "设备助手";
        Classes.Add("yoling");
        WindowDecorations = WindowDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        WindowStartupLocation = WindowStartupLocation.Manual;
        CanResize = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Content = Panel;
        Panel.Margin = new Thickness(4);
        Deactivated += (_, _) => { if (IsVisible) Hide(); };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
        ScalingChanged += (_, _) => Dispatcher.UIThread.Post(Place);
        SizeChanged += (_, _) => Place();
    }

    internal void Open()
    {
        _anchor = Forms.Cursor.Position;
        if (!IsVisible)
        {
            Opacity = 0;
            Show();

        }
        Place();
        SetForegroundWindow(this.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        Activate();
        Opacity = 1;
        Panel.ListButton.Focus();
        DeviceUI.FadeIn(Panel);
    }

    private void Place()
    {
        if (!IsVisible || Bounds.Width <= 0 || Bounds.Height <= 0) return;
        var work = Forms.Screen.FromPoint(_anchor).WorkingArea;
        int width = (int)Math.Ceiling(Bounds.Width * RenderScaling);
        int height = (int)Math.Ceiling(Bounds.Height * RenderScaling);
        int x = Math.Clamp(_anchor.X - width / 2, work.Left, Math.Max(work.Left, work.Right - width));
        int y = _anchor.Y - height >= work.Top ? _anchor.Y - height : _anchor.Y;
        y = Math.Clamp(y, work.Top, Math.Max(work.Top, work.Bottom - height));
        const uint noSizeZOrderOrActivation = 0x0001 | 0x0004 | 0x0010;
        SetWindowPos(this.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero, IntPtr.Zero, x, y, 0, 0, noSizeZOrderOrActivation);
    }
}
