using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BthBuddy;

internal interface IWindowsColors : IDisposable
{
    WaitHandle Changed { get; }
    bool Arm();
    WindowsMode? Read();
}

// 保留雪山壁纸原来的含义。自定义模式由 Windows 外壳的颜色决定，与应用和托盘主题无关。
internal sealed class WindowsColors : IWindowsColors
{
    internal const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private readonly string _path;
    private RegistryKey _watch;
    private readonly AutoResetEvent _changed = new(false);
    public WaitHandle Changed => _changed;

    [DllImport("advapi32.dll")]
    private static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool subtree, uint filter,
                                                       SafeWaitHandle signal, bool async);

    internal WindowsColors(string path = Personalize) => _path = path;

    // 每次通知只生效一次。注册完成后再取值，避免查询与注册之间丢失更新。
    public bool Arm()
    {
        _watch?.Dispose();
        _watch = null;
        try
        {
            _watch = Registry.CurrentUser.OpenSubKey(_path);
            const uint lastSet = 4;
            return _watch != null && RegNotifyChangeKeyValue(_watch.Handle, false, lastSet,
                _changed.SafeWaitHandle, true) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    public WindowsMode? Read()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(_path);
            return key?.GetValue("SystemUsesLightTheme", 1) switch
            {
                0 => WindowsMode.Dark,
                1 => WindowsMode.Light,
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public void Dispose()
    {
        _watch?.Dispose();
        _changed.Dispose();
    }
}

internal sealed record DesktopState(string Path, WallpaperLayout Layout);
internal interface IWallpaperDesktop
{
    DesktopState Read();
    void Apply(string path, WallpaperLayout layout);
}

internal sealed class WindowsWallpaper : IWallpaperDesktop
{
    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] string path);
        void GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitor, [MarshalAs(UnmanagedType.LPWStr)] out string path);
        void GetMonitorDevicePathAt(uint index, [MarshalAs(UnmanagedType.LPWStr)] out string monitor);
        void GetMonitorDevicePathCount(out uint count);
        void GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitor, IntPtr rect);
        void SetBackgroundColor(uint color);
        void GetBackgroundColor(out uint color);
        void SetPosition(WallpaperLayout position);
        void GetPosition(out WallpaperLayout position);
    }

    private static readonly Guid ClassId = new("C2CF3110-460E-4FC1-B9D0-8A1C0C9CC4BD");

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SystemParametersInfo(uint action, uint parameter, string file, uint flags);

    private static T WithDesktop<T>(Func<IDesktopWallpaper, T> action)
    {
        object instance = Activator.CreateInstance(Type.GetTypeFromCLSID(ClassId, true));
        try { return action((IDesktopWallpaper)instance); }
        finally { if (instance != null) Marshal.ReleaseComObject(instance); }
    }

    public DesktopState Read() => WithDesktop(desktop =>
    {
        desktop.GetWallpaper(null, out var path);
        desktop.GetPosition(out var layout);
        return new DesktopState(path, layout);
    });

    public void Apply(string path, WallpaperLayout layout)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("所选壁纸不存在。");
        try
        {
            WithDesktop(desktop =>
            {
                desktop.GetWallpaper(null, out string current);
                if (!WallpaperStore.Same(path, current)) desktop.SetWallpaper(null, path);
                if (layout != WallpaperLayout.Keep)
                {
                    desktop.GetPosition(out var position);
                    if (layout != position) desktop.SetPosition(layout);
                }
                return true;
            });
        }
        // 沿用系统布局时，即使外壳 COM 服务暂不可用，也可通过系统桌面接口切换图片。
        catch (COMException ex) when (layout == WallpaperLayout.Keep && ex.HResult != unchecked((int)0x80070005))
        {
            const uint setDesktopWallpaper = 20, updateProfileAndBroadcast = 3;
            if (!SystemParametersInfo(setDesktopWallpaper, 0, path, updateProfileAndBroadcast))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }
}
