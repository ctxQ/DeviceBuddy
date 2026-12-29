using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using YolingOS.Avalonia;

namespace BthBuddy;

/// <summary>让单条纯提示保持鼠标穿透。出现按钮或候选消息时交回 YolingOS 处理交互。</summary>
internal static class DesktopIsland
{
    private const int ExtendedStyle = -20;
    private const int Transparent = 0x20;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

    internal static void Install()
    {
        Window.WindowOpenedEvent.AddClassHandler<Window>(OnWindowOpened);
    }

    private static void OnWindowOpened(Window window, RoutedEventArgs args)
    {
        if (window.ShowInTaskbar || window.ShowActivated || !window.Topmost) return;
        var queue = NoticeIsland.Desktop;
        var handle = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (handle == IntPtr.Zero || queue.Active?.OwnerHandle != handle) return;
        window.Title = "刘海消息提示";
        bool? previous = null;
        void Sync(object sender, EventArgs e)
        {
            bool pass = queue.Count == 1 && queue.Active is { Interactive: false };
            if (previous == pass) return;
            previous = pass;
            int style = GetWindowLong(handle, ExtendedStyle);
            SetWindowLong(handle, ExtendedStyle, pass ? style | Transparent : style & ~Transparent);
        }
        window.LayoutUpdated += Sync;
        window.Closed += (_, _) => window.LayoutUpdated -= Sync;
        Sync(null, EventArgs.Empty);
    }
}
